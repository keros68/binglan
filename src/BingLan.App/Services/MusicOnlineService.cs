using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>Result of asking the companion whether one track can play.</summary>
public sealed record MusicInspectResult(
    bool Valid,
    bool PreviewOnly,
    string? Url,
    string? Bitrate,
    string? Size,
    string? Status);

/// <summary>
/// Three-way verdict of probing the companion's admin session
/// (GET /music/cookies): logged in, initialized-but-logged-out, or not
/// initialized yet — the two 401 shapes are told apart by the
/// setupRequired flag in the error body (verified on the real binary).
/// Unreachable means the companion could not be asked at all.
/// </summary>
public enum MusicSetupState
{
    LoggedIn,
    NotLoggedIn,
    SetupRequired,
    Unreachable
}

/// <summary>
/// Outcome of a setup/login attempt; failures are reported, never thrown.
/// <see cref="FailureKind"/> is a machine-readable failure class
/// (NoToken / TokenRejected / PasswordTooShort / PasswordMismatch /
/// RejectedPage / BadCredentials / HttpError / Transport) and
/// <see cref="HttpStatus"/> the response's status code — both are
/// enum/status facts only, safe for the music-auth.log diagnostic
/// line (never a token, password or cookie value).
/// </summary>
public sealed record MusicAuthResult(
    bool Succeeded, string? Error, int? HttpStatus = null, string? FailureKind = null);

/// <summary>
/// Terminal outcome of the one-click internal-admin auth flow
/// (<see cref="MusicOnlineService.EnsureAdminSessionAsync"/>, P3 补项一).
/// </summary>
public enum MusicAuthFlowOutcome
{
    /// <summary>Final success: the platform rows may be shown.</summary>
    LoggedIn,

    /// <summary>The companion could not be asked, or dropped mid-flow.</summary>
    FailedUnreachable,

    /// <summary>The internal credential could not be generated or sealed to disk (SetupAsync was NOT called).</summary>
    FailedCredentialStore,

    /// <summary>Even after a safe companion restart, no fresh setup token was captured (or no restarter was injected).</summary>
    FailedTokenUnavailable,

    /// <summary>The companion rejected the setup attempt.</summary>
    FailedSetupRejected,

    /// <summary>The companion rejected the login attempt (stored credential and account disagree).</summary>
    FailedLoginRejected,

    /// <summary>The companion is initialized but our credential file is absent: an externally-initialized unknown state.</summary>
    FailedExternalInitialized
}

/// <summary>
/// Result of the one-click auth flow. <see cref="Diagnostic"/> carries
/// state names and failure points ONLY — never a password, token or
/// cookie value — and is the only thing written to music-auth.log.
/// </summary>
public sealed record MusicAuthFlowResult(MusicAuthFlowOutcome Outcome, string? Diagnostic);

/// <summary>
/// One QR-login session as the companion returns it. <see cref="Key"/>
/// is an opaque credential string (a 36-char UUID for netease, an
/// ~820-char composite for qq) and must be handed back to polling
/// verbatim. Exactly one of <see cref="Url"/> (render a QR locally) /
/// <see cref="ImageUrl"/> (a data-URI PNG to display) is populated,
/// depending on the source. <see cref="ExpiresAtSeconds"/> is the
/// epoch-second deadline the companion set (netease 300 s, qq 120 s).
/// </summary>
public sealed record MusicQrSession(
    string Source,
    string Key,
    string Url,
    string ImageUrl,
    long ExpiresAtSeconds,
    string? ExtraJson);

/// <summary>
/// One QR-login poll answer. Only <see cref="Status"/> drives the UI:
/// waiting / scanned / success / expired (anything else = failed).
/// </summary>
public sealed record MusicQrPollResult(
    string Source,
    string Key,
    string Status,
    string Message,
    string? ExtraJson);

/// <summary>
/// A finished local download: the audio file on disk, its sidecar .lrc
/// when the companion had lyrics (null otherwise), and whether the call
/// was skipped because the song already existed in the target folder.
/// </summary>
public sealed record MusicDownloadResult(
    string AudioPath,
    string? LyricPath,
    bool SkippedExisting);

/// <summary>
/// 在线音乐客户端：一个通用 HTTP 客户端，调用本机回环地址上的 go-music-dl
/// 跟班服务（companion-music\music-dl.exe，由 <see cref="MusicCompanionHost"/>
/// 托管）。不含任何跟班内部实现，只是它的 HTTP 接口的普通调用方。
///
/// Search is progressive by construction: the companion's aggregate search
/// is one slow HTML response, so this service issues one single-source
/// search per enabled source in parallel and reports each source as it
/// lands. The merged list is grouped by the configured source order
/// (source-internal order preserved; a later batch from an
/// earlier-ordered source inserts ahead of the groups already shown),
/// and duplicates by (name, artist) keep the copy from the earliest
/// source in the order — a later high-priority copy replaces the one
/// already shown. See <see cref="MusicSearchResultMerger"/>.
/// All traffic goes direct to 127.0.0.1 with proxies disabled.
/// </summary>
public sealed class MusicOnlineService : IDisposable
{
    /// <summary>
    /// Per-source search budget. Measured on the real companion: every
    /// healthy source answers in under 2 s, while spotify took 42.5 s —
    /// past any sane budget. 25 s keeps one slow source from holding the
    /// whole aggregate search hostage (it is reported as failed instead)
    /// while staying comfortably below the HttpClient hard timeout
    /// below, so this budget — not the transport — decides.
    /// </summary>
    private static readonly TimeSpan SearchSourceTimeout = TimeSpan.FromSeconds(25);

    /// <summary>Budget for the companion's one-shot calls (inspect / switch / lyric).</summary>
    private static readonly TimeSpan CompanionRequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Budget for one whole-song download (loopback, but FLACs are big).</summary>
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    /// <summary>The companion's admin session cookie name (verified on the real binary).</summary>
    private const string SessionCookieName = "music_dl_session";

    /// <summary>DPAPI-encrypted session cookie file, inside the companion data directory.</summary>
    private const string SessionFileName = "session.bin";

    private readonly Func<MusicOnlineSettings> _settings;
    private readonly HttpClient _http;
    private readonly HttpClient _authHttp;
    private readonly Func<string?>? _setupTokenProvider;
    private readonly Action<bool>? _setupStateSink;
    private readonly Func<Task<bool>>? _companionRestarter;
    private readonly MusicAdminCredentialStore _credentialStore;
    private readonly string _dataDirectory;
    private readonly string _sessionFilePath;
    private readonly object _sessionGate = new();
    private string? _sessionCookie;
    private bool _disposed;

    public MusicOnlineService(Func<MusicOnlineSettings> settings)
        : this(settings, null, null, null, null)
    {
    }

    /// <param name="setupTokenProvider">
    /// Supplies the companion's one-time setup token (the host captures
    /// it from the companion's stdout; memory-only). Used by SetupAsync.
    /// </param>
    /// <param name="setupStateSink">
    /// Receives the setup-state verdict whenever a probe/auth call learns
    /// it (true = admin account not initialized yet), so the host can
    /// expose it and drop the token once it is spent.
    /// </param>
    /// <param name="dataDirectory">
    /// The companion's data directory (session.bin lives there, next to
    /// the companion's own data\settings.db). Defaults to the same
    /// %LocalAppData%\BingLanWidgets\music-dl-data the host uses.
    /// </param>
    /// <param name="companionRestarter">
    /// Safely restarts the companion and reports whether a fresh setup
    /// token was captured (the host's RestartCompanionAsync). Used only
    /// by the one-click auth flow's adopted-orphan branch; null means
    /// that branch fails as FailedTokenUnavailable.
    /// </param>
    public MusicOnlineService(
        Func<MusicOnlineSettings> settings,
        Func<string?>? setupTokenProvider,
        Action<bool>? setupStateSink,
        string? dataDirectory,
        Func<Task<bool>>? companionRestarter = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _http = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        // The auth/download client must NOT follow redirects: setup and
        // login answer 302 + Set-Cookie on success, and the cookie has
        // to be captured by hand. Its Timeout is infinite because every
        // call carries its own budget via MusicPerSourceRequest (a
        // whole-song download legitimately outlives the 30 s one-shot
        // budget of the search client above).
        _authHttp = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _setupTokenProvider = setupTokenProvider;
        _setupStateSink = setupStateSink;
        _companionRestarter = companionRestarter;
        var directory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BingLanWidgets",
            MusicCompanionHost.DataFolderName);
        _dataDirectory = directory;
        _sessionFilePath = Path.Combine(directory, SessionFileName);
        _credentialStore = new MusicAdminCredentialStore(directory);
        LoadSession();
    }

    /// <summary>
    /// True after an auth call met a 401 that was NOT the setupRequired
    /// shape: the stored session is gone (already cleared) and the user
    /// must log in again. Cleared by the next successful setup/login.
    /// </summary>
    public bool NeedsLogin { get; private set; }

    public MusicOnlineSettings Settings => _settings();

    public string BaseUrl => $"http://127.0.0.1:{_settings().Port}";

    /// <summary>
    /// Searches every enabled source in parallel. <paramref name="onSourceResults"/>
    /// fires once per source as its page lands, carrying the merge delta
    /// for that batch (insertions at their source-group positions, plus
    /// any lower-priority duplicates the batch displaced); it is invoked
    /// on thread-pool threads (UI callers must dispatch). A failing source
    /// is reported through <paramref name="onSourceFailed"/> and never
    /// fails the whole search. Returns the aggregated, de-duplicated list
    /// grouped by the configured source order.
    /// </summary>
    public async Task<IReadOnlyList<MusicOnlineTrack>> SearchAsync(
        string query,
        Action<string, MusicSearchMergeDelta>? onSourceResults = null,
        Action<string, Exception>? onSourceFailed = null,
        CancellationToken cancellationToken = default)
    {
        var settings = _settings();
        var sources = MusicOnlineRules.EnabledSources(settings);
        if (string.IsNullOrWhiteSpace(query) || sources.Count == 0)
        {
            return [];
        }

        var merger = new MusicSearchResultMerger(settings.SourceOrder);
        var gate = new object();
        var tasks = sources.Select(async source =>
        {
            IReadOnlyList<MusicOnlineTrack> tracks;
            try
            {
                tracks = await SearchSourceAsync(query, source, cancellationToken);
            }
            // A source fails the search only for itself: SearchSourceAsync
            // already converts internal timeouts to TimeoutException, so
            // anything reaching this catch that is not the caller's own
            // cancellation is reported through onSourceFailed and the
            // aggregate search still finishes. Only a cancellation the
            // caller actually requested stays silent.
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                onSourceFailed?.Invoke(source, ex);
                return;
            }
            lock (gate)
            {
                var delta = merger.MergeBatch(tracks);
                // The delta callback must fire INSIDE the gate (Codex
                // review on this PR): invoked outside, parallel sources
                // delivered deltas in arrival order rather than merge
                // order, and the UI applying them in callback order
                // could misplace rows or duplicate them. Merge logic
                // itself is unchanged — only the delivery is serialized
                // with the merge it belongs to.
                if (!delta.IsEmpty)
                {
                    onSourceResults?.Invoke(source, delta);
                }
            }
        });
        await Task.WhenAll(tasks);
        return [.. merger.Results];
    }

    /// <summary>One single-source search; returns the page's cards in page order.</summary>
    public async Task<IReadOnlyList<MusicOnlineTrack>> SearchSourceAsync(
        string query,
        string source,
        CancellationToken cancellationToken = default)
    {
        var url = $"{BaseUrl}/music/search?q={Escape(query)}&type=song&sources={Escape(source)}";
        var html = await GetCompanionStringAsync(url, SearchSourceTimeout, cancellationToken);
        return MusicSearchPageParser.ParseSongCards(html);
    }

    // ------------------------------------------------------------------
    // Discovery (P2): chart / recommended-playlist containers and the
    // songs inside them. Thin wrappers only — page shapes live in
    // MusicContainerPageUrls, card parsing in MusicContainerPageParser,
    // and the song cards on container pages reuse the search parser
    // unchanged (verified identical markup, invest-p2 §3.1). A failed
    // fetch comes back as an empty list, never an exception.
    // ------------------------------------------------------------------

    /// <summary>The chart containers of the enabled sources, in page order.</summary>
    public async Task<IReadOnlyList<MusicToplistCard>> FetchToplistsAsync(
        CancellationToken cancellationToken = default)
    {
        var sources = MusicOnlineRules.EnabledSources(_settings());
        if (sources.Count == 0)
        {
            return [];
        }
        try
        {
            var html = await GetCompanionStringAsync(
                BaseUrl + MusicContainerPageUrls.ToplistsPage(sources),
                CompanionRequestTimeout,
                cancellationToken);
            return MusicContainerPageParser.ParseToplistCards(html);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return [];
        }
    }

    /// <summary>The recommended-playlist containers of the enabled sources, in page order.</summary>
    public async Task<IReadOnlyList<MusicPlaylistCard>> FetchPlaylistsAsync(
        CancellationToken cancellationToken = default)
    {
        var sources = MusicOnlineRules.EnabledSources(_settings());
        if (sources.Count == 0)
        {
            return [];
        }
        try
        {
            var html = await GetCompanionStringAsync(
                BaseUrl + MusicContainerPageUrls.RecommendPage(sources),
                CompanionRequestTimeout,
                cancellationToken);
            return MusicContainerPageParser.ParsePlaylistCards(html);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return [];
        }
    }

    /// <summary>
    /// The logged-in account's own playlists on ONE source
    /// (/music/user_playlists, fetched per source — see
    /// <see cref="MusicContainerPageUrls.UserPlaylistsPage"/> for why
    /// it is never comma-joined). Cards parse with the same parser as
    /// the recommended playlists and open through the same
    /// FetchContainerSongsAsync(Playlist) chain. An unsupported
    /// source, a logged-out account and a failed fetch all come back
    /// as an empty list, never an exception (the unlogged page simply
    /// contains no cards).
    /// </summary>
    public async Task<IReadOnlyList<MusicPlaylistCard>> FetchUserPlaylistsAsync(
        string source,
        CancellationToken cancellationToken = default)
    {
        if (!MusicContainerPageUrls.SupportsUserPlaylists(source))
        {
            return [];
        }
        try
        {
            var html = await GetCompanionStringAsync(
                BaseUrl + MusicContainerPageUrls.UserPlaylistsPage(source),
                CompanionRequestTimeout,
                cancellationToken);
            return MusicContainerPageParser.ParsePlaylistCards(html);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return [];
        }
    }

    /// <summary>The songs inside one chart container (first page, companion order).</summary>
    public async Task<IReadOnlyList<MusicOnlineTrack>> FetchContainerSongsAsync(
        MusicToplistCard card,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var html = await GetCompanionStringAsync(
                BaseUrl + MusicContainerPageUrls.ToplistSongsPage(card),
                CompanionRequestTimeout,
                cancellationToken);
            return MusicSearchPageParser.ParseSongCards(html);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return [];
        }
    }

    /// <summary>The songs inside one recommended-playlist container (first page, companion order).</summary>
    public async Task<IReadOnlyList<MusicOnlineTrack>> FetchContainerSongsAsync(
        MusicPlaylistCard card,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var html = await GetCompanionStringAsync(
                BaseUrl + MusicContainerPageUrls.PlaylistSongsPage(card),
                CompanionRequestTimeout,
                cancellationToken);
            return MusicSearchPageParser.ParseSongCards(html);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return [];
        }
    }

    /// <summary>
    /// Checks whether a track can actually play. Null when the companion
    /// could not be asked at all (unreachable / bad answer); otherwise the
    /// companion's verdict, including preview_only and the real bitrate and
    /// size it reports — the UI must show those as-is, never invent quality.
    /// </summary>
    // Inspect cache (起播慢修复): a companion inspect is NOT a cheap
    // metadata read — measured on the host (2026-12-02), a soda inspect
    // costs 0.5–3.5 s because the companion re-resolves the track
    // upstream. The card already inspects every visible row once for
    // its quality badge, and the click chain then inspected the SAME
    // track again serially before opening the player. Valid verdicts
    // are therefore cached for a short TTL keyed by (source, id):
    // badge fills the cache, the click consumes it, repeat plays too.
    // Only Valid results are cached — an invalid verdict may be a
    // transient upstream failure and must stay re-askable.
    private static readonly TimeSpan InspectCacheTtl = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, (MusicInspectResult Result, DateTime AtUtc)> _inspectCache = [];
    private readonly object _inspectCacheGate = new();

    private static string InspectCacheKey(MusicOnlineTrack track) =>
        $"{track.Source.Trim().ToLowerInvariant()}\u001f{track.Id}";

    public async Task<MusicInspectResult?> InspectAsync(
        MusicOnlineTrack track,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = InspectCacheKey(track);
        lock (_inspectCacheGate)
        {
            if (_inspectCache.TryGetValue(cacheKey, out var cached)
                && DateTime.UtcNow - cached.AtUtc < InspectCacheTtl)
            {
                MusicPlayLog.Write("inspect.cachehit",
                    MusicPlayLog.Describe(track.Source, track.Id, track.Name));
                return cached.Result;
            }
        }
        var url = $"{BaseUrl}/music/inspect?id={Escape(track.Id)}&source={Escape(track.Source)}"
            + $"&duration={track.DurationSeconds}&extra={Escape(track.Extra)}";
        try
        {
            var json = await GetCompanionStringAsync(url, CompanionRequestTimeout, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var result = new MusicInspectResult(
                GetBool(root, "valid"),
                GetBool(root, "preview_only"),
                GetString(root, "url"),
                GetString(root, "bitrate"),
                GetString(root, "size"),
                GetString(root, "status"));
            if (result.Valid)
            {
                lock (_inspectCacheGate)
                {
                    _inspectCache[cacheKey] = (result, DateTime.UtcNow);
                }
            }
            return result;
        }
        // TimeoutException: an internal timeout used to escape as a bare
        // TaskCanceledException and abort the caller's whole badge loop;
        // "could not be asked" (null) is the honest per-track answer.
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Asks the companion to find the same song on another source (its own
    /// scoring picks the best match). Null when nothing usable came back.
    /// </summary>
    public async Task<MusicOnlineTrack?> SwitchSourceAsync(
        MusicOnlineTrack track,
        CancellationToken cancellationToken = default)
    {
        var url = $"{BaseUrl}/music/switch_source?name={Escape(track.Name)}&artist={Escape(track.Artist)}"
            + $"&duration={track.DurationSeconds}&source={Escape(track.Source)}";
        try
        {
            var json = await GetCompanionStringAsync(url, CompanionRequestTimeout, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var id = GetString(root, "id");
            var source = GetString(root, "source");
            var name = GetString(root, "name");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(source) || string.IsNullOrEmpty(name))
            {
                return null;
            }
            var extra = root.TryGetProperty("extra", out var extraElement)
                ? extraElement.ValueKind == JsonValueKind.String
                    ? extraElement.GetString() ?? string.Empty
                    : extraElement.GetRawText()
                : string.Empty;
            var duration = root.TryGetProperty("duration", out var durationElement)
                && durationElement.ValueKind == JsonValueKind.Number
                && durationElement.TryGetInt32(out var seconds)
                ? seconds
                : 0;
            return new MusicOnlineTrack(
                id,
                source,
                name,
                GetString(root, "artist") ?? string.Empty,
                GetString(root, "album") ?? string.Empty,
                GetString(root, "album_id") ?? string.Empty,
                GetString(root, "cover") ?? string.Empty,
                Math.Max(0, duration),
                extra);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fetches the track's lyrics as raw LRC text (feed it to
    /// BingLan.Core.Services.LrcParser). Null when the companion has none
    /// or cannot be reached — missing lyrics are not an error.
    /// </summary>
    public async Task<string?> GetLyricAsync(
        MusicOnlineTrack track,
        CancellationToken cancellationToken = default)
    {
        var url = $"{BaseUrl}/music/lyric?id={Escape(track.Id)}&source={Escape(track.Source)}"
            + $"&name={Escape(track.Name)}&artist={Escape(track.Artist)}&extra={Escape(track.Extra)}&format=lrc";
        try
        {
            var text = await GetCompanionStringAsync(url, CompanionRequestTimeout, cancellationToken);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// The streaming URL for a track: hand this to the existing playback
    /// engine (MediaPlayer.Open) — never play around it, or the dynamic
    /// island / GSMTC chain sees nothing.
    /// </summary>
    public string BuildStreamUrl(MusicOnlineTrack track) =>
        $"{BaseUrl}/music/download?id={Escape(track.Id)}&source={Escape(track.Source)}"
        + $"&name={Escape(track.Name)}&artist={Escape(track.Artist)}&extra={Escape(track.Extra)}&stream=1";

    /// <summary>
    /// Warms the companion's stream path for one track WITHOUT playing
    /// it: a background GET of the stream URL, drained and discarded.
    /// Why: measured on the host (2026-12-02), the companion's soda
    /// download spends ~5 s (cold: far longer) BEFORE the first byte —
    /// it resolves/signs upstream first, then serves — and WPF
    /// MediaPlayer cannot open until bytes arrive, so that resolve
    /// time lands entirely inside the click→sound gap. Warming the
    /// NEXT track while the current one plays moves the resolve off
    /// the advance path (the companion keeps its resolved/cached
    /// result for the player's own GET moments later). The audio is
    /// never handed to any player — no pre-play, no bleed into the
    /// current track. Best-effort: every failure is swallowed and
    /// logged with its elapsed time only.
    /// </summary>
    public async Task WarmStreamAsync(
        MusicOnlineTrack track,
        CancellationToken cancellationToken = default)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var response = await MusicPerSourceRequest.RunAsync(
                token => _authHttp.GetAsync(
                    BuildStreamUrl(track), HttpCompletionOption.ResponseHeadersRead, token),
                TimeSpan.FromMinutes(3),
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                MusicPlayLog.Write("warmstream.fail",
                    $"http={(int)response.StatusCode} elapsedMs={(int)started.ElapsedMilliseconds} "
                    + MusicPlayLog.Describe(track.Source, track.Id, track.Name));
                return;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await stream.CopyToAsync(Stream.Null, cancellationToken);
            MusicPlayLog.Write("warmstream.done",
                $"elapsedMs={(int)started.ElapsedMilliseconds} "
                + MusicPlayLog.Describe(track.Source, track.Id, track.Name));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
            or TimeoutException or OperationCanceledException or IOException)
        {
            MusicPlayLog.Write("warmstream.fail",
                $"ex={ex.GetType().Name} elapsedMs={(int)started.ElapsedMilliseconds} "
                + MusicPlayLog.Describe(track.Source, track.Id, track.Name));
        }
    }

    /// <summary>Cover art through the companion's proxy (avoids hotlink blocks).</summary>
    public string BuildCoverProxyUrl(string coverUrl, string source) =>
        $"{BaseUrl}/music/cover_proxy?url={Escape(coverUrl)}&source={Escape(source)}";

    // ------------------------------------------------------------------
    // Admin auth group (P2): the companion's config routes (cookies /
    // qr_login) sit behind a local admin account. The password only ever
    // passes through these two form posts; what persists is the session
    // cookie value, DPAPI-encrypted (see the session store below).
    // ------------------------------------------------------------------

    /// <summary>
    /// Probes the admin session state with GET /music/cookies:
    /// 200 = logged in; 401 whose body carries setupRequired = the
    /// admin account does not exist yet; any other 401 = logged out
    /// (the stored session is dropped and <see cref="NeedsLogin"/> set).
    /// The verdict is also reported to the setup-state sink.
    /// </summary>
    public async Task<MusicSetupState> ProbeSetupStateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = NewAuthRequest(HttpMethod.Get, "/music/cookies");
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            bool? setupRequired = null;
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                var body = await ReadBodyAsync(response, cancellationToken);
                setupRequired = HandleUnauthorized(body);
            }
            // P2-D1 belt-and-braces: a redirect to /music/setup (the
            // browser-form answer) also means SetupRequired — see
            // MusicSetupProbeRules for the full classification.
            var verdict = MusicSetupProbeRules.Classify(
                (int)response.StatusCode,
                response.Headers.Location?.ToString(),
                setupRequired);
            switch (verdict)
            {
                case MusicSetupProbeVerdict.LoggedIn:
                    NeedsLogin = false;
                    _setupStateSink?.Invoke(false);
                    return MusicSetupState.LoggedIn;
                case MusicSetupProbeVerdict.SetupRequired:
                    if (setupRequired is null)
                    {
                        // Redirect path: HandleUnauthorized never ran,
                        // so report the setup state to the sink here.
                        _setupStateSink?.Invoke(true);
                    }
                    return MusicSetupState.SetupRequired;
                case MusicSetupProbeVerdict.NotLoggedIn:
                    return MusicSetupState.NotLoggedIn;
                default:
                    return MusicSetupState.Unreachable;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return MusicSetupState.Unreachable;
        }
    }

    /// <summary>
    /// One-time admin account creation: POST /music/setup with the
    /// host-captured setup token (form-urlencoded). Success is a 302
    /// whose Set-Cookie carries the session — setup logs in at once,
    /// no separate login step. The token is single-use; the sink is
    /// told "not required" on success so the host drops its copy.
    /// </summary>
    public async Task<MusicAuthResult> SetupAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        // Request shape verified field-by-field against the companion's
        // own contract (invest-p2-auth.md §2, API-level proof on a
        // throwaway instance, and the upstream handler —
        // guohuiyuan/go-music-dl internal/web/auth.go, POST /setup):
        //   route        POST /music/setup
        //   content type application/x-www-form-urlencoded (c.PostForm)
        //   fields       setup_token / username / password /
        //                password_confirm / next — no JSON, no header
        //                token, the token travels as a form field
        //   success      302 + Set-Cookie (handler unconditionally
        //                redirects after setAuthCookie)
        //   failure      HTTP 200 with the setup page re-rendered and
        //                the reason in the page's error element
        //                (renderAuthPage) — NOT a 401 and NOT JSON.
        // The 2026-12-02 supp failure was therefore not a request-shape
        // mismatch: the form above is byte-identical to the proven one.
        // What the companion rejected was the token VALUE's provenance
        // — a stale token captured from a previous, dead instance (the
        // host now binds tokens to their launch generation; see
        // MusicCompanionHost). The classification below exists so the
        // next rejection says WHICH reason the page carried.
        var token = _setupTokenProvider?.Invoke();
        if (string.IsNullOrEmpty(token))
        {
            return new MusicAuthResult(false,
                "未捕获到初始化令牌：跟班不是由冰蓝拉起，或初始化已经完成。",
                null, "NoToken");
        }
        try
        {
            using var request = NewAuthRequest(HttpMethod.Post, "/music/setup");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["setup_token"] = token,
                ["username"] = username,
                ["password"] = password,
                ["password_confirm"] = password,
                ["next"] = "/music"
            });
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            if (IsRedirect(response.StatusCode) && TryCaptureSession(response))
            {
                NeedsLogin = false;
                _setupStateSink?.Invoke(false);
                return new MusicAuthResult(true, null, (int)response.StatusCode);
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                var body = await ReadBodyAsync(response, cancellationToken);
                if (HandleUnauthorized(body))
                {
                    return new MusicAuthResult(false, "跟班仍在等待初始化，但令牌未被接受。",
                        (int)response.StatusCode, "TokenRejected");
                }
            }
            if (response.StatusCode == HttpStatusCode.OK)
            {
                // The failure page: classify by the reason the handler
                // rendered into it (fixed upstream strings; matching
                // them leaks nothing — they are error classes, not
                // values).
                var page = await ReadBodyAsync(response, cancellationToken);
                var kind =
                    page.Contains("初始化令牌不正确", StringComparison.Ordinal) ? "TokenRejected"
                    : page.Contains("密码至少", StringComparison.Ordinal) ? "PasswordTooShort"
                    : page.Contains("两次输入的密码不一致", StringComparison.Ordinal) ? "PasswordMismatch"
                    : page.Contains("请输入用户名", StringComparison.Ordinal) ? "UsernameMissing"
                    : "RejectedPage";
                return new MusicAuthResult(false,
                    "初始化被跟班拒绝（原因见 music-auth.log 的失败分类）。",
                    (int)response.StatusCode, kind);
            }
            return new MusicAuthResult(false,
                $"初始化未成功（HTTP {(int)response.StatusCode}），请确认令牌仍有效、密码至少 6 位。",
                (int)response.StatusCode, "HttpError");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return new MusicAuthResult(false, "无法连接跟班：" + ex.Message, null, "Transport");
        }
    }

    /// <summary>
    /// Admin login: POST /music/login (form-urlencoded). Success is a
    /// 302 + Set-Cookie. A wrong password comes back as 200 with no
    /// cookie — reported as a plain failure (never thrown) so the
    /// caller can back off; the companion throttles rapid retries.
    /// </summary>
    public async Task<MusicAuthResult> LoginAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = NewAuthRequest(HttpMethod.Post, "/music/login");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = username,
                ["password"] = password,
                ["next"] = "/music"
            });
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            if (IsRedirect(response.StatusCode) && TryCaptureSession(response))
            {
                NeedsLogin = false;
                _setupStateSink?.Invoke(false);
                return new MusicAuthResult(true, null, (int)response.StatusCode);
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                var body = await ReadBodyAsync(response, cancellationToken);
                if (HandleUnauthorized(body))
                {
                    return new MusicAuthResult(false, "跟班尚未初始化管理员账号。",
                        (int)response.StatusCode, "SetupStillRequired");
                }
                return new MusicAuthResult(false, "会话已失效，请重新登录。",
                    (int)response.StatusCode, "SessionRejected");
            }
            // A wrong password is HTTP 200 with the login page
            // re-rendered and no cookie (upstream auth.go POST /login,
            // invest-p2-auth.md §3.1) — same failure-page shape as setup.
            return new MusicAuthResult(false, "用户名或密码不正确。",
                (int)response.StatusCode,
                response.StatusCode == HttpStatusCode.OK ? "BadCredentials" : "HttpError");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return new MusicAuthResult(false, "无法连接跟班：" + ex.Message, null, "Transport");
        }
    }

    // ------------------------------------------------------------------
    // One-click internal-admin auth (P3 补项一): the ONLY entry point
    // is the settings page's「打开账号登录」button click — opening the
    // page never runs this chain, because setup is an irreversible
    // account creation and the orphan branch even restarts the
    // companion; both need one explicit user click. The flow is
    // bounded: one restart, one setup, one login per call (the
    // companion throttles rapid auth retries); a FAILED restart adds
    // one bounded recovery window of read-only probes while the host
    // watchdog's relaunch lands — still the same single click. The
    // decision table itself is Core's MusicAuthFlowRules; this method
    // only executes it. Credentials come from the DPAPI-sealed store
    // and pass through the existing SetupAsync/LoginAsync form posts —
    // they never touch the UI, logs or AppState; the diagnostic line
    // appended to music-auth.log carries state names only.
    // ------------------------------------------------------------------

    /// <summary>
    /// Drives the admin session to logged-in using the internal
    /// credential, creating the account first when the companion is
    /// uninitialized. Session expiry (7 days server-side) lands here
    /// too: the probe then reads NotLoggedIn and the stored credential
    /// logs back in — the same road as a manual re-login.
    /// </summary>
    public async Task<MusicAuthFlowResult> EnsureAdminSessionAsync(CancellationToken cancellationToken = default)
    {
        var trace = new List<string>();
        MusicAuthFlowResult Finish(MusicAuthFlowOutcome outcome)
        {
            var result = new MusicAuthFlowResult(
                outcome, trace.Count == 0 ? outcome.ToString() : string.Join("->", trace));
            AppendAuthDiagnostic(result.Diagnostic!);
            return result;
        }

        try
        {
            var state = await ProbeSetupStateAsync(cancellationToken);
            trace.Add(state.ToString());
            var action = MusicAuthFlowRules.Decide(
                ToVerdict(state),
                _credentialStore.Exists,
                !string.IsNullOrEmpty(_setupTokenProvider?.Invoke()));
            switch (action)
            {
                case MusicAuthFlowAction.ShowSources:
                    return Finish(MusicAuthFlowOutcome.LoggedIn);
                case MusicAuthFlowAction.FailUnreachable:
                    return Finish(MusicAuthFlowOutcome.FailedUnreachable);
                case MusicAuthFlowAction.FailExternalInitialized:
                    // The companion HAS an account but our key file is
                    // gone (externally initialized / file cleared). Red
                    // line: never wipe the companion's data, never
                    // throw a freshly generated credential at login.
                    return Finish(MusicAuthFlowOutcome.FailedExternalInitialized);
                case MusicAuthFlowAction.RestartCompanionThenSetup:
                    trace.Add("Restart");
                    if (_companionRestarter is null)
                    {
                        trace.Add("no restarter");
                        return Finish(MusicAuthFlowOutcome.FailedTokenUnavailable);
                    }
                    bool restarted;
                    try
                    {
                        restarted = await _companionRestarter();
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or OperationCanceledException)
                    {
                        trace.Add("restart threw");
                        return Finish(MusicAuthFlowOutcome.FailedTokenUnavailable);
                    }
                    if (!restarted)
                    {
                        // The host's LastError (companion settings
                        // info) carries which restart step failed:
                        // kill not confirmed / launch produced no
                        // process / new instance exited before printing
                        // / token timeout while alive. The trace keeps
                        // the cases apart, then the SAME click keeps
                        // working: supp2 showed the watchdog's relaunch
                        // landing ~45 s after a failed restart, with
                        // the second click going straight to Setup —
                        // the recovery below waits for exactly that
                        // relaunch inside this chain instead of making
                        // the user click again.
                        trace.Add("restart failed");
                        var recovered = await RecoverAfterFailedRestartAsync(trace, Finish, cancellationToken);
                        return recovered ?? Finish(MusicAuthFlowOutcome.FailedTokenUnavailable);
                    }
                    if (string.IsNullOrEmpty(_setupTokenProvider?.Invoke()))
                    {
                        trace.Add("token timeout");
                        var recovered = await RecoverAfterFailedRestartAsync(trace, Finish, cancellationToken);
                        return recovered ?? Finish(MusicAuthFlowOutcome.FailedTokenUnavailable);
                    }
                    trace.Add("token captured");
                    return await SetupWithInternalCredentialAsync(trace, Finish, cancellationToken);
                case MusicAuthFlowAction.Setup:
                    return await SetupWithInternalCredentialAsync(trace, Finish, cancellationToken);
                case MusicAuthFlowAction.Login:
                    return await LoginWithInternalCredentialAsync(trace, Finish, cancellationToken);
                default:
                    return Finish(MusicAuthFlowOutcome.FailedUnreachable);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            trace.Add("exception");
            return Finish(MusicAuthFlowOutcome.FailedUnreachable);
        }
    }

    /// <summary>
    /// In-chain recovery after a failed companion restart (supp2
    /// residual one): the restart killed the adopted orphan but its
    /// own relaunch did not produce a usable token, while the host
    /// watchdog — armed by the failed restart — relaunches the
    /// companion on its next tick, and every host launch captures its
    /// instance's setup token through the stdout pump. So instead of
    /// failing the click, poll the probe + token for a bounded window
    /// (45 s covers the watchdog's 30 s tick, the launch and the
    /// token's first stdout line with room to spare) and continue
    /// with whichever leg the recovered state calls for: Setup when a
    /// token is in hand, Login when the account exists but the
    /// session is out, done when already logged in. Returns null when
    /// the window closes with nothing usable — the caller then fails
    /// exactly as before. Still at most one setup and one login per
    /// click: the recovery only WAITS, then reuses the same legs.
    /// </summary>
    private async Task<MusicAuthFlowResult?> RecoverAfterFailedRestartAsync(
        List<string> trace,
        Func<MusicAuthFlowOutcome, MusicAuthFlowResult> finish,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            MusicSetupState state;
            try
            {
                state = await ProbeSetupStateAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
            {
                // Mid-relaunch the probe itself can throw instead of
                // answering Unreachable; that is still just "not yet".
                continue;
            }
            switch (state)
            {
                case MusicSetupState.LoggedIn:
                    trace.Add("recover:LoggedIn");
                    return finish(MusicAuthFlowOutcome.LoggedIn);
                case MusicSetupState.SetupRequired
                    when !string.IsNullOrEmpty(_setupTokenProvider?.Invoke()):
                    trace.Add("recover:token captured");
                    return await SetupWithInternalCredentialAsync(trace, finish, cancellationToken);
                case MusicSetupState.NotLoggedIn:
                    if (!_credentialStore.Exists)
                    {
                        return finish(MusicAuthFlowOutcome.FailedExternalInitialized);
                    }
                    trace.Add("recover:Login");
                    return await LoginWithInternalCredentialAsync(trace, finish, cancellationToken);
                default:
                    // SetupRequired without a token yet (the relaunched
                    // instance's pump has not delivered its first line)
                    // or Unreachable (companion still down): keep
                    // waiting inside the bounded window.
                    break;
            }
        }
        trace.Add("recover:timeout");
        return null;
    }

    /// <summary>
    /// The setup leg: the credential is generated and sealed to disk
    /// (with read-back verification) BEFORE SetupAsync is called — an
    /// account created without its key on disk would be stranded.
    /// </summary>
    private async Task<MusicAuthFlowResult> SetupWithInternalCredentialAsync(
        List<string> trace,
        Func<MusicAuthFlowOutcome, MusicAuthFlowResult> finish,
        CancellationToken cancellationToken)
    {
        var credential = _credentialStore.LoadOrCreate();
        if (credential is null)
        {
            trace.Add("credential store failed");
            return finish(MusicAuthFlowOutcome.FailedCredentialStore);
        }
        trace.Add("Setup");
        var setup = await SetupAsync(credential.Username, credential.Password, cancellationToken);
        if (!setup.Succeeded)
        {
            // Failure class + HTTP status only (never values): this is
            // what tells a dead-instance token (TokenRejected) apart
            // from a transport drop or a non-2xx surprise next time.
            trace.Add($"SetupFailed:{setup.FailureKind ?? "Unknown"}:http{setup.HttpStatus?.ToString() ?? "-"}");
            // SetupAsync folds transport failures into its result; a
            // re-probe tells a mid-flow disconnect (Unreachable) from
            // a genuine rejection.
            var probe = await ProbeSetupStateAsync(cancellationToken);
            trace.Add(probe.ToString());
            return finish(probe == MusicSetupState.Unreachable
                ? MusicAuthFlowOutcome.FailedUnreachable
                : MusicAuthFlowOutcome.FailedSetupRejected);
        }
        var after = await ProbeSetupStateAsync(cancellationToken);
        trace.Add(after.ToString());
        if (after == MusicSetupState.LoggedIn)
        {
            return finish(MusicAuthFlowOutcome.LoggedIn);
        }
        if (after == MusicSetupState.NotLoggedIn)
        {
            // Setup landed but no session stuck: exactly one login
            // attempt with the same credential, then stop.
            return await LoginWithInternalCredentialAsync(trace, finish, cancellationToken);
        }
        return finish(MusicAuthFlowOutcome.FailedSetupRejected);
    }

    /// <summary>
    /// The login leg: exactly one LoginAsync with the stored
    /// credential. A file that exists but cannot be read is a store
    /// failure — it is never deleted or regenerated here, because the
    /// companion account may be keyed to precisely that credential.
    /// </summary>
    private async Task<MusicAuthFlowResult> LoginWithInternalCredentialAsync(
        List<string> trace,
        Func<MusicAuthFlowOutcome, MusicAuthFlowResult> finish,
        CancellationToken cancellationToken)
    {
        if (!_credentialStore.TryLoad(out var credential))
        {
            trace.Add("credential unreadable");
            return finish(MusicAuthFlowOutcome.FailedCredentialStore);
        }
        trace.Add("Login");
        var login = await LoginAsync(credential.Username, credential.Password, cancellationToken);
        if (!login.Succeeded)
        {
            trace.Add($"LoginFailed:{login.FailureKind ?? "Unknown"}:http{login.HttpStatus?.ToString() ?? "-"}");
            var probe = await ProbeSetupStateAsync(cancellationToken);
            trace.Add(probe.ToString());
            return finish(probe == MusicSetupState.Unreachable
                ? MusicAuthFlowOutcome.FailedUnreachable
                : MusicAuthFlowOutcome.FailedLoginRejected);
        }
        var after = await ProbeSetupStateAsync(cancellationToken);
        trace.Add(after.ToString());
        return finish(after == MusicSetupState.LoggedIn
            ? MusicAuthFlowOutcome.LoggedIn
            : MusicAuthFlowOutcome.FailedLoginRejected);
    }

    /// <summary>The App-side probe state and the Core verdict are the same four values.</summary>
    private static MusicSetupProbeVerdict ToVerdict(MusicSetupState state) => state switch
    {
        MusicSetupState.LoggedIn => MusicSetupProbeVerdict.LoggedIn,
        MusicSetupState.NotLoggedIn => MusicSetupProbeVerdict.NotLoggedIn,
        MusicSetupState.SetupRequired => MusicSetupProbeVerdict.SetupRequired,
        _ => MusicSetupProbeVerdict.Unreachable
    };

    /// <summary>
    /// Appends one timestamped diagnostic line to music-auth.log in
    /// the companion data directory. The line carries outcome/state
    /// names only — never credential material. Best-effort like the
    /// host's stdout log: a failed write never affects the flow.
    /// </summary>
    private void AppendAuthDiagnostic(string diagnostic)
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            File.AppendAllText(
                Path.Combine(_dataDirectory, "music-auth.log"),
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {diagnostic}{Environment.NewLine}",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Diagnostics must never break the auth flow itself.
        }
    }

    /// <summary>
    /// Starts a QR login for one source (netease/qq/kugou/bilibili).
    /// Null when the companion refused or could not be reached; check
    /// <see cref="NeedsLogin"/> / a fresh probe to tell why.
    /// </summary>
    public async Task<MusicQrSession?> QrCreateAsync(
        string source,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = NewAuthRequest(HttpMethod.Post, $"/music/qr_login/{Escape(source)}");
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                HandleUnauthorized(await ReadBodyAsync(response, cancellationToken));
                return null;
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }
            var json = await ReadBodyAsync(response, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var key = GetString(root, "key");
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }
            var expiresAt = root.TryGetProperty("expires_at", out var expiresElement)
                && expiresElement.ValueKind == JsonValueKind.Number
                && expiresElement.TryGetInt64(out var seconds)
                ? seconds
                : 0;
            return new MusicQrSession(
                GetString(root, "source") ?? source,
                key,
                GetString(root, "url") ?? string.Empty,
                GetString(root, "image_url") ?? string.Empty,
                expiresAt,
                GetRawJson(root, "extra"));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Polls one QR login. <paramref name="key"/> is passed through
    /// verbatim (qq's key is an ~820-char composite, not a UUID).
    /// Null when the companion could not be asked.
    /// </summary>
    public async Task<MusicQrPollResult?> QrPollAsync(
        string source,
        string key,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = NewAuthRequest(
                HttpMethod.Get, $"/music/qr_login/{Escape(source)}?key={Escape(key)}");
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                HandleUnauthorized(await ReadBodyAsync(response, cancellationToken));
                return null;
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }
            var json = await ReadBodyAsync(response, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return new MusicQrPollResult(
                GetString(root, "source") ?? source,
                GetString(root, "key") ?? key,
                GetString(root, "status") ?? string.Empty,
                GetString(root, "message") ?? string.Empty,
                GetRawJson(root, "extra"));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// The platform sources with a stored cookie, read live from
    /// GET /music/cookies (a source counts as logged in exactly when
    /// its key exists with a non-empty value — the companion's own UI
    /// uses the same rule; there is no dedicated status endpoint).
    /// Empty when logged out, uninitialized or unreachable.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetLoggedSourcesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = NewAuthRequest(HttpMethod.Get, "/music/cookies");
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                HandleUnauthorized(await ReadBodyAsync(response, cancellationToken));
                return [];
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return [];
            }
            var json = await ReadBodyAsync(response, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var sources = new List<string>();
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrEmpty(property.Value.GetString()))
                    {
                        sources.Add(property.Name);
                    }
                }
            }
            return sources;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException)
        {
            return [];
        }
    }

    /// <summary>
    /// The full stored-cookie map (GET /music/cookies), values
    /// included. The values are credentials: they live only in the
    /// caller's hands for the duration of a save operation and must
    /// never be logged, displayed or persisted on this side. Null
    /// when the companion refused (401 handled by the shared rules)
    /// or could not be reached.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>?> GetCookiesAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = NewAuthRequest(HttpMethod.Get, "/music/cookies");
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                HandleUnauthorized(await ReadBodyAsync(response, cancellationToken));
                return null;
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }
            var json = await ReadBodyAsync(response, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var cookies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        cookies[property.Name] = property.Value.GetString() ?? string.Empty;
                    }
                }
            }
            return cookies;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves (or, with an empty value, clears) ONE source's cookie
    /// through the companion's own save channel — app.js
    /// `saveCookies` (live app.js read 2026-12-02): it collects every
    /// `cookie-&lt;source&gt;` form field into one object and POSTs it
    /// as JSON to /music/cookies, so the write is a FULL form, never
    /// a single-source patch; this method therefore reads the live
    /// map first and merges via
    /// <see cref="MusicQrLoginRules.BuildCookiePayload"/>. app.js
    /// has no dedicated clear endpoint or function — emptying the
    /// field and saving the full form IS the clear, which is what an
    /// empty <paramref name="value"/> does here. (saveCookies' extra
    /// GET/POST /music/settings round is its audio-quality-defaults
    /// linkage, unrelated to cookie storage, and is not replicated.)
    /// The cookie value is never logged. False when the save did not
    /// land (unreachable / refused / 401).
    /// </summary>
    public async Task<bool> SaveCookieAsync(
        string source, string? value, CancellationToken cancellationToken = default)
    {
        var current = await GetCookiesAsync(cancellationToken);
        if (current is null)
        {
            return false;
        }
        var payload = MusicQrLoginRules.BuildCookiePayload(current, source, value);
        try
        {
            using var request = NewAuthRequest(HttpMethod.Post, "/music/cookies");
            request.Content = new StringContent(
                JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var response = await SendAuthAsync(request, CompanionRequestTimeout, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                HandleUnauthorized(await ReadBodyAsync(response, cancellationToken));
                return false;
            }
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Fetches raw bytes from a remote http(s) URL — qq_wx's QR image
    /// lives on open.weixin.qq.com, not in the create response. Null
    /// on any failure; the caller shows an explicit error, never a
    /// locally re-rendered substitute (the qrconnect URL's scannability
    /// as a re-encoded QR is unverified, invest-soda-qr.md §5).
    /// </summary>
    public async Task<byte[]?> DownloadImageBytesAsync(
        string url, CancellationToken cancellationToken = default)
    {
        if (!MusicQrLoginRules.IsRemoteImageUrl(url))
        {
            return null;
        }
        try
        {
            return await MusicPerSourceRequest.RunAsync(
                token => _http.GetByteArrayAsync(url.Trim(), token),
                CompanionRequestTimeout,
                cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Local download (P2): GET /music/download?embed=1 returns the whole
    // song with cover art and lyrics embedded; BingLan saves it into the
    // local music folder itself and adds the karaoke .lrc sidecar the
    // lyric renderer needs. Public route — no admin session involved.
    // ------------------------------------------------------------------

    /// <summary>
    /// Downloads one track into <paramref name="targetDir"/> as
    /// "歌手 - 曲名.&lt;ext&gt;" (extension from Content-Type, sniffed
    /// from the file header when that is inconclusive), streaming to
    /// disk — the body is never held in memory. When a file with the
    /// song's base name already exists in the folder, nothing is
    /// fetched and the result reports the skip. The .lrc sidecar is
    /// best-effort: a missing lyric never fails the audio download.
    /// Null when the audio download itself failed.
    /// </summary>
    public async Task<MusicDownloadResult?> DownloadSongToLocalAsync(
        MusicOnlineTrack track,
        string targetDir,
        CancellationToken cancellationToken = default)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }

        var baseName = BuildDownloadBaseName(track);
        foreach (var extension in KnownAudioExtensions)
        {
            var existing = Path.Combine(targetDir, baseName + extension);
            if (File.Exists(existing))
            {
                var sidecar = Path.ChangeExtension(existing, ".lrc");
                return new MusicDownloadResult(
                    existing, File.Exists(sidecar) ? sidecar : null, SkippedExisting: true);
            }
        }

        var path = $"/music/download?id={Escape(track.Id)}&source={Escape(track.Source)}"
            + $"&name={Escape(track.Name)}&artist={Escape(track.Artist)}&extra={Escape(track.Extra)}&embed=1";
        string audioPath;
        try
        {
            using var request = NewAuthRequest(HttpMethod.Get, path, includeSession: false);
            using var response = await MusicPerSourceRequest.RunAsync(
                token => _authHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token),
                DownloadTimeout,
                cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            // The extension is decided by Content-Type first and by the
            // header bytes when that says nothing usable, so read the
            // prefix before opening the file, then stream the rest.
            var prefix = new byte[16];
            var prefixLength = 0;
            while (prefixLength < prefix.Length)
            {
                var read = await stream.ReadAsync(
                    prefix.AsMemory(prefixLength, prefix.Length - prefixLength), cancellationToken);
                if (read == 0)
                {
                    break;
                }
                prefixLength += read;
            }
            if (prefixLength == 0)
            {
                return null;
            }
            var extension = ExtensionForContentType(response.Content.Headers.ContentType?.MediaType)
                ?? SniffAudioExtension(prefix.AsSpan(0, prefixLength))
                ?? ".mp3";
            audioPath = Path.Combine(targetDir, baseName + extension);
            for (var suffix = 2; File.Exists(audioPath); suffix++)
            {
                audioPath = Path.Combine(targetDir, $"{baseName} ({suffix}){extension}");
            }
            try
            {
                await using (var file = new FileStream(
                    audioPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true))
                {
                    await file.WriteAsync(prefix.AsMemory(0, prefixLength), cancellationToken);
                    await stream.CopyToAsync(file, cancellationToken);
                }
            }
            catch
            {
                // A half-written file must not pose as a finished
                // download on the next attempt's existence check.
                try
                {
                    File.Delete(audioPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort; the suffix loop will route around it.
                }
                throw;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            or InvalidOperationException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }

        var lyricPath = await DownloadLyricSidecarAsync(track, audioPath, cancellationToken);
        return new MusicDownloadResult(audioPath, lyricPath, SkippedExisting: false);
    }

    /// <summary>
    /// Fetches the karaoke .lrc for a downloaded song and saves it next
    /// to the audio file, with the karaoke tail tags stripped (see
    /// <see cref="LrcParser.StripKaraokeTailTags"/>). Null when the
    /// companion has no lyric — the audio keeps its embedded USLT copy.
    /// </summary>
    private async Task<string?> DownloadLyricSidecarAsync(
        MusicOnlineTrack track,
        string audioPath,
        CancellationToken cancellationToken)
    {
        var url = $"{BaseUrl}/music/download_lrc?id={Escape(track.Id)}&source={Escape(track.Source)}"
            + $"&name={Escape(track.Name)}&artist={Escape(track.Artist)}&extra={Escape(track.Extra)}";
        try
        {
            var text = await MusicPerSourceRequest.RunAsync(
                token => _authHttp.GetStringAsync(url, token),
                CompanionRequestTimeout,
                cancellationToken);
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            var lyricPath = Path.ChangeExtension(audioPath, ".lrc");
            await File.WriteAllTextAsync(
                lyricPath, LrcParser.StripKaraokeTailTags(text), new UTF8Encoding(false), cancellationToken);
            return lyricPath;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            or InvalidOperationException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static readonly string[] KnownAudioExtensions =
        [".mp3", ".flac", ".m4a", ".ogg", ".opus", ".wav"];

    /// <summary>
    /// The already-downloaded file for a track inside
    /// <paramref name="targetDir"/>, or null. The row-level「已下载」
    /// marker keys off exactly the same base name + extension set the
    /// download itself uses, so a marked row is one the download would
    /// skip as existing.
    /// </summary>
    public string? FindLocalDownload(MusicOnlineTrack track, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            return null;
        }
        var baseName = BuildDownloadBaseName(track);
        foreach (var extension in KnownAudioExtensions)
        {
            var candidate = Path.Combine(targetDir, baseName + extension);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>"歌手 - 曲名" with filesystem-hostile characters neutralized.</summary>
    private static string BuildDownloadBaseName(MusicOnlineTrack track)
    {
        var raw = string.IsNullOrWhiteSpace(track.Artist)
            ? track.Name
            : $"{track.Artist} - {track.Name}";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            builder.Append(Array.IndexOf(invalid, c) >= 0 || char.IsControl(c) ? '_' : c);
        }
        var name = builder.ToString().Trim().TrimEnd('.').Trim();
        if (name.Length > 120)
        {
            name = name[..120].TrimEnd();
        }
        return name.Length == 0 ? "未命名歌曲" : name;
    }

    private static string? ExtensionForContentType(string? mediaType) => mediaType?.ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" => ".mp3",
        "audio/flac" or "audio/x-flac" => ".flac",
        "audio/mp4" or "audio/x-m4a" => ".m4a",
        "audio/ogg" => ".ogg",
        "audio/opus" => ".opus",
        "audio/wav" or "audio/x-wav" or "audio/wave" => ".wav",
        _ => null
    };

    /// <summary>Magic-byte fallback when Content-Type is generic (ID3/frame sync, fLaC, OggS, RIFF, ftyp).</summary>
    private static string? SniffAudioExtension(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == (byte)'I' && head[1] == (byte)'D' && head[2] == (byte)'3')
        {
            return ".mp3";
        }
        if (head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0)
        {
            return ".mp3";
        }
        if (head.Length >= 4 && head[0] == (byte)'f' && head[1] == (byte)'L' && head[2] == (byte)'a' && head[3] == (byte)'C')
        {
            return ".flac";
        }
        if (head.Length >= 4 && head[0] == (byte)'O' && head[1] == (byte)'g' && head[2] == (byte)'g' && head[3] == (byte)'S')
        {
            return ".ogg";
        }
        if (head.Length >= 4 && head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'F')
        {
            return ".wav";
        }
        if (head.Length >= 8 && head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p')
        {
            return ".m4a";
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Session store: the music_dl_session cookie value, DPAPI
    // (CurrentUser) encrypted into <companion data dir>\session.bin.
    // The admin password is never stored — it passes through the
    // setup/login form posts only. A session lasts 7 days server-side;
    // when it dies, the next 401 clears the file and sets NeedsLogin.
    // ------------------------------------------------------------------

    private void LoadSession()
    {
        try
        {
            if (!File.Exists(_sessionFilePath))
            {
                return;
            }
            var encrypted = File.ReadAllBytes(_sessionFilePath);
            var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var value = Encoding.UTF8.GetString(plain).Trim();
            _sessionCookie = value.Length == 0 ? null : value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or CryptographicException or PlatformNotSupportedException or NotSupportedException)
        {
            // A corrupt/foreign session file is the same as no session:
            // the user logs in again and it is rewritten.
            _sessionCookie = null;
        }
    }

    private void SaveSession(string cookieValue)
    {
        lock (_sessionGate)
        {
            _sessionCookie = cookieValue;
        }
        try
        {
            var directory = Path.GetDirectoryName(_sessionFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            var encrypted = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(cookieValue), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(_sessionFilePath, encrypted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or CryptographicException or PlatformNotSupportedException or NotSupportedException)
        {
            // The in-memory copy still serves this run; persistence is
            // best-effort (the session can always be re-earned by login).
        }
    }

    private void ClearSession()
    {
        lock (_sessionGate)
        {
            _sessionCookie = null;
        }
        try
        {
            if (File.Exists(_sessionFilePath))
            {
                File.Delete(_sessionFilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover file would fail to load as a valid session only
            // if the server still accepted it; the next successful
            // login rewrites it anyway.
        }
    }

    /// <summary>Builds an auth-group request carrying the stored session cookie.</summary>
    private HttpRequestMessage NewAuthRequest(HttpMethod method, string path, bool includeSession = true)
    {
        var request = new HttpRequestMessage(method, BaseUrl + path);
        // P2-D1: without this header the companion treats the request
        // as a browser navigation and answers admin routes with a
        // 302 → /music/setup instead of the JSON verdict (401 +
        // setupRequired), which the probe used to read as Unreachable.
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        string? cookie;
        lock (_sessionGate)
        {
            cookie = _sessionCookie;
        }
        if (includeSession && !string.IsNullOrEmpty(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", $"{SessionCookieName}={cookie}");
        }
        return request;
    }

    private Task<HttpResponseMessage> SendAuthAsync(
        HttpRequestMessage request,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        MusicPerSourceRequest.RunAsync(
            token => _authHttp.SendAsync(request, token), timeout, cancellationToken);

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
            or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    /// <summary>
    /// On a setup/login 302, harvests the music_dl_session value out of
    /// Set-Cookie and persists it (DPAPI). False when no cookie came.
    /// </summary>
    private bool TryCaptureSession(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            return false;
        }
        foreach (var header in cookies)
        {
            var start = header.IndexOf(SessionCookieName + "=", StringComparison.Ordinal);
            if (start < 0)
            {
                continue;
            }
            var valueStart = start + SessionCookieName.Length + 1;
            var end = header.IndexOf(';', valueStart);
            var value = (end < 0 ? header[valueStart..] : header[valueStart..end]).Trim();
            if (value.Length == 0)
            {
                continue;
            }
            SaveSession(value);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Applies the shared 401 rules: a body carrying setupRequired
    /// means "not initialized" (reported to the sink, session kept);
    /// any other 401 means the session is dead — it is cleared and
    /// <see cref="NeedsLogin"/> is set. Returns true for the
    /// setupRequired shape.
    /// </summary>
    private bool HandleUnauthorized(string body)
    {
        if (body.Contains("setupRequired", StringComparison.Ordinal))
        {
            _setupStateSink?.Invoke(true);
            return true;
        }
        ClearSession();
        NeedsLogin = true;
        _setupStateSink?.Invoke(false);
        return false;
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException)
        {
            return string.Empty;
        }
    }

    private static string? GetRawJson(JsonElement root, string property) =>
        root.TryGetProperty(property, out var element) ? element.GetRawText() : null;

    /// <summary>
    /// Every companion call goes through here so each request carries its
    /// own timeout budget and internal timeouts come back as
    /// TimeoutException — never as a bare TaskCanceledException that a
    /// caller could mistake for its own cancellation (see
    /// <see cref="MusicPerSourceRequest"/>). A cancellation the caller
    /// actually requested still propagates as OperationCanceledException.
    /// </summary>
    private Task<string> GetCompanionStringAsync(string url, TimeSpan timeout, CancellationToken cancellationToken) =>
        MusicPerSourceRequest.RunAsync(token => _http.GetStringAsync(url, token), timeout, cancellationToken);

    private static string Escape(string? value) => Uri.EscapeDataString(value ?? string.Empty);

    private static string? GetString(JsonElement root, string property) =>
        root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static bool GetBool(JsonElement root, string property) =>
        root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.True;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _http.Dispose();
        _authHttp.Dispose();
    }
}
