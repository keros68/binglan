using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace BingLan.Core.Services;

/// <summary>The installer attached to a release, with the checksum published for it.</summary>
public sealed record UpdateAsset(
    string Name,
    Uri DownloadUrl,
    long Size,
    string Sha256,
    Uri? FallbackDownloadUrl = null);

/// <summary>
/// A published release. <see cref="Installer"/> is null when the release has no installer
/// that can be verified; it can then only be opened on its release page.
/// </summary>
public sealed record UpdateRelease(Version Version, string Notes, Uri PageUrl, UpdateAsset? Installer);

/// <summary>Turns release notes written in Markdown into plain text for the settings page.</summary>
public static class UpdateNotesText
{
    /// <summary>
    /// Drops heading marks, ** bold and code marks, keeps link text, shows list items with a
    /// bullet and collapses runs of blank lines. The settings page shows the notes in a plain
    /// text box, where the raw marks read as noise.
    /// </summary>
    public static string ToPlainText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var lines = new List<string>();
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            var indent = line[..(line.Length - trimmed.Length)];
            if (trimmed.StartsWith('#'))
            {
                trimmed = trimmed.TrimStart('#').TrimStart();
            }
            else if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                trimmed = "• " + trimmed[2..];
            }
            trimmed = System.Text.RegularExpressions.Regex.Replace(trimmed, @"\[([^\]]+)\]\([^)]+\)", "$1");
            // 只去掉 ** 粗体：__ 常出现在文件名里（如 __init__.py），不当作标记。
            trimmed = trimmed.Replace("**", string.Empty, StringComparison.Ordinal)
                .Replace("`", string.Empty, StringComparison.Ordinal);
            var text = indent + trimmed;
            if (text.Length == 0 && (lines.Count == 0 || lines[^1].Length == 0))
            {
                continue;
            }
            lines.Add(text);
        }
        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
        return string.Join(Environment.NewLine, lines);
    }
}

public enum UpdateCheckStatus
{
    UpToDate,
    Available,
    Failed
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    UpdateRelease? Release,
    string? ErrorMessage,
    DateTimeOffset? RetryAfterUtc = null);

public sealed class UpdateDownloadException(string message) : Exception(message);

// 更新客户端：优先从自有镜像（dl.binglan.win）检查与下载，不可用时自动回退 GitHub Releases；不发送任何个人数据。
public sealed class UpdateService
{
    public const string MirrorHost = "dl.binglan.win";
    public const string MirrorLatestManifestEndpoint = "https://dl.binglan.win/latest.json";
    public const string LatestReleaseEndpoint = "https://api.github.com/repos/keros68/binglan/releases/latest";
    public const string LatestReleasePageEndpoint = "https://github.com/keros68/binglan/releases/latest";
    public const string ReleaseByTagEndpointPrefix = "https://api.github.com/repos/keros68/binglan/releases/tags/";
    public const string ReleaseTagPagePrefix = "https://github.com/keros68/binglan/releases/tag/";
    public const string ReleaseDownloadPrefix = "https://github.com/keros68/binglan/releases/download/";
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan MaxRateLimitCooldown = TimeSpan.FromHours(2);
    public const long MaximumInstallerBytes = 200L * 1024 * 1024;

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxMirrorTimeout = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan MaxOriginProbeTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromHours(1);
    private static readonly TimeSpan MaxTagApiTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultDownloadIdleTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultRateLimitCooldown = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DefaultPooledConnectionLifetime = TimeSpan.FromMinutes(15);
    private const long MaxValidUnixTimeSeconds = 253402300799L;
    private const int MaxTrustedRedirects = 5;
    private const int SupportedMirrorManifestSchemaVersion = 1;
    private const string InstallerPrefix = "BingLan-Setup-";
    private const string ChecksumsFileName = "SHA256SUMS.txt";
    private const int MaxChecksumsBytes = 64 * 1024;
    private const int MaxManifestBytes = 256 * 1024;
    private const int MaxErrorBodyBytes = 4 * 1024;
    private const string FallbackReleaseNotes = "当前无法从 GitHub 接口获取更新说明，可前往发布页查看完整更新内容。";
    private static readonly string[] TrustedDownloadHosts =
    [
        MirrorHost,
        "github.com",
        "release-assets.githubusercontent.com",
        "objects.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    private readonly HttpClient _httpClient;
    private readonly HttpClient _noRedirectClient;
    private readonly TimeProvider _time;

    public UpdateService(Version currentVersion, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
        : this(currentVersion, handler, noRedirectHandler: handler, timeout, timeProvider: null)
    {
    }

    public static UpdateService Create(
        Version currentVersion,
        HttpMessageHandler? handler = null,
        HttpMessageHandler? noRedirectHandler = null,
        TimeSpan? timeout = null,
        TimeProvider? timeProvider = null) =>
        new(currentVersion, handler, noRedirectHandler, timeout, timeProvider);

    private UpdateService(
        Version currentVersion,
        HttpMessageHandler? handler,
        HttpMessageHandler? noRedirectHandler,
        TimeSpan? timeout,
        TimeProvider? timeProvider)
    {
        CurrentVersion = Normalize(currentVersion);
        CheckTimeout = timeout ?? DefaultTimeout;
        _time = timeProvider ?? TimeProvider.System;
        var userAgent = new ProductInfoHeaderValue("BingLan", CurrentVersion.ToString(3));

        _httpClient = CreateClient(
            handler ?? new SocketsHttpHandler
            {
                UseCookies = false,
                PooledConnectionLifetime = DefaultPooledConnectionLifetime
            },
            disposeHandler: handler is null,
            userAgent);
        _noRedirectClient = CreateClient(
            noRedirectHandler ?? new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = DefaultPooledConnectionLifetime
            },
            disposeHandler: noRedirectHandler is null,
            userAgent);
    }

    public Version CurrentVersion { get; }

    public TimeSpan CheckTimeout { get; }

    // 时钟被调回时 last 会晚于 now，此时也视为到期，避免长时间不再检查。
    public static bool IsAutoCheckDue(DateTimeOffset? lastCheckedAt, DateTimeOffset now) =>
        IsAutoCheckDue(lastCheckedAt, now, retryAfterUtc: null);

    public static bool IsAutoCheckDue(DateTimeOffset? lastCheckedAt, DateTimeOffset now, DateTimeOffset? retryAfterUtc) =>
        IsRetryAllowed(retryAfterUtc, now)
        && (lastCheckedAt is not { } last || last > now || now - last >= AutoCheckInterval);

    // 限流冷却期未到时不重复自动重试；若系统时钟被大幅调回超过最大冷却上限则解除锁定。
    public static bool IsRetryAllowed(DateTimeOffset? retryAfterUtc, DateTimeOffset now) =>
        retryAfterUtc is not { } retryAfter
        || now >= retryAfter
        || retryAfter - now > MaxRateLimitCooldown;

    public static string FormatRateLimitMessage(DateTimeOffset? retryAfterUtc, TimeZoneInfo? localTimeZone = null)
    {
        if (retryAfterUtc is { } resetUtc)
        {
            var local = TimeZoneInfo.ConvertTime(resetUtc, localTimeZone ?? TimeZoneInfo.Local);
            return $"GitHub 访问受限（当前出口 IP 请求过多），请于 {local.ToString("HH:mm", CultureInfo.InvariantCulture)} 后重试或前往发布页查看";
        }
        return "GitHub 访问受限（当前出口 IP 请求过多），请稍后重试或前往发布页查看";
    }

    public static bool IsTrustedDownloadUri(Uri? uri) =>
        uri is not null
        && uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && TrustedDownloadHosts.Any(host => string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase));

    public static bool TryParseLatestRedirectLocation(
        Uri? location,
        Uri requestUri,
        out string tag,
        out Version version,
        out Uri pageUrl)
    {
        tag = string.Empty;
        version = new Version(0, 0, 0);
        pageUrl = requestUri;
        if (location is null)
        {
            return false;
        }

        var resolved = location.IsAbsoluteUri ? location : new Uri(requestUri, location);
        if (resolved.Scheme != Uri.UriSchemeHttps
            || !resolved.IsDefaultPort
            || !string.Equals(resolved.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(resolved.Query)
            || !string.IsNullOrEmpty(resolved.Fragment))
        {
            return false;
        }

        const string tagPathPrefix = "/keros68/binglan/releases/tag/";
        if (!resolved.AbsolutePath.StartsWith(tagPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rawTag = resolved.AbsolutePath[tagPathPrefix.Length..].TrimEnd('/');
        if (string.IsNullOrEmpty(rawTag)
            || rawTag.Any(char.IsWhiteSpace)
            || rawTag.Contains('/')
            || rawTag.Contains('\\')
            || rawTag.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (ParseVersion(rawTag) is not { } parsedVersion)
        {
            return false;
        }

        tag = rawTag;
        version = parsedVersion;
        pageUrl = new Uri($"{ReleaseTagPagePrefix}{Uri.EscapeDataString(tag)}");
        return true;
    }

    public static bool TryParseSha256FromChecksums(string content, string expectedFileName, out string sha256)
    {
        sha256 = string.Empty;
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(expectedFileName))
        {
            return false;
        }

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim().TrimStart('\uFEFF');
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var separatorIndex = trimmed.IndexOfAny([' ', '\t']);
            if (separatorIndex != 64)
            {
                continue;
            }

            var candidateHash = trimmed[..64];
            if (!candidateHash.All(Uri.IsHexDigit))
            {
                continue;
            }

            var filePart = trimmed[64..].TrimStart(' ', '\t');
            if (filePart.StartsWith('*'))
            {
                filePart = filePart[1..];
            }

            if (string.Equals(filePart, expectedFileName, StringComparison.OrdinalIgnoreCase))
            {
                sha256 = candidateHash;
                return true;
            }
        }

        return false;
    }

    public static Version? ParseVersion(string? tag)
    {
        var text = tag?.Trim() ?? string.Empty;
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }
        return Version.TryParse(text, out var version) ? Normalize(version) : null;
    }

    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build));

    /// <summary>
    /// Formats the persistent update badge label for the settings sidebar, or returns null
    /// when no newer release is available.
    /// </summary>
    public static string? FormatAvailableBadgeText(UpdateRelease? available) =>
        available is null ? null : $"有新版本 {Normalize(available.Version).ToString(3)}";

    public static UpdateRelease? ParseMirrorRelease(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (root.TryGetProperty("schema_version", out var schemaElement)
            && (schemaElement.ValueKind != JsonValueKind.Number
                || !schemaElement.TryGetInt32(out var schemaVersion)
                || schemaVersion != SupportedMirrorManifestSchemaVersion))
        {
            return null;
        }
        return ParseReleaseElement(root);
    }

    public static UpdateRelease? ParseRelease(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ParseReleaseElement(document.RootElement);
    }

    private static UpdateRelease? ParseReleaseElement(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || ReadBool(root, "draft") || ReadBool(root, "prerelease")
            || ParseVersion(ReadString(root, "tag_name")) is not { } version
            || !Uri.TryCreate(ReadString(root, "html_url"), UriKind.Absolute, out var page)
            || !IsTrustedReleasePageUri(page))
        {
            return null;
        }

        UpdateAsset? installer = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            installer = assets.EnumerateArray()
                .Select(ParseInstaller)
                .FirstOrDefault(asset => asset is not null);
        }

        return new UpdateRelease(version, ReadString(root, "body")?.Trim() ?? string.Empty, page, installer);
    }

    public TimeSpan DownloadIdleTimeout { get; set; } = DefaultDownloadIdleTimeout;

    public async Task<UpdateCheckResult> CheckAsync(
        CancellationToken cancellationToken = default,
        bool verifyMirrorUpToDateWithOrigin = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            if (await TryCheckViaMirrorAsync(cancellationToken, timeout.Token).ConfigureAwait(false) is { } mirrorResult)
            {
                if (mirrorResult.Status == UpdateCheckStatus.UpToDate && verifyMirrorUpToDateWithOrigin)
                {
                    var originRelease = await TryVerifyNewerReleaseFromOriginAsync(cancellationToken, timeout.Token)
                        .ConfigureAwait(false);
                    if (originRelease is not null)
                    {
                        return originRelease;
                    }
                }
                return mirrorResult;
            }

            var discovery = await TryDiscoverLatestReleaseAsync(cancellationToken, timeout.Token).ConfigureAwait(false);
            if (discovery.HardFailure is { } hardFailure)
            {
                return hardFailure;
            }

            if (discovery.Discovered is { } latest)
            {
                if (latest.Version <= CurrentVersion)
                {
                    return new UpdateCheckResult(UpdateCheckStatus.UpToDate, null, null);
                }

                return await ResolveNewerReleaseAsync(latest, cancellationToken, timeout.Token).ConfigureAwait(false);
            }

            return await CheckViaLatestApiAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or HttpRequestException
            or IOException
            or JsonException)
        {
            return ClassifyException(exception, cancellationToken);
        }
    }

    /// <summary>
    /// Downloads the installer into <paramref name="directory"/> and returns its path once
    /// its size and SHA-256 match what the release lists; otherwise the file is deleted
    /// and an <see cref="UpdateDownloadException"/> says why.
    /// </summary>
    public async Task<string> DownloadAsync(
        UpdateAsset asset,
        string directory,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (!IsTrustedDownloadUri(asset.DownloadUrl))
        {
            throw new UpdateDownloadException("下载地址不受信任");
        }
        if (asset.Size is <= 0 or > MaximumInstallerBytes)
        {
            throw new UpdateDownloadException("下载的文件大小与发布信息不符");
        }

        using var timeout = new CancellationTokenSource(DownloadTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var token = linked.Token;
        var path = Path.Combine(directory, Path.GetFileName(asset.Name));
        var created = false;
        try
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            await using var target = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 1, FileOptions.Asynchronous);
            created = true;
            var handle = target.SafeFileHandle;

            // 仅对自有镜像的大文件分段。两路共用待下载的区间，限制请求数和并发连接数。
            var count = asset.DownloadUrl.Host.Equals(MirrorHost, StringComparison.OrdinalIgnoreCase)
                ? (int)Math.Clamp(asset.Size / (4 * 1024 * 1024), 1, 8)
                : 1;
            var parts = Enumerable.Range(0, count)
                .Select(i => new DownloadPart(asset.Size * i / count, asset.Size * (i + 1) / count))
                .ToArray();
            var progressLock = new Lock();
            long received = 0;
            var lastReport = _time.GetTimestamp();

            void Report(int bytes)
            {
                lock (progressLock)
                {
                    received += bytes;
                    var now = _time.GetTimestamp();
                    if (received == asset.Size || _time.GetElapsedTime(lastReport, now) >= TimeSpan.FromMilliseconds(300))
                    {
                        progress?.Report((double)received / asset.Size);
                        lastReport = now;
                    }
                }
            }

            void RestartAsSingleDownload()
            {
                target.SetLength(0);
                parts = [new DownloadPart(0, asset.Size)];
                received = 0;
                progress?.Report(0);
            }

            async Task DownloadFromAsync(Uri uri)
            {
                var resumeAvailable = true;
                var reusedOtherSource = received > 0;
                while (true)
                {
                    try
                    {
                        await Parallel.ForEachAsync(parts.Where(part => part.Next < part.End),
                            new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token },
                            (part, ct) => DownloadPartAsync(uri, asset.Size, part, handle, Report, ct))
                            .ConfigureAwait(false);
                    }
                    catch (RangeNotSupportedException)
                    {
                        // 服务器忽略或拒绝 Range 时，所有写入均已停止，再按普通 GET 取整个文件。
                        RestartAsSingleDownload();
                        resumeAvailable = false;
                        reusedOtherSource = false;
                        continue;
                    }
                    catch (UpdateDownloadException) when (resumeAvailable && received > 0 && received < asset.Size)
                    {
                        token.ThrowIfCancellationRequested();
                        resumeAvailable = false;
                        continue;
                    }

                    if (received != asset.Size || target.Length != asset.Size)
                    {
                        throw new UpdateDownloadException("下载的文件大小与发布信息不符");
                    }
                    target.Position = 0;
                    var digest = await SHA256.HashDataAsync(target, token).ConfigureAwait(false);
                    if (Convert.ToHexString(digest).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    if (!reusedOtherSource)
                    {
                        throw new UpdateDownloadException("下载的文件校验失败");
                    }
                    // 跨源续传时校验失败，无法判断哪一段有误，只从备用源重新取一次整包。
                    RestartAsSingleDownload();
                    reusedOtherSource = false;
                }
            }

            try
            {
                await DownloadFromAsync(asset.DownloadUrl).ConfigureAwait(false);
            }
            catch (UpdateDownloadException) when (!token.IsCancellationRequested
                && asset.FallbackDownloadUrl is { } fallback
                && IsTrustedDownloadUri(fallback) && fallback != asset.DownloadUrl)
            {
                if (received == 0 || received == asset.Size)
                {
                    RestartAsSingleDownload();
                }
                await DownloadFromAsync(fallback).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            return path;
        }
        catch (Exception exception)
        {
            if (created)
            {
                TryDelete(path);
            }
            if (exception is UntrustedDownloadRedirectException)
            {
                throw new UpdateDownloadException("下载地址不受信任");
            }
            if (cancellationToken.IsCancellationRequested || timeout.IsCancellationRequested)
            {
                throw new UpdateDownloadException(cancellationToken.IsCancellationRequested ? "下载已取消" : "下载超时，请稍后重试");
            }
            if (exception is IOException or UnauthorizedAccessException)
            {
                throw new UpdateDownloadException("无法保存下载的文件");
            }
            throw;
        }
    }

    private sealed class DownloadPart(long start, long end)
    {
        public long Next { get; set; } = start;
        public long End { get; } = end;
    }

    private sealed class UntrustedDownloadRedirectException : Exception;
    private sealed class RangeNotSupportedException : Exception;
    private sealed class InstallerWriteException(IOException cause) : IOException("无法保存下载的文件", cause);

    private async ValueTask DownloadPartAsync(
        Uri uri,
        long size,
        DownloadPart part,
        SafeFileHandle target,
        Action<int> report,
        CancellationToken cancellationToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var idleTimeout = DownloadIdleTimeout > TimeSpan.Zero ? DownloadIdleTimeout : Timeout.InfiniteTimeSpan;
        idle.CancelAfter(idleTimeout);
        var token = idle.Token;
        try
        {
            var range = part.Next == 0 && part.End == size ? null : new RangeHeaderValue(part.Next, part.End - 1);
            var (trusted, untrustedRedirect) = await SendWithTrustedRedirectsAsync(HttpMethod.Get, uri, token, range)
                .ConfigureAwait(false);
            if (untrustedRedirect)
            {
                throw new UntrustedDownloadRedirectException();
            }
            using var response = trusted ?? throw new UpdateDownloadException("网络请求失败");
            if (range is not null && response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                throw new RangeNotSupportedException();
            }
            if (!response.IsSuccessStatusCode)
            {
                var failure = await BuildFailureFromResponseAsync(response, token).ConfigureAwait(false);
                throw new UpdateDownloadException(failure.ErrorMessage ?? "网络请求失败");
            }
            if (range is not null || response.StatusCode == HttpStatusCode.PartialContent)
            {
                var actual = response.Content.Headers.ContentRange;
                if (response.StatusCode != HttpStatusCode.PartialContent || actual is null
                    || !actual.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase)
                    || actual.From != part.Next || actual.To != part.End - 1 || actual.Length != size)
                {
                    throw new UpdateDownloadException("下载的文件范围与发布信息不符");
                }
            }
            if (response.Content.Headers.ContentLength is { } length && length != part.End - part.Next)
            {
                throw new UpdateDownloadException("下载的文件大小与发布信息不符");
            }

            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[81920];
            while (true)
            {
                idle.CancelAfter(idleTimeout);
                var read = await source.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                if (read > part.End - part.Next)
                {
                    throw new UpdateDownloadException("下载的文件大小与发布信息不符");
                }
                try
                {
                    await RandomAccess.WriteAsync(target, buffer.AsMemory(0, read), part.Next, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (IOException exception)
                {
                    throw new InstallerWriteException(exception);
                }
                part.Next += read;
                report(read);
            }
            if (part.Next != part.End)
            {
                throw new UpdateDownloadException("下载的文件大小与发布信息不符");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateDownloadException("下载连接超时，请稍后重试");
        }
        catch (HttpRequestException exception)
        {
            throw new UpdateDownloadException(ClassifyHttpRequestException(exception).ErrorMessage ?? "网络请求失败");
        }
        catch (IOException exception) when (exception is not InstallerWriteException)
        {
            throw new UpdateDownloadException("网络连接中断，请稍后重试");
        }
    }

    private async Task<UpdateCheckResult?> TryCheckViaMirrorAsync(
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        var mirrorBudget = TimeSpan.FromTicks(Math.Min(MaxMirrorTimeout.Ticks, Math.Max(1, CheckTimeout.Ticks / 2)));
        using var mirrorTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeoutToken);
        mirrorTimeout.CancelAfter(mirrorBudget);
        var mirrorToken = mirrorTimeout.Token;
        var requestUri = new Uri(MirrorLatestManifestEndpoint);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var response = await _noRedirectClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, mirrorToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var finalUri = response.RequestMessage?.RequestUri ?? requestUri;
            if (!IsTrustedDownloadUri(finalUri)
                || response.Content.Headers.ContentLength is > MaxManifestBytes)
            {
                return null;
            }

            var json = await ReadBoundedStringAsync(response.Content, MaxManifestBytes + 1, mirrorToken)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxManifestBytes)
            {
                return null;
            }

            var release = ParseMirrorRelease(json);
            if (release is null)
            {
                return null;
            }

            if (release.Version <= CurrentVersion)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, null, null);
            }

            // 镜像清单仅在携带可验证安装包时直接生效，缺失时回退 GitHub 获取完整信息。
            return release.Installer is not null
                ? new UpdateCheckResult(UpdateCheckStatus.Available, release, null)
                : null;
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or HttpRequestException
            or IOException
            or JsonException)
        {
            return null;
        }
    }

    private async Task<UpdateCheckResult?> TryVerifyNewerReleaseFromOriginAsync(
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        var probeBudget = TimeSpan.FromTicks(Math.Min(MaxOriginProbeTimeout.Ticks, Math.Max(1, CheckTimeout.Ticks / 3)));
        using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeoutToken);
        probeTimeout.CancelAfter(probeBudget);

        try
        {
            var discovery = await TryDiscoverLatestReleaseAsync(callerToken, probeTimeout.Token)
                .ConfigureAwait(false);
            if (discovery.Discovered is not { } latest || latest.Version <= CurrentVersion)
            {
                return null;
            }

            return await ResolveNewerReleaseAsync(latest, callerToken, timeoutToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or HttpRequestException
            or IOException
            or JsonException)
        {
            return null;
        }
    }

    private sealed record DiscoveredRelease(string Tag, Version Version, Uri PageUrl);

    private sealed record DiscoveryOutcome(DiscoveredRelease? Discovered, UpdateCheckResult? HardFailure);

    private sealed record TagApiOutcome(UpdateRelease? Release, bool IsRateLimited, DateTimeOffset? RetryAfterUtc);

    private async Task<DiscoveryOutcome> TryDiscoverLatestReleaseAsync(
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        var requestUri = new Uri(LatestReleasePageEndpoint);
        // 发现阶段最多占总超时的一半，以便 github.com 阻塞时仍保留预算回退到 api.github.com。
        var discoveryBudget = TimeSpan.FromTicks(Math.Max(1, CheckTimeout.Ticks / 2));
        using var discoveryTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeoutToken);
        discoveryTimeout.CancelAfter(discoveryBudget);
        var discoveryToken = discoveryTimeout.Token;

        try
        {
            using (var headRequest = new HttpRequestMessage(HttpMethod.Head, requestUri))
            using (var headResponse = await _noRedirectClient
                .SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, discoveryToken)
                .ConfigureAwait(false))
            {
                if (TryExtractDiscoveredRelease(headResponse, requestUri, out var discovered))
                {
                    return new DiscoveryOutcome(discovered, null);
                }

                if (IsRateLimitedHeaderOrReason(headResponse))
                {
                    return new DiscoveryOutcome(null, BuildRateLimitFailure(headResponse));
                }

                // 代理阻断 github.com（407）或 5xx 时直接回退 api.github.com，避免仅放行 API 端点时退化。
                if (headResponse.StatusCode == HttpStatusCode.ProxyAuthenticationRequired
                    || (int)headResponse.StatusCode is >= 500 and <= 599)
                {
                    return new DiscoveryOutcome(null, null);
                }
            }

            // 部分代理或网关不支持 HEAD 或返回非 301/302 时，回退 GET（仅读响应头）。
            using var getRequest = new HttpRequestMessage(HttpMethod.Get, requestUri);
            using var getResponse = await _noRedirectClient
                .SendAsync(getRequest, HttpCompletionOption.ResponseHeadersRead, discoveryToken)
                .ConfigureAwait(false);
            if (TryExtractDiscoveredRelease(getResponse, requestUri, out var getDiscovered))
            {
                return new DiscoveryOutcome(getDiscovered, null);
            }

            if (IsRateLimitedHeaderOrReason(getResponse))
            {
                return new DiscoveryOutcome(null, BuildRateLimitFailure(getResponse));
            }

            if (getResponse.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return new DiscoveryOutcome(null, null);
            }

            if (getResponse.StatusCode == HttpStatusCode.Forbidden)
            {
                var bodySnippet = await ReadBoundedStringAsync(getResponse.Content, MaxErrorBodyBytes, discoveryToken)
                    .ConfigureAwait(false);
                if (bodySnippet.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
                {
                    return new DiscoveryOutcome(null, BuildRateLimitFailure(getResponse));
                }
                // 非限流 403 允许回退 api.github.com，避免仅 github.com 受阻时相对旧版退化。
                return new DiscoveryOutcome(null, null);
            }

            return new DiscoveryOutcome(null, null);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or HttpRequestException
            or IOException)
        {
            // github.com 不可达、代理隧道受阻或超时时先回退尝试 api.github.com，避免相对旧版产生网络兼容性退化。
            return new DiscoveryOutcome(null, null);
        }
    }

    private static bool TryExtractDiscoveredRelease(
        HttpResponseMessage response,
        Uri requestUri,
        out DiscoveredRelease? discovered)
    {
        discovered = null;
        if (IsRedirectStatus(response.StatusCode)
            && TryParseLatestRedirectLocation(response.Headers.Location, requestUri, out var tag, out var version, out var pageUrl))
        {
            discovered = new DiscoveredRelease(tag, version, pageUrl);
            return true;
        }

        // 若外部注入了自动跟随重定向的 handler，2xx 最终 RequestUri 仍指向 /releases/tag/ 时保留零 API 路径。
        if (response.IsSuccessStatusCode
            && TryParseLatestRedirectLocation(response.RequestMessage?.RequestUri, requestUri, out var finalTag, out var finalVersion, out var finalPageUrl))
        {
            discovered = new DiscoveredRelease(finalTag, finalVersion, finalPageUrl);
            return true;
        }

        return false;
    }

    private async Task<UpdateCheckResult> ResolveNewerReleaseAsync(
        DiscoveredRelease discovered,
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        var tagOutcome = await TryFetchReleaseByTagAsync(discovered.Tag, discovered.Version, callerToken, timeoutToken)
            .ConfigureAwait(false);
        if (tagOutcome.Release is { } apiRelease)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Available, apiRelease, null);
        }

        var fallbackInstaller = await TryResolveFallbackInstallerAsync(
            discovered.Tag,
            discovered.Version,
            callerToken,
            timeoutToken).ConfigureAwait(false);
        var fallbackRelease = new UpdateRelease(
            discovered.Version,
            FallbackReleaseNotes,
            discovered.PageUrl,
            fallbackInstaller);
        var partialRetryAfterUtc = tagOutcome.IsRateLimited && fallbackInstaller is null
            ? tagOutcome.RetryAfterUtc ?? _time.GetUtcNow() + DefaultRateLimitCooldown
            : (DateTimeOffset?)null;
        return new UpdateCheckResult(UpdateCheckStatus.Available, fallbackRelease, null, partialRetryAfterUtc);
    }

    private async Task<TagApiOutcome> TryFetchReleaseByTagAsync(
        string tag,
        Version expectedVersion,
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        // 给 API 详情查询独立子超时预算（最多 5s 且不超过总超时一半），防止耗尽后阻断 SHA256SUMS 降级。
        var apiBudget = TimeSpan.FromTicks(Math.Min(MaxTagApiTimeout.Ticks, Math.Max(1, CheckTimeout.Ticks / 2)));
        using var apiTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeoutToken);
        apiTimeout.CancelAfter(apiBudget);
        var apiToken = apiTimeout.Token;
        try
        {
            var endpoint = $"{ReleaseByTagEndpointPrefix}{Uri.EscapeDataString(tag)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, apiToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var isRateLimited = IsRateLimitedHeaderOrReason(response);
                if (!isRateLimited && response.StatusCode == HttpStatusCode.Forbidden)
                {
                    var bodySnippet = await ReadBoundedStringAsync(response.Content, MaxErrorBodyBytes, apiToken)
                        .ConfigureAwait(false);
                    isRateLimited = bodySnippet.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
                }
                var retryAfterUtc = isRateLimited
                    ? TryParseRetryAfterUtc(response, _time.GetUtcNow())
                    : null;
                return new TagApiOutcome(null, isRateLimited, retryAfterUtc);
            }
            var json = await response.Content.ReadAsStringAsync(apiToken).ConfigureAwait(false);
            var release = ParseRelease(json);
            return new TagApiOutcome(
                release is not null && release.Version == expectedVersion ? release : null,
                IsRateLimited: false,
                RetryAfterUtc: null);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or HttpRequestException
            or IOException
            or JsonException)
        {
            return new TagApiOutcome(null, IsRateLimited: false, RetryAfterUtc: null);
        }
    }

    private async Task<UpdateAsset?> TryResolveFallbackInstallerAsync(
        string tag,
        Version version,
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        try
        {
            var escapedTag = Uri.EscapeDataString(tag);
            var installerName = $"{InstallerPrefix}{version.ToString(3)}.exe";
            var checksumsUri = new Uri($"{ReleaseDownloadPrefix}{escapedTag}/{ChecksumsFileName}");
            var downloadUri = new Uri($"{ReleaseDownloadPrefix}{escapedTag}/{installerName}");

            string sha256;
            var (trustedChecksumsResponse, checksumsUntrusted) = await SendWithTrustedRedirectsAsync(
                HttpMethod.Get,
                checksumsUri,
                timeoutToken).ConfigureAwait(false);
            if (checksumsUntrusted || trustedChecksumsResponse is null)
            {
                trustedChecksumsResponse?.Dispose();
                return null;
            }
            using (var checksumsResponse = trustedChecksumsResponse)
            {
                if (!checksumsResponse.IsSuccessStatusCode)
                {
                    return null;
                }
                if (checksumsResponse.Content.Headers.ContentLength is > MaxChecksumsBytes)
                {
                    return null;
                }
                var checksumsText = await ReadBoundedStringAsync(
                    checksumsResponse.Content,
                    MaxChecksumsBytes,
                    timeoutToken).ConfigureAwait(false);
                if (!TryParseSha256FromChecksums(checksumsText, installerName, out sha256))
                {
                    return null;
                }
            }

            var (trustedHeadResponse, headUntrusted) = await SendWithTrustedRedirectsAsync(
                HttpMethod.Head,
                downloadUri,
                timeoutToken).ConfigureAwait(false);
            if (headUntrusted || trustedHeadResponse is null)
            {
                trustedHeadResponse?.Dispose();
                return null;
            }
            using var headResponse = trustedHeadResponse;
            if (!headResponse.IsSuccessStatusCode)
            {
                return null;
            }
            if (headResponse.Content.Headers.ContentLength is not { } size
                || size <= 0
                || size > MaximumInstallerBytes)
            {
                return null;
            }

            return new UpdateAsset(installerName, downloadUri, size, sha256);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or HttpRequestException
            or IOException)
        {
            return null;
        }
    }

    private async Task<(HttpResponseMessage? Response, bool UntrustedRedirect)> SendWithTrustedRedirectsAsync(
        HttpMethod method,
        Uri initialUri,
        CancellationToken cancellationToken,
        RangeHeaderValue? range = null)
    {
        var currentUri = initialUri;
        for (var hop = 0; hop <= MaxTrustedRedirects; hop++)
        {
            if (!IsTrustedDownloadUri(currentUri))
            {
                return (null, true);
            }

            using var request = new HttpRequestMessage(method, currentUri);
            request.Headers.Range = range;
            var response = await _noRedirectClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (IsRedirectStatus(response.StatusCode))
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null)
                {
                    return (null, false);
                }

                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                if (!IsTrustedDownloadUri(nextUri))
                {
                    return (null, true);
                }
                currentUri = nextUri;
                continue;
            }

            var finalUri = response.RequestMessage?.RequestUri ?? currentUri;
            if (!IsTrustedDownloadUri(finalUri))
            {
                response.Dispose();
                return (null, true);
            }

            return (response, false);
        }

        return (null, false);
    }

    private async Task<UpdateCheckResult> CheckViaLatestApiAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseEndpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return await BuildFailureFromResponseAsync(response, cancellationToken).ConfigureAwait(false);
        }
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var release = ParseRelease(json);
        return release is not null && release.Version > CurrentVersion
            ? new UpdateCheckResult(UpdateCheckStatus.Available, release, null)
            : new UpdateCheckResult(UpdateCheckStatus.UpToDate, null, null);
    }

    private async Task<UpdateCheckResult> BuildFailureFromResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (IsRateLimitedHeaderOrReason(response))
        {
            return BuildRateLimitFailure(response);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            var bodySnippet = await ReadBoundedStringAsync(response.Content, MaxErrorBodyBytes, cancellationToken)
                .ConfigureAwait(false);
            if (bodySnippet.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            {
                return BuildRateLimitFailure(response);
            }
        }

        return BuildFailureFromStatusCode(response.StatusCode, retryAfterUtc: null, isRateLimited: false);
    }

    private UpdateCheckResult BuildRateLimitFailure(HttpResponseMessage response)
    {
        var retryAfterUtc = TryParseRetryAfterUtc(response, _time.GetUtcNow());
        return BuildFailureFromStatusCode(response.StatusCode, retryAfterUtc, isRateLimited: true);
    }

    private UpdateCheckResult BuildFailureFromStatusCode(
        HttpStatusCode statusCode,
        DateTimeOffset? retryAfterUtc,
        bool isRateLimited)
    {
        if (isRateLimited || statusCode == HttpStatusCode.TooManyRequests)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                null,
                FormatRateLimitMessage(retryAfterUtc, _time.LocalTimeZone),
                retryAfterUtc);
        }
        if (statusCode == HttpStatusCode.ProxyAuthenticationRequired)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "代理连接失败，请检查系统代理设置");
        }
        var code = (int)statusCode;
        if (code is >= 500 and <= 599)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, $"GitHub 服务暂时不可用（HTTP {code}），请稍后重试");
        }
        if (statusCode == HttpStatusCode.Forbidden)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "GitHub 拒绝访问（HTTP 403），请检查网络或代理设置");
        }
        return new UpdateCheckResult(UpdateCheckStatus.Failed, null, $"更新服务返回异常（HTTP {code}）");
    }

    private UpdateCheckResult ClassifyException(Exception exception, CancellationToken callerToken) =>
        exception switch
        {
            OperationCanceledException => new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                null,
                callerToken.IsCancellationRequested ? "请求已取消" : "请求超时"),
            JsonException => new UpdateCheckResult(UpdateCheckStatus.Failed, null, "返回数据无法解析"),
            HttpRequestException httpException => ClassifyHttpRequestException(httpException),
            IOException => new UpdateCheckResult(UpdateCheckStatus.Failed, null, "网络连接中断，请稍后重试"),
            _ => new UpdateCheckResult(UpdateCheckStatus.Failed, null, "网络请求失败")
        };

    private UpdateCheckResult ClassifyHttpRequestException(HttpRequestException exception)
    {
        if (exception.HttpRequestError == HttpRequestError.ProxyTunnelError
            || exception.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "代理连接失败，请检查系统代理设置");
        }
        if (exception.HttpRequestError == HttpRequestError.NameResolutionError)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "无法解析 GitHub 域名，请检查网络或 DNS 设置");
        }
        if (exception.HttpRequestError == HttpRequestError.SecureConnectionError
            || HasInnerException<AuthenticationException>(exception))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "安全连接（TLS）失败，请检查系统时间或代理证书");
        }
        if (exception.StatusCode is { } statusCode)
        {
            return BuildFailureFromStatusCode(
                statusCode,
                retryAfterUtc: null,
                isRateLimited: statusCode == HttpStatusCode.TooManyRequests);
        }
        return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "网络请求失败");
    }

    private static HttpClient CreateClient(
        HttpMessageHandler handler,
        bool disposeHandler,
        ProductInfoHeaderValue userAgent)
    {
        var client = new HttpClient(handler, disposeHandler)
        {
            // Downloads are bounded by the token passed to DownloadAsync instead.
            Timeout = Timeout.InfiniteTimeSpan
        };
        // GitHub's API refuses requests without a User-Agent.
        client.DefaultRequestHeaders.UserAgent.Add(userAgent);
        return client;
    }

    private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsRateLimitedHeaderOrReason(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return true;
        }
        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return false;
        }
        if (response.Headers.RetryAfter is not null)
        {
            return true;
        }
        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
            && remaining.Any(value => string.Equals(value.Trim(), "0", StringComparison.Ordinal)))
        {
            return true;
        }
        return response.ReasonPhrase?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static DateTimeOffset? TryParseRetryAfterUtc(HttpResponseMessage response, DateTimeOffset nowUtc)
    {
        var maxAllowed = nowUtc + MaxRateLimitCooldown;
        var serverDateUtc = response.Headers.Date?.ToUniversalTime();
        DateTimeOffset? candidate = null;

        if (response.Headers.RetryAfter is { } retryAfter)
        {
            if (retryAfter.Delta is { } delta && delta > TimeSpan.Zero)
            {
                candidate = delta >= MaxRateLimitCooldown ? maxAllowed : nowUtc + delta;
            }
            else if (retryAfter.Date is { } retryDate)
            {
                candidate = AdjustForServerClock(retryDate.ToUniversalTime(), serverDateUtc, nowUtc, maxAllowed);
            }
        }

        if (candidate is null
            && response.Headers.TryGetValues("X-RateLimit-Reset", out var resetValues))
        {
            foreach (var raw in resetValues)
            {
                if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds)
                    && unixSeconds > 0)
                {
                    if (unixSeconds > MaxValidUnixTimeSeconds)
                    {
                        candidate = maxAllowed;
                    }
                    else
                    {
                        var serverResetUtc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
                        candidate = AdjustForServerClock(serverResetUtc, serverDateUtc, nowUtc, maxAllowed);
                    }
                    break;
                }
            }
        }

        if (candidate is not { } parsedUtc)
        {
            return null;
        }

        if (parsedUtc > maxAllowed)
        {
            return maxAllowed;
        }
        return parsedUtc <= nowUtc ? nowUtc + TimeSpan.FromMinutes(1) : parsedUtc;
    }

    private static DateTimeOffset AdjustForServerClock(
        DateTimeOffset targetUtc,
        DateTimeOffset? serverDateUtc,
        DateTimeOffset nowUtc,
        DateTimeOffset maxAllowed)
    {
        if (serverDateUtc is not { } serverNow)
        {
            return targetUtc;
        }
        var delta = targetUtc - serverNow;
        if (delta <= TimeSpan.Zero)
        {
            return nowUtc + TimeSpan.FromMinutes(1);
        }
        return delta >= MaxRateLimitCooldown ? maxAllowed : nowUtc + delta;
    }

    private static async Task<string> ReadBoundedStringAsync(
        HttpContent? content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (content is null || maxBytes <= 0)
        {
            return string.Empty;
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[maxBytes];
        var total = 0;
        while (total < maxBytes)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            total += read;
        }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    private static bool HasInnerException<TException>(Exception exception) where TException : Exception
    {
        for (var current = exception.InnerException; current is not null; current = current.InnerException)
        {
            if (current is TException)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsTrustedReleasePageUri(Uri? uri) =>
        uri is not null
        && uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith("/keros68/binglan/releases/", StringComparison.OrdinalIgnoreCase);

    private static UpdateAsset? ParseInstaller(JsonElement asset)
    {
        var name = ReadString(asset, "name");
        var digest = ReadString(asset, "digest");
        if (name is null
            || !name.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(name) != name
            || digest is null
            || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(ReadString(asset, "browser_download_url"), UriKind.Absolute, out var url)
            || !IsTrustedDownloadUri(url)
            || !asset.TryGetProperty("size", out var sizeElement)
            || !sizeElement.TryGetInt64(out var size)
            || size <= 0
            || size > MaximumInstallerBytes)
        {
            return null;
        }

        var sha256 = digest["sha256:".Length..];
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
        {
            return null;
        }

        Uri? fallbackUrl = null;
        if (Uri.TryCreate(ReadString(asset, "fallback_download_url"), UriKind.Absolute, out var parsedFallback)
            && IsTrustedDownloadUri(parsedFallback)
            && parsedFallback != url)
        {
            fallbackUrl = parsedFallback;
        }

        return new UpdateAsset(name, url, size, sha256, fallbackUrl);
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool ReadBool(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
