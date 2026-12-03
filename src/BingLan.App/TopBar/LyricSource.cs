using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

/// <summary>
/// Fetches a track's lyric and keeps a local copy.
/// </summary>
/// <remarks>
/// Only the track name, artist and length leave the machine; nothing about the user or the
/// machine is sent. NetEase is tried first because it carries the Chinese catalogue the bar
/// is most often asked for, with LRCLIB as a fallback. Results are cached per track and
/// length so a live version never serves the studio version's lyric, and only successful
/// lookups are cached so a transient failure can be retried.
/// </remarks>
internal static class LyricSource
{
    private const string NetEaseSearchUrl = "https://music.163.com/api/search/get";
    private const string NetEaseLyricUrl = "https://music.163.com/api/song/lyric";

    /// <summary>网易云接口要求带 Referer，其余源不能带（酷狗会因此拒绝请求）。</summary>
    private static readonly Uri NetEaseReferer = new("https://music.163.com/");

    /// <summary>QQ音乐接口要求 y.qq.com 的 Referer，否则返回空结果。</summary>
    private static readonly Uri QqReferer = new("https://y.qq.com/");

    /// <summary>网易云接口要求带 Referer；酷狗等源不能带，所以按请求设置。</summary>
    private static Task<HttpResponseMessage> SendNetEaseAsync(string url, CancellationToken cancellationToken)
        => Client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Referrer = NetEaseReferer } },
            cancellationToken);

    /// <summary>候选歌词最多尝试几首，避免同名歌把请求拖长。</summary>
    private const int MaxCandidates = 3;

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0 Safari/537.36");

        return client;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Reads a cached lyric document, or returns <c>null</c> when not cached yet.</summary>
    internal static LyricDocument? TryReadCache(string artist, string title, TimeSpan duration)
    {
        var path = CachePath(artist, title, duration);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            // 只缓存有词的结果；空文件是失败标记，读到就丢掉并重查。
            if (new FileInfo(path).Length <= 3)
            {
                File.Delete(path);
                return null;
            }

            var text = File.ReadAllText(path, Encoding.UTF8);
            var document = LyricParserRules.Parse(text);
            return IsUsable(document, duration) ? document : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Looks the track up, NetEase first and LRCLIB second, and caches a usable result.
    /// </summary>
    internal static async Task<LyricDocument> FetchAsync(
        string appId,
        string artist,
        string title,
        TimeSpan duration,
        bool preferLive,
        CancellationToken cancellationToken)
    {
        // 先查播放器自家曲库（命中率最高、最省一次请求），再查其它家兜底：
        // 各家曲库都有独家曲目，互相兜底才能把覆盖率拉满。失败才多发请求。
        var attempts = BuildAttempts(appId, artist, title, duration, preferLive, cancellationToken);
        var document = LyricDocument.Empty;
        foreach (var attempt in attempts)
        {
            document = await attempt().ConfigureAwait(false);
            if (IsUsable(document, duration))
            {
                break;
            }
        }

        if (!IsUsable(document, duration))
        {
            document = await FetchExactAsync(artist, title, cancellationToken).ConfigureAwait(false);
        }

        if (!IsUsable(document, duration))
        {
            document = await FetchSearchAsync(artist, title, cancellationToken).ConfigureAwait(false);
        }

        if (IsUsable(document, duration))
        {
            WriteCache(artist, title, duration, document);
            return document;
        }

        return LyricDocument.Empty;
    }

    /// <summary>
    /// A document is usable when it has lines, is not a provider placeholder, and its span
    /// overlaps the track length. A wrong lyric is worse than none: it looks like a bug.
    /// </summary>
    /// <summary>按当前播放器决定尝试顺序：自家曲库优先，其余按覆盖广度兜底。</summary>
    private static List<Func<Task<LyricDocument>>> BuildAttempts(
        string appId,
        string artist,
        string title,
        TimeSpan duration,
        bool preferLive,
        CancellationToken cancellationToken)
    {
        var attempts = new List<Func<Task<LyricDocument>>>(3);
        if (IsQqMusic(appId))
        {
            attempts.Add(() => TryQqAsync(title, artist, cancellationToken));
            attempts.Add(() => TryNetEaseAsync(artist, title, duration, preferLive, cancellationToken));
            attempts.Add(() => TryKugouAsync(title, artist, cancellationToken));
            return attempts;
        }

        if (IsKugou(appId))
        {
            attempts.Add(() => TryKugouAsync(title, artist, cancellationToken));
            attempts.Add(() => TryNetEaseAsync(artist, title, duration, preferLive, cancellationToken));
            attempts.Add(() => TryQqAsync(title, artist, cancellationToken));
            return attempts;
        }

        // 浏览器等来源无法判断站点，走覆盖最广的两家，QQ 作为最后一层。
        attempts.Add(() => TryNetEaseAsync(artist, title, duration, preferLive, cancellationToken));
        attempts.Add(() => TryKugouAsync(title, artist, cancellationToken));
        attempts.Add(() => TryQqAsync(title, artist, cancellationToken));
        return attempts;
    }

    private static bool IsQqMusic(string appId)
        => appId.Contains("qqmusic", StringComparison.OrdinalIgnoreCase);

    private static bool IsKugou(string appId)
        => appId.Contains("kugou", StringComparison.OrdinalIgnoreCase);

    /// <summary>酷狗取词；任何网络或解析异常都当作"这家没有"，不阻断后面的兜底。</summary>
    private static async Task<LyricDocument> TryQqAsync(
        string title,
        string artist,
        CancellationToken cancellationToken)
    {
        try
        {
            return await FetchQqAsync(title, artist, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or JsonException
            or FormatException
            or InvalidOperationException)
        {
            return LyricDocument.Empty;
        }
    }

    /// <summary>
    /// QQ音乐歌词：正式搜索接口现在要签名，只有联想接口（smartbox）还能匿名用，
    /// 它按关键词给出 songmid，再据此取歌词（base64 LRC）。只取首条，
    /// 歌词是否对由调用方的跨度校验兜底。
    /// </summary>
    private static async Task<LyricDocument> FetchQqAsync(
        string title,
        string artist,
        CancellationToken cancellationToken)
    {
        var keyword = Uri.EscapeDataString($"{title} {artist}".Trim());
        var searchUrl = "https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg"
            + $"?key={keyword}&format=json&g_tk=5381&loginUin=0&hostUin=0"
            + "&inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq.json&needNewCode=0";

        using var searchResponse = await SendQqAsync(searchUrl, cancellationToken).ConfigureAwait(false);
        if (searchResponse.StatusCode != HttpStatusCode.OK)
        {
            return LyricDocument.Empty;
        }

        var searchBody = await searchResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        string? songMid;
        using (var json = JsonDocument.Parse(searchBody))
        {
            if (!json.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("song", out var song)
                || !song.TryGetProperty("itemlist", out var items)
                || items.ValueKind != JsonValueKind.Array
                || items.GetArrayLength() == 0)
            {
                return LyricDocument.Empty;
            }

            var first = items[0];
            songMid = first.TryGetProperty("mid", out var midElement) && midElement.ValueKind == JsonValueKind.String
                ? midElement.GetString()
                : null;
        }

        if (string.IsNullOrEmpty(songMid))
        {
            return LyricDocument.Empty;
        }

        var lyricUrl = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg"
            + $"?songmid={songMid}&format=json&nobase64=0&g_tk=5381&loginUin=0&hostUin=0"
            + "&inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq.json&needNewCode=0";
        using var lyricResponse = await SendQqAsync(lyricUrl, cancellationToken).ConfigureAwait(false);
        if (lyricResponse.StatusCode != HttpStatusCode.OK)
        {
            return LyricDocument.Empty;
        }

        var lyricBody = await lyricResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var lyricJson = JsonDocument.Parse(lyricBody);
        if (!lyricJson.RootElement.TryGetProperty("lyric", out var lyricElement)
            || lyricElement.ValueKind != JsonValueKind.String)
        {
            return LyricDocument.Empty;
        }

        var base64 = lyricElement.GetString();
        if (string.IsNullOrEmpty(base64))
        {
            return LyricDocument.Empty;
        }

        var text = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        return LyricParserRules.Parse(System.Net.WebUtility.HtmlDecode(text));
    }

    /// <summary>QQ音乐接口要求 y.qq.com 的 Referer，否则返回空。</summary>
    private static Task<HttpResponseMessage> SendQqAsync(string url, CancellationToken cancellationToken)
        => Client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Referrer = QqReferer } },
            cancellationToken);

    /// <summary>酷狗取词；任何网络或解析异常都当作"这家没有"，不阻断后面的兜底。</summary>
    private static async Task<LyricDocument> TryKugouAsync(
        string title,
        string artist,
        CancellationToken cancellationToken)
    {
        try
        {
            return await FetchKugouAsync(title, artist, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or JsonException
            or FormatException
            or InvalidOperationException)
        {
            return LyricDocument.Empty;
        }
    }

    /// <summary>网易云取词；异常同样当作"这家没有"。</summary>
    private static async Task<LyricDocument> TryNetEaseAsync(
        string artist,
        string title,
        TimeSpan duration,
        bool preferLive,
        CancellationToken cancellationToken)
    {
        try
        {
            return await FetchNetEaseAsync(artist, title, duration, preferLive, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or JsonException
            or FormatException
            or InvalidOperationException)
        {
            return LyricDocument.Empty;
        }
    }

    /// <summary>
    /// 酷狗歌词：搜索拿 hash → 取候选 id/accesskey → 下载 LRC（base64）。
    /// 搜索主机在本机经常握手失败，所以 HTTPS 优先、失败退回 HTTP；
    /// 取词和下载两段始终走 HTTPS。
    /// </summary>
    private static async Task<LyricDocument> FetchKugouAsync(
        string title,
        string artist,
        CancellationToken cancellationToken)
    {
        var hash = await SearchKugouHashAsync(title, artist, cancellationToken).ConfigureAwait(false);
        if (hash is null)
        {
            return LyricDocument.Empty;
        }

        try
        {
            var searchUrl = $"https://krcs.kugou.com/search?ver=1&man=yes&client=mobi&keyword=&duration=&hash={hash}";
            using var searchResponse = await SendNetEaseAsync(searchUrl, cancellationToken).ConfigureAwait(false);
            if (searchResponse.StatusCode != HttpStatusCode.OK)
            {
                return LyricDocument.Empty;
            }

            var searchBody = await searchResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var json = JsonDocument.Parse(searchBody);
            if (!json.RootElement.TryGetProperty("candidates", out var candidates)
                || candidates.ValueKind != JsonValueKind.Array
                || candidates.GetArrayLength() == 0)
            {
                return LyricDocument.Empty;
            }

            var first = candidates[0];
            // 酷狗的 id 可能是数字也可能是字符串，两种都要接。
            if (!first.TryGetProperty("id", out var idElement)
                || !first.TryGetProperty("accesskey", out var keyElement))
            {
                return LyricDocument.Empty;
            }

            var lyricId = idElement.ValueKind == JsonValueKind.Number
                ? idElement.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
                : idElement.GetString();
            if (string.IsNullOrEmpty(lyricId))
            {
                return LyricDocument.Empty;
            }

            var downloadUrl = "https://lyrics.kugou.com/download?ver=1&client=pc"
                + $"&id={lyricId}&accesskey={keyElement.GetString()}&fmt=lrc&charset=utf8";
            using var downloadResponse = await Client.GetAsync(downloadUrl, cancellationToken).ConfigureAwait(false);
            if (downloadResponse.StatusCode != HttpStatusCode.OK)
            {
                return LyricDocument.Empty;
            }

            var downloadBody = await downloadResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var download = JsonDocument.Parse(downloadBody);
            if (!download.RootElement.TryGetProperty("content", out var content)
                || content.ValueKind != JsonValueKind.String)
            {
                return LyricDocument.Empty;
            }

            var base64 = content.GetString();
            if (string.IsNullOrEmpty(base64))
            {
                return LyricDocument.Empty;
            }

            var text = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            return LyricParserRules.Parse(text);
        }
        catch (JsonException)
        {
            return LyricDocument.Empty;
        }
        catch (FormatException)
        {
            return LyricDocument.Empty;
        }
    }

    /// <summary>搜索酷狗曲库并按标题/歌手挑选最匹配的一条，返回它的 hash。</summary>
    private static async Task<string?> SearchKugouHashAsync(
        string title,
        string artist,
        CancellationToken cancellationToken)
    {
        var keyword = Uri.EscapeDataString($"{title} {artist}".Trim());
        foreach (var scheme in new[] { "http", "https" })
        {
            var url = $"{scheme}://mobilecdn.kugou.com/api/v3/search/song"
                + $"?format=json&keyword={keyword}&page=1&pagesize=10";
            try
            {
                using var response = await Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    continue;
                }

                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var json = JsonDocument.Parse(body);
                if (!json.RootElement.TryGetProperty("data", out var data)
                    || !data.TryGetProperty("info", out var info)
                    || info.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                var wantedTitle = LyricTitleRules.NormalizeForCompare(title);
                var wantedArtist = LyricTitleRules.NormalizeForCompare(artist);
                string? fallback = null;
                foreach (var song in info.EnumerateArray())
                {
                    if (!song.TryGetProperty("hash", out var hashElement) || hashElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    fallback ??= hashElement.GetString();
                    var songTitle = song.TryGetProperty("songname", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                        ? LyricTitleRules.NormalizeForCompare(nameElement.GetString())
                        : string.Empty;
                    var singer = song.TryGetProperty("singername", out var singerElement) && singerElement.ValueKind == JsonValueKind.String
                        ? LyricTitleRules.NormalizeForCompare(singerElement.GetString())
                        : string.Empty;

                    var titleOk = songTitle.Length > 0
                        && (songTitle == wantedTitle
                            || songTitle.Contains(wantedTitle, StringComparison.Ordinal)
                            || wantedTitle.Contains(songTitle, StringComparison.Ordinal));
                    var artistOk = wantedArtist.Length > 0
                        && singer.Length > 0
                        && (singer.Contains(wantedArtist, StringComparison.Ordinal)
                            || wantedArtist.Contains(singer, StringComparison.Ordinal));
                    if (titleOk && artistOk)
                    {
                        return hashElement.GetString();
                    }
                }

                return fallback;
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // 该主机 HTTPS 常握手超时，换下一个协议再试。
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }
    private static bool IsUsable(LyricDocument document, TimeSpan duration)
        => document.HasLines
            && !IsPlaceholder(document)
            && LyricTimelineRules.IsPlausibleForDuration(document.Lines, duration);

    /// <summary>
    /// Whether the lyric is a provider placeholder such as "暂无歌词"/"纯音乐"; those look
    /// like a single line and should be treated as a miss.
    /// </summary>
    internal static bool IsPlaceholder(LyricDocument document)
    {
        if (document.Lines.Count != 1)
        {
            return false;
        }

        var text = document.Lines[0].Text.Trim();
        if (text.Length > 12)
        {
            return false;
        }

        return text.Contains("暂无歌词", StringComparison.Ordinal)
            || text.Contains("纯音乐", StringComparison.Ordinal)
            || text.Contains("请欣赏", StringComparison.Ordinal)
            || text.Contains("没有歌词", StringComparison.Ordinal);
    }

    /// <summary>
    /// NetEase search, then ranked candidates. Each candidate's lyric is checked against the
    /// track length before it is accepted, so a same-named cover does not win by accident.
    /// </summary>
    private static async Task<LyricDocument> FetchNetEaseAsync(
        string artist,
        string title,
        TimeSpan duration,
        bool preferLive,
        CancellationToken cancellationToken)
    {
        var query = Uri.EscapeDataString($"{title} {artist}".Trim());
        var searchUrl = $"{NetEaseSearchUrl}?s={query}&type=1&limit=10";
        try
        {
            using var searchResponse = await SendNetEaseAsync(searchUrl, cancellationToken).ConfigureAwait(false);
            if (searchResponse.StatusCode != HttpStatusCode.OK)
            {
                return LyricDocument.Empty;
            }

            var searchBody = await searchResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var candidates = RankCandidates(searchBody, artist, title, duration, preferLive);
            foreach (var songId in candidates)
            {
                var document = await FetchNetEaseLyricAsync(songId, cancellationToken).ConfigureAwait(false);
                if (IsUsable(document, duration))
                {
                    return document;
                }
            }

            return LyricDocument.Empty;
        }
        catch (JsonException)
        {
            return LyricDocument.Empty;
        }
    }

    private static async Task<LyricDocument> FetchNetEaseLyricAsync(string songId, CancellationToken cancellationToken)
    {
        var lyricUrl = $"{NetEaseLyricUrl}?id={songId}&lv=-1&kv=-1&tv=-1";
        using var response = await SendNetEaseAsync(lyricUrl, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return LyricDocument.Empty;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("lrc", out var lrc)
                || !lrc.TryGetProperty("lyric", out var lyricText)
                || lyricText.ValueKind != JsonValueKind.String)
            {
                return LyricDocument.Empty;
            }

            return LyricParserRules.Parse(lyricText.GetString());
        }
        catch (JsonException)
        {
            return LyricDocument.Empty;
        }
    }

    /// <summary>
    /// Scores search hits by title, artist and length, and returns the ids worth trying.
    /// A title that does not overlap at all is dropped outright; the rest are ranked so the
    /// exact artist and the exact length win over a cover or a live version.
    /// </summary>
    private static List<string> RankCandidates(string searchBody, string artist, string title, TimeSpan duration, bool preferLive)
    {
        var ranked = new List<(int Score, string Id)>();
        try
        {
            using var json = JsonDocument.Parse(searchBody);
            if (!json.RootElement.TryGetProperty("result", out var result)
                || !result.TryGetProperty("songs", out var songs)
                || songs.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var wantedTitle = LyricTitleRules.NormalizeForCompare(title);
            var wantedArtist = LyricTitleRules.NormalizeForCompare(artist);
            foreach (var song in songs.EnumerateArray())
            {
                if (!song.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                var songTitle = song.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? LyricTitleRules.NormalizeForCompare(nameElement.GetString())
                    : string.Empty;

                var score = 0;
                if (songTitle.Length > 0 && songTitle == wantedTitle)
                {
                    score += 100;
                }
                else if (songTitle.Length > 0
                    && wantedTitle.Length > 0
                    && (songTitle.Contains(wantedTitle, StringComparison.Ordinal)
                        || wantedTitle.Contains(songTitle, StringComparison.Ordinal)))
                {
                    score += 40;
                }
                else
                {
                    continue;
                }

                if (wantedArtist.Length > 0)
                {
                    // SMTC 会把多歌手拼成一串（"GAI周延 / 吉克隽逸"），整串几乎不可能
                    // 与某一条完全相等；拆开后任一位对上就算命中。
                    var best = 0;
                    foreach (var part in SplitArtists(wantedArtist))
                    {
                        if (MatchesAnyArtist(song, part, out var exactArtist))
                        {
                            best = Math.Max(best, exactArtist ? 50 : 30);
                        }
                    }

                    score += best;
                }
                if (duration > TimeSpan.Zero
                    && song.TryGetProperty("duration", out var durationElement)
                    && durationElement.ValueKind == JsonValueKind.Number)
                {
                    var candidateMs = durationElement.GetInt64();
                    var difference = Math.Abs(candidateMs - (long)duration.TotalMilliseconds);
                    if (difference <= 3000)
                    {
                        score += 50;
                    }
                    else if (difference <= 15000)
                    {
                        score += 15;
                    }
                }

                // 版本感知：播放的是 Live 版就优先 Live 条目，反之避开 Live 条目。
                var candidateIsLive = IsLiveCandidate(song, out _);
                if (preferLive && candidateIsLive)
                {
                    score += 30;
                }
                else if (!preferLive && candidateIsLive)
                {
                    score -= 30;
                }

                ranked.Add((score, idElement.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
        catch (JsonException)
        {
            return [];
        }

        ranked.Sort(static (left, right) => right.Score.CompareTo(left.Score));

        // 只有一条命中时放宽门槛；多条时必须带歌手或时长信号，否则宁可不要歌词。
        var threshold = ranked.Count <= 1 ? 90 : 130;
        return ranked.Where(candidate => candidate.Score >= threshold)
            .Take(MaxCandidates)
            .Select(candidate => candidate.Id)
            .ToList();
    }

    private static string[] SplitArtists(string artist)
        => artist.Split(['/', '、', '&', ',', ';', '，', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>候选是否是现场版：标题或专辑里带 live / 现场 标记。</summary>
    private static bool IsLiveCandidate(JsonElement song, out string name)
    {
        name = song.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString() ?? string.Empty
            : string.Empty;
        var album = song.TryGetProperty("album", out var albumElement)
            && albumElement.ValueKind == JsonValueKind.Object
            && albumElement.TryGetProperty("name", out var albumName)
            && albumName.ValueKind == JsonValueKind.String
            ? albumName.GetString() ?? string.Empty
            : string.Empty;

        var text = $"{name} {album}";
        return text.Contains("live", StringComparison.OrdinalIgnoreCase)
            || text.Contains("现场", StringComparison.Ordinal)
            || text.Contains("演唱会", StringComparison.Ordinal);
    }

    private static bool MatchesAnyArtist(JsonElement song, string wantedArtist, out bool exact)
    {
        exact = false;
        if (!song.TryGetProperty("artists", out var artists) || artists.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var contained = false;
        foreach (var entry in artists.EnumerateArray())
        {
            if (!entry.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var candidate = LyricTitleRules.NormalizeForCompare(name.GetString());
            if (candidate.Length == 0)
            {
                continue;
            }

            if (string.Equals(candidate, wantedArtist, StringComparison.Ordinal))
            {
                exact = true;
                return true;
            }

            if (candidate.Contains(wantedArtist, StringComparison.Ordinal)
                || wantedArtist.Contains(candidate, StringComparison.Ordinal))
            {
                contained = true;
            }
        }

        return contained;
    }

    private static async Task<LyricDocument> FetchExactAsync(
        string artist,
        string title,
        CancellationToken cancellationToken)
    {
        var url = $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(artist)}"
            + $"&track_name={Uri.EscapeDataString(title)}";
        using var response = await Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return LyricDocument.Empty;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseLrclibSingle(body);
    }

    private static async Task<LyricDocument> FetchSearchAsync(
        string artist,
        string title,
        CancellationToken cancellationToken)
    {
        var query = Uri.EscapeDataString($"{title} {artist}".Trim());
        var url = $"https://lrclib.net/api/search?q={query}";
        using var response = await Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return LyricDocument.Empty;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Array)
            {
                return LyricDocument.Empty;
            }

            foreach (var hit in json.RootElement.EnumerateArray())
            {
                var document = ParseLrclibElement(hit);
                if (document.HasLines)
                {
                    return document;
                }
            }
        }
        catch (JsonException)
        {
            return LyricDocument.Empty;
        }

        return LyricDocument.Empty;
    }

    private static LyricDocument ParseLrclibSingle(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return ParseLrclibElement(json.RootElement);
        }
        catch (JsonException)
        {
            return LyricDocument.Empty;
        }
    }

    private static LyricDocument ParseLrclibElement(JsonElement element)
    {
        if (!element.TryGetProperty("syncedLyrics", out var synced) || synced.ValueKind != JsonValueKind.String)
        {
            return LyricDocument.Empty;
        }

        return LyricParserRules.Parse(synced.GetString());
    }

    private static void WriteCache(string artist, string title, TimeSpan duration, LyricDocument document)
    {
        try
        {
            var path = CachePath(artist, title, duration);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Serialize(document), Encoding.UTF8);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Rebuilds the plain LRC form so the cache file stays readable and small.</summary>
    private static string Serialize(LyricDocument document)
    {
        var builder = new StringBuilder();
        foreach (var line in document.Lines)
        {
            builder.Append('[')
                .Append((int)line.Time.TotalMinutes)
                .Append(':')
                .Append(line.Time.Seconds.ToString("00"))
                .Append('.')
                .Append(line.Time.Milliseconds.ToString("000"))
                .Append(']')
                .Append(line.Text)
                .Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Cache key includes the track length so the live version and the studio version keep
    /// separate lyrics; rounding to five seconds absorbs the tiny length differences the
    /// players report for the same file.
    /// </summary>
    private static string CachePath(string artist, string title, TimeSpan duration)
    {
        var baseFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BingLanWidgets",
            "lyrics");
        var lengthBucket = (int)Math.Round(duration.TotalSeconds / 5d);
        var key = LyricTitleRules.NormalizeForCompare($"{title}|{artist}|{lengthBucket}");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return Path.Combine(baseFolder, $"{hash}.lrc");
    }
}
