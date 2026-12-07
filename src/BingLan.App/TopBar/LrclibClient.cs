using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

/// <summary>
/// Public HTTPS lyrics client for <c>https://lrclib.net</c> only.
/// Uses a single shared <see cref="HttpClient"/>, disables auto-redirects so metadata queries
/// cannot be forwarded to arbitrary hosts, enforces a 512 KiB response size cap, never writes disk
/// cache files, and never calls plaintext HTTP or undocumented music-platform scrapers.
/// </summary>
internal static class LrclibClient
{
    internal const int MaxResponseBytes = 512 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(6);
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = MaxResponseBytes
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BingLanDesktop/0.9 (+https://github.com/keros68/BingLan)");
        return client;
    }

    internal static async Task<LyricDocument> FetchAsync(
        string? title,
        string? artist,
        string? album,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        var getUri = LrclibResponseParser.BuildGetUri(title, artist, album, duration);
        if (getUri is not null && IsAllowedLrclibUri(getUri))
        {
            var body = await TryGetStringAsync(getUri, cancellationToken).ConfigureAwait(false);
            var exact = LrclibResponseParser.ParseSingleResponse(body, duration);
            if (exact.HasLines)
            {
                return exact;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        var searchUri = LrclibResponseParser.BuildSearchUri(title, artist);
        if (searchUri is not null && IsAllowedLrclibUri(searchUri))
        {
            var body = await TryGetStringAsync(searchUri, cancellationToken).ConfigureAwait(false);
            var matched = LrclibResponseParser.ParseSearchResponse(body, title, artist, album, duration);
            if (matched.HasLines)
            {
                return matched;
            }
        }

        return LyricDocument.Empty;
    }

    private static bool IsAllowedLrclibUri(Uri uri) =>
        uri.IsAbsoluteUri
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.Host, "lrclib.net", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> TryGetStringAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);
        var requestToken = timeoutCts.Token;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(requestToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            var total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(chunk, requestToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > MaxResponseBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or IOException
            or OperationCanceledException
            or JsonException
            or InvalidOperationException)
        {
            return null;
        }
    }
}
