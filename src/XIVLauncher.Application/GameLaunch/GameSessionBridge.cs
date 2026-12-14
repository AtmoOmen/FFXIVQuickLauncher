using System.Buffers;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Serilog;
using XIVLauncher.Game;
using XIVLauncher.Login.Exceptions;
using XIVLauncher.Login.Models;
using XIVLauncher.Login.Session;

namespace XIVLauncher.Application.GameLaunch;

public sealed class GameSessionBridge : IAsyncDisposable
{
    private const string REFRESH_ACTION          = "refresh";
    private const int    MAX_REQUEST_BYTES       = 4096;
    private const int    PIPE_BUFFER_SIZE        = 4096;
    private const int    IO_TIMEOUT_MS           = 5000;
    private const int    REFRESH_TIMEOUT_MS      = 20000;
    private const long   MIN_REFRESH_INTERVAL_MS = 2000;
    private const int    DISPOSE_WAIT_TIMEOUT_MS = 2000;

    private static readonly byte[] LineFeed = [(byte)'\n'];

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly GameLaunchContext       context;
    private readonly ILoginSessionService    loginSessionService;
    private readonly PipeSecurity            pipeSecurity;
    private readonly byte[]                  expectedTokenBytes;
    private readonly CancellationTokenSource bridgeCts = new();
    private readonly Task                    acceptLoopTask;

    private long lastRefreshTick;
    private int  disposeState;

    public GameSessionBridgeEndpoint Endpoint { get; }

    public GameSessionBridge
    (
        GameLaunchContext    context,
        ILoginSessionService loginSessionService
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(loginSessionService);

        this.context             = context;
        this.loginSessionService = loginSessionService;

        var pipeName    = $"XIVLauncher.GameSession.{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}";
        var accessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        Endpoint           = new GameSessionBridgeEndpoint(pipeName, accessToken);
        expectedTokenBytes = Encoding.UTF8.GetBytes(accessToken);
        pipeSecurity       = CreateCurrentUserPipeSecurity();

        var initialServer = CreatePipeServer();
        acceptLoopTask = Task.Run(() => RunAcceptLoopAsync(initialServer));

        Log.Information("[GameSessionBridge] 已启动本地命名管道会话桥接");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposeState, 1) != 0)
            return;

        try
        {
            await bridgeCts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // ignored
        }

        try
        {
            await acceptLoopTask.WaitAsync(TimeSpan.FromMilliseconds(DISPOSE_WAIT_TIMEOUT_MS)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Warning("[GameSessionBridge] 等待命名管道监听循环退出超时");
        }
        catch (OperationCanceledException)
        {
            // ignored
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[GameSessionBridge] 关闭命名管道监听循环时发生异常");
        }

        bridgeCts.Dispose();
    }

    private NamedPipeServerStream CreatePipeServer() =>
        NamedPipeServerStreamAcl.Create
        (
            Endpoint.PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            PIPE_BUFFER_SIZE,
            PIPE_BUFFER_SIZE,
            pipeSecurity
        );

    private static PipeSecurity CreateCurrentUserPipeSecurity()
    {
        var security   = new PipeSecurity();
        var currentSid = WindowsIdentity.GetCurrent().User;

        if (currentSid != null)
            security.AddAccessRule(new PipeAccessRule(currentSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));

        return security;
    }

    private async Task RunAcceptLoopAsync
    (
        NamedPipeServerStream initialServer
    )
    {
        var currentServer = initialServer;

        try
        {
            while (!bridgeCts.IsCancellationRequested)
            {
                await using (currentServer)
                {
                    await currentServer.WaitForConnectionAsync(bridgeCts.Token).ConfigureAwait(false);
                    await HandleClientAsync(currentServer, bridgeCts.Token).ConfigureAwait(false);
                }

                if (bridgeCts.IsCancellationRequested)
                    break;

                currentServer = CreatePipeServer();
            }
        }
        catch (OperationCanceledException)
        {
            Log.Information("[GameSessionBridge] 命名管道会话桥接已停止");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameSessionBridge] 命名管道监听循环异常终止");
        }
    }

    private async Task HandleClientAsync
    (
        NamedPipeServerStream server,
        CancellationToken     cancellationToken
    )
    {
        try
        {
            BridgeRequest? request;

            using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                readCts.CancelAfter(IO_TIMEOUT_MS);
                request = await ReadRequestAsync(server, readCts.Token).ConfigureAwait(false);
            }

            BridgeResponse response;

            if (request == null)
            {
                response = new BridgeResponse("InvalidRequest", Message: "无效的会话请求");
            }
            else if (!IsTokenValid(request.Token))
            {
                response = new BridgeResponse("Unauthorized", Message: "未授权的会话请求");
            }
            else if (!string.Equals(request.Action, REFRESH_ACTION, StringComparison.OrdinalIgnoreCase))
            {
                response = new BridgeResponse("InvalidRequest", Message: "不支持的请求操作");
            }
            else
            {
                var nowTick  = Environment.TickCount64;
                var prevTick = Volatile.Read(ref lastRefreshTick);

                if (prevTick           != 0 &&
                    nowTick - prevTick < MIN_REFRESH_INTERVAL_MS)
                {
                    response = new BridgeResponse("RateLimited", Message: "刷新票据过于频繁，请稍后重试");
                }
                else
                {
                    Volatile.Write(ref lastRefreshTick, nowTick);

                    using var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    refreshCts.CancelAfter(REFRESH_TIMEOUT_MS);
                    response = await ProcessRefreshAsync(refreshCts.Token).ConfigureAwait(false);
                }
            }

            using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            writeCts.CancelAfter(IO_TIMEOUT_MS);
            await WriteResponseAsync(server, response, writeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // ignored
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[GameSessionBridge] 处理命名管道请求失败");
        }
    }

    private async Task<BridgeResponse> ProcessRefreshAsync
    (
        CancellationToken cancellationToken
    )
    {
        try
        {
            var ticket = await loginSessionService.AcquireGameSessionTicketAsync(context, cancellationToken).ConfigureAwait(false);
            Log.Information("[GameSessionBridge] 已为游戏内插件换取新的 session ticket");
            return new BridgeResponse("Ok", Ticket: ticket);
        }
        catch (LoginSessionExpiredException ex)
        {
            Log.Warning(ex, "[GameSessionBridge] 登录会话已过期且无法自动续期");
            return new BridgeResponse("SessionExpired", Message: ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GameSessionBridge] 刷新 session ticket 时发生上游异常");
            return new BridgeResponse("UpstreamError", Message: "刷新登录票据失败，请稍后重试");
        }
    }

    private bool IsTokenValid
    (
        string? token
    )
    {
        if (string.IsNullOrEmpty(token))
            return false;

        var candidateBytes = Encoding.UTF8.GetBytes(token);
        return CryptographicOperations.FixedTimeEquals(candidateBytes, expectedTokenBytes);
    }

    private static async Task<BridgeRequest?> ReadRequestAsync
    (
        Stream            stream,
        CancellationToken cancellationToken
    )
    {
        var buffer     = new byte[MAX_REQUEST_BYTES];
        var totalBytes = 0;

        while (totalBytes < MAX_REQUEST_BYTES)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalBytes, 1), cancellationToken).ConfigureAwait(false);

            if (read == 0)
                break;

            if (buffer[totalBytes] == (byte)'\n')
                break;

            totalBytes += read;
        }

        if (totalBytes == 0)
            return null;

        try
        {
            return JsonSerializer.Deserialize<BridgeRequest>(buffer.AsSpan(0, totalBytes), SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task WriteResponseAsync
    (
        Stream            stream,
        BridgeResponse    response,
        CancellationToken cancellationToken
    )
    {
        var buffer = new ArrayBufferWriter<byte>(256);

        await using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("code", response.Code);

            if (response.Ticket != null)
                writer.WriteString("ticket", response.Ticket);

            if (response.Message != null)
                writer.WriteString("message", response.Message);

            writer.WriteEndObject();
        }

        await stream.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(LineFeed,             cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record BridgeRequest
    (
        string? Token,
        string? Action
    );

    private sealed record BridgeResponse
    (
        string  Code,
        string? Ticket  = null,
        string? Message = null
    );
}
