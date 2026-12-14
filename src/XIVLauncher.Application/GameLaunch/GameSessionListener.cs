using System.Text;
using System.Text.Json;
using EmbedIO;
using EmbedIO.Routing;
using EmbedIO.WebApi;
using Serilog;
using XIVLauncher.Core.Utilities;

namespace XIVLauncher.Application.GameLaunch;

/// <summary>
///     游戏运行期间的本地监听器, 供游戏内插件换取全新的 session ticket。
///     仅返回 ticket, TGT 与账号凭据始终保留在启动器内。
/// </summary>
public sealed class GameSessionListener : IDisposable
{
    public int Port { get; }

    private const string REFRESH_METHOD_NAME = "RefreshGameSessionID";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly CancellationTokenSource listenerCts = new();
    private readonly SemaphoreSlim           refreshLock = new(1, 1);
    private readonly Func<Task<string>>      refreshGameSessionIDAsync;
    private readonly WebServer               webServer;

    private int disposeState;

    public GameSessionListener
    (
        Func<Task<string>> refreshGameSessionIDAsync
    )
    {
        ArgumentNullException.ThrowIfNull(refreshGameSessionIDAsync);

        this.refreshGameSessionIDAsync = refreshGameSessionIDAsync;
        Port                           = APIHelper.GetAvailablePort();

        var urlPrefix = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", Port).Uri.ToString().TrimEnd('/');

        webServer = new WebServer
            (o => o
                  .WithUrlPrefix(urlPrefix)
                  .WithMode(HttpListenerMode.EmbedIO)
            )
            .WithWebApi("/gamesession", m => m.WithController(() => new RPCController(this)));
    }

    /// <summary>
    ///     启动监听, 在监听就绪或启动失败时返回, 不等待服务停止。
    /// </summary>
    /// <returns>是否已成功进入监听状态</returns>
    public Task<bool> StartAsync()
    {
        var startResult = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        webServer.StateChanged += (_, args) =>
        {
            switch (args.NewState)
            {
                case WebServerState.Listening:
                    Log.Information("[GameSessionListener] 打开监听端口: {Port}", Port);
                    startResult.TrySetResult(true);
                    break;

                case WebServerState.Stopped:
                    startResult.TrySetResult(false);
                    break;
            }
        };

        _ = RunAsync();
        return startResult.Task;
    }

    private async Task RunAsync()
    {
        try
        {
            await webServer.RunAsync(listenerCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Log.Information("[GameSessionListener] 已取消");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameSessionListener] 发生异常");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeState, 1) != 0)
            return;

        listenerCts.Cancel();
        webServer.Dispose();
        listenerCts.Dispose();
    }

    private async Task<string> RefreshAsync()
    {
        // ticket 单次有效, 并发换取会使登录态短暂不可用, 故串行处理
        await refreshLock.WaitAsync(listenerCts.Token).ConfigureAwait(false);

        try
        {
            return await refreshGameSessionIDAsync().ConfigureAwait(false);
        }
        finally
        {
            refreshLock.Release();
        }
    }

    public sealed class RPCRequest
    {
        public string Method { get; set; } = string.Empty;
    }

    public sealed class RPCResponse
    {
        public string? Result { get; set; }
        public string? Error  { get; set; }
    }

    private sealed class RPCController
    (
        GameSessionListener listener
    ) : WebApiController
    {
        [Route(HttpVerbs.Post, "/")]
        public async Task ProcessRequest()
        {
            if (!string.IsNullOrEmpty(Request.Headers["Origin"]))
            {
                Response.StatusCode = 403;
                await Response.OutputStream.WriteAsync("CORS Forbidden"u8.ToArray()).ConfigureAwait(false);
                return;
            }

            try
            {
                var rpcRequest = await ReadRequestAsync().ConfigureAwait(false);

                if (!string.Equals(rpcRequest.Method, REFRESH_METHOD_NAME, StringComparison.Ordinal))
                    throw new InvalidOperationException("未知或未授权的方法");

                var sessionID = await listener.RefreshAsync().ConfigureAwait(false);
                Log.Information("[GameSessionListener] 已为游戏内插件换取新的 session ticket");
                await WriteResponseAsync(new RPCResponse { Result = sessionID }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[GameSessionListener] 处理请求失败");
                await WriteResponseAsync(new RPCResponse { Error = ex.Message }).ConfigureAwait(false);
            }
        }

        private async Task<RPCRequest> ReadRequestAsync()
        {
            using var reader = new StreamReader(Request.InputStream, Request.ContentEncoding ?? Encoding.UTF8);
            var       body   = await reader.ReadToEndAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
                throw new InvalidOperationException("RPC 请求体为空");

            return JsonSerializer.Deserialize<RPCRequest>(body, SerializerOptions) ??
                   throw new InvalidOperationException("无效的 RPC 请求负载");
        }

        private async Task WriteResponseAsync
        (
            RPCResponse response
        )
        {
            Response.ContentType = "application/json";
            Response.StatusCode  = 200;
            await Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(response, SerializerOptions)).ConfigureAwait(false);
        }
    }
}
