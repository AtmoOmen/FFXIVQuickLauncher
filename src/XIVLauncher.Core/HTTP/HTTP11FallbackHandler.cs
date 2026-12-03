using System.Collections.Concurrent;
using System.Net;
using System.Net.Quic;

namespace XIVLauncher.Core.Http;

public sealed class HTTP11FallbackHandler
(
    HttpMessageHandler innerHandler
) : DelegatingHandler(innerHandler)
{
    private readonly ConcurrentDictionary<string, (Version Version, long RetryAfter)> fallbackAuthorities = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task<HttpResponseMessage> SendAsync
    (
        HttpRequestMessage request,
        CancellationToken  cancellationToken
    )
    {
        if (request.RequestUri == null)
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        var authority = request.RequestUri.GetLeftPart(UriPartial.Authority);

        if (fallbackAuthorities.TryGetValue(authority, out var entry) && Environment.TickCount64 < entry.RetryAfter && request.Version > entry.Version)
        {
            if (entry.Version == HttpVersion.Version20)
                ForceHTTP20(request);
            else if (entry.Version == HttpVersion.Version11)
                ForceHTTP11(request);
        }

        if (request.Version.Major >= 3)
            return await SendWithHTTP3FallbackAsync(request, authority, cancellationToken).ConfigureAwait(false);

        return await SendWithHTTP2FallbackAsync(request, authority, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendWithHTTP3FallbackAsync
    (
        HttpRequestMessage request,
        string             authority,
        CancellationToken  cancellationToken
    )
    {
        try
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (CanFallbackFromHTTP3(ex, request, cancellationToken))
        {
            fallbackAuthorities[authority] = (HttpVersion.Version20, Environment.TickCount64 + FALLBACK_DURATION_MS);
        }

        using var retryRequest = await CloneHTTPRequestMessageAsync(request, cancellationToken).ConfigureAwait(false);
        ForceHTTP20(retryRequest);
        return await SendWithHTTP2FallbackAsync(retryRequest, authority, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendWithHTTP2FallbackAsync
    (
        HttpRequestMessage request,
        string             authority,
        CancellationToken  cancellationToken
    )
    {
        try
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (CanFallbackFromHTTP2(ex, request, cancellationToken))
        {
            fallbackAuthorities[authority] = (HttpVersion.Version11, Environment.TickCount64 + FALLBACK_DURATION_MS);
        }

        using var retryRequest = await CloneHTTPRequestMessageAsync(request, cancellationToken).ConfigureAwait(false);
        ForceHTTP11(retryRequest);
        return await base.SendAsync(retryRequest, cancellationToken).ConfigureAwait(false);
    }

    private static bool CanFallbackFromHTTP3
    (
        Exception          exception,
        HttpRequestMessage request,
        CancellationToken  cancellationToken
    ) =>
        request.Version.Major >= 3                                              &&
        (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head) &&
        !cancellationToken.IsCancellationRequested                              &&
        exception is QuicException or OperationCanceledException or HttpRequestException
        {
            HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.HttpProtocolError
            or HttpRequestError.VersionNegotiationError
        };

    private static bool CanFallbackFromHTTP2
    (
        Exception          exception,
        HttpRequestMessage request,
        CancellationToken  cancellationToken
    ) =>
        request.Version.Major == 2                                              &&
        (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head) &&
        !cancellationToken.IsCancellationRequested                              &&
        exception is HttpRequestException { HttpRequestError: HttpRequestError.HttpProtocolError or HttpRequestError.VersionNegotiationError } or
            HttpIOException { HttpRequestError: HttpRequestError.HttpProtocolError };

    private static void ForceHTTP20
    (
        HttpRequestMessage request
    )
    {
        request.Version       = HttpVersion.Version20;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
    }

    private static void ForceHTTP11
    (
        HttpRequestMessage request
    )
    {
        request.Version       = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
    }

    private static async Task<HttpRequestMessage> CloneHTTPRequestMessageAsync
    (
        HttpRequestMessage request,
        CancellationToken  cancellationToken
    )
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);

        foreach (var header in request.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

        if (request.Content == null)
            return clone;

        var ms = new MemoryStream();

        try
        {
            await request.Content.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await ms.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        ms.Position   = 0;
        clone.Content = new StreamContent(ms);

        foreach (var header in request.Content.Headers)
            clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);

        return clone;
    }

    #region Constants

    private const long FALLBACK_DURATION_MS = 5L * 60 * 1000;

    #endregion
}
