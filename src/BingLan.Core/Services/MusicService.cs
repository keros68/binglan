using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Pure playlist and play-mode logic for the music card, plus the schema
/// v86 step that gives every install its single standing player card.
/// The actual audio output lives in the app layer (MediaPlayer engine);
/// everything here is deterministic and unit-testable.
/// </summary>
public static class MusicService
{
    public const double DefaultVolume = 0.8d;

    /// <summary>Extensions the in-process player (WPF MediaPlayer / WMF) can open.</summary>
    public static readonly string[] SupportedExtensions =
        [".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma", ".ogg", ".opus"];

    public static MusicWidgetState CreateDefaultWidget() => new();

    public static double ClampVolume(double volume) =>
        double.IsNaN(volume) ? DefaultVolume : Math.Clamp(volume, 0d, 1d);

    public static bool IsSupportedAudioFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        var trimmed = path.Trim();
        // 在线条目：Path 是跟班的 stream 地址（带 query，扩展名判不出），
        // http/https 绝对地址直接放行。本地文件仍走下面的扩展名白名单，
        // 校验路径一字未动。
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return SupportedExtensions.Contains(
            Path.GetExtension(trimmed), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds the playlist entry for one online search result. The stream
    /// URL becomes the entry's Path (the engine opens it like any other
    /// Uri), and the companion-facing identity (source / id / extra /
    /// duration) rides along for lyric and switch-source calls.
    /// </summary>
    public static MusicTrackState CreateOnlineTrackState(MusicOnlineTrack track, string streamUrl) => new()
    {
        Path = streamUrl,
        Title = track.Name,
        Artist = track.Artist,
        Source = track.Source,
        OnlineId = track.Id,
        Extra = track.Extra,
        OnlineDurationSeconds = Math.Max(0, track.DurationSeconds)
    };

    /// <summary>Rebuilds the companion-facing track from a playlist entry (online entries only).</summary>
    public static MusicOnlineTrack ToOnlineTrack(MusicTrackState track) => new(
        track.OnlineId,
        track.Source,
        track.Title,
        track.Artist,
        string.Empty,
        string.Empty,
        string.Empty,
        Math.Max(0, track.OnlineDurationSeconds),
        track.Extra);

    /// <summary>
    /// Adds an online entry to the playlist, de-duplicated by
    /// (source, online id) — re-adding the same online song selects the
    /// existing entry instead of growing the list. Local entries are never
    /// matched. Returns the entry's index (-1 when the entry is not online).
    /// </summary>
    public static int AddOnlineTrack(MusicWidgetState widget, MusicTrackState track)
    {
        if (!track.IsOnline)
        {
            return -1;
        }
        for (var i = 0; i < widget.Playlist.Count; i++)
        {
            var existing = widget.Playlist[i];
            if (existing.IsOnline
                && string.Equals(existing.Source, track.Source, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.OnlineId, track.OnlineId, StringComparison.Ordinal))
            {
                // Same song from the same source: refresh the stream URL
                // and metadata in place (the port may have changed).
                existing.Path = track.Path;
                existing.Title = track.Title;
                existing.Artist = track.Artist;
                existing.Extra = track.Extra;
                existing.OnlineDurationSeconds = track.OnlineDurationSeconds;
                if (track.PlayOrigin is not null)
                {
                    existing.PlayOrigin = CloneTrackState(track).PlayOrigin;
                }
                return i;
            }
        }
        widget.Playlist.Add(track);
        if (widget.CurrentTrackIndex < 0)
        {
            widget.CurrentTrackIndex = widget.Playlist.Count - 1;
        }
        ClampCurrentIndex(widget);
        return widget.Playlist.Count - 1;
    }

    private static string OnlineKey(MusicTrackState track) =>
        $"{track.Source.Trim().ToLowerInvariant()}\u001f{track.OnlineId}";

    /// <summary>
    /// Installs a whole online queue (the list the owner clicked in —
    /// search results, a chart / recommended-playlist song list, or a
    /// 我的歌单 song list) as the playlist, REPLACING whatever was
    /// there, and returns the index of the queue entry at
    /// <paramref name="startOffset"/> within the de-duplicated queue.
    ///
    /// Why replacement, not append: the engine's advance chain
    /// (MediaEnded → NextIndex) only ever walks
    /// <see cref="MusicWidgetState.Playlist"/>, so the playlist IS the
    /// queue scope for every play mode. The owner's rule (2026-12-02)
    /// is that clicking play in a list makes THAT list the queue —
    /// 顺序 / 列表循环 / 单曲 / 随机 never leave it. The earlier
    /// install-as-tail-segment version left earlier lists' songs in
    /// the playlist, and list-loop wrap (or a shuffle pick) then
    /// landed on a song from a list the owner had long left — the
    /// cross-list bleed the owner caught live. Only the explicit
    /// add-to-playlist actions （添加文件 / 添加文件夹） may append;
    /// point-and-play always replaces. A failed call (empty queue /
    /// offset naming no entry) returns -1 and leaves the playlist
    /// untouched. Non-online entries are ignored; duplicates inside
    /// the queue collapse to their first occurrence.
    /// </summary>
    public static int AddOnlineQueue(
        MusicWidgetState widget,
        IReadOnlyList<MusicTrackState> queue,
        int startOffset)
    {
        var distinct = new List<MusicTrackState>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var startInDistinct = -1;
        for (var i = 0; i < queue.Count; i++)
        {
            var entry = queue[i];
            if (!entry.IsOnline || !seen.Add(OnlineKey(entry)))
            {
                continue;
            }
            if (i == startOffset)
            {
                startInDistinct = distinct.Count;
            }
            distinct.Add(entry);
        }
        if (distinct.Count == 0 || startInDistinct < 0)
        {
            return -1;
        }
        widget.Playlist.Clear();
        widget.Playlist.AddRange(distinct);
        var startIndex = startInDistinct;
        widget.CurrentTrackIndex = startIndex;
        ClampCurrentIndex(widget);
        return startIndex;
    }

    /// <summary>Maximum entries kept in <see cref="MusicWidgetState.PlayHistory"/>.</summary>
    public const int HistoryLimit = 200;

    /// <summary>A field-by-field copy of a track entry (entries are shared by reference otherwise).</summary>
    public static MusicTrackState CloneTrackState(MusicTrackState track) => new()
    {
        Path = track.Path,
        Title = track.Title,
        Artist = track.Artist,
        Source = track.Source,
        OnlineId = track.OnlineId,
        Extra = track.Extra,
        OnlineDurationSeconds = track.OnlineDurationSeconds,
        OriginRepaired = track.OriginRepaired,
        OriginAttributed = track.OriginAttributed,
        // One level only: the origin is a plain entry, never a chain.
        PlayOrigin = track.PlayOrigin is { } origin
            ? new MusicTrackState
            {
                Path = origin.Path,
                Title = origin.Title,
                Artist = origin.Artist,
                Source = origin.Source,
                OnlineId = origin.OnlineId,
                Extra = origin.Extra,
                OnlineDurationSeconds = origin.OnlineDurationSeconds
            }
            : null
    };

    /// <summary>
    /// The entry a play of <paramref name="track"/> is attributed to:
    /// when a switch-source substitute did the actual playing, the song
    /// still belongs to the entry the owner selected
    /// (<see cref="MusicTrackState.PlayOrigin"/>); otherwise the track
    /// itself. History recording and the now-playing source icon both
    /// resolve through here so they can never disagree.
    /// </summary>
    public static MusicTrackState AttributedEntry(MusicTrackState track) =>
        track.PlayOrigin is { IsOnline: true } origin ? origin : track;

    /// <summary>
    /// Identity used for history de-duplication: an online entry is
    /// its (source, platform id); a local entry is its file path.
    /// </summary>
    private static bool SameHistoryIdentity(MusicTrackState a, MusicTrackState b)
    {
        if (a.IsOnline || b.IsOnline)
        {
            return a.IsOnline && b.IsOnline
                && string.Equals(a.Source, b.Source, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.OnlineId, b.OnlineId, StringComparison.Ordinal);
        }
        return string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Records one actually-started track at the front of the play
    /// history: a repeat play of the same song keeps a single entry
    /// and moves it to the front; the tail is trimmed to
    /// <see cref="HistoryLimit"/>. The stored entry is a clone, so
    /// later playlist edits never rewrite history.
    /// </summary>
    public static void RecordHistory(MusicWidgetState widget, MusicTrackState track)
    {
        // Attribution (2026-12-02 主人令，第八条): a switch-source
        // substitute must not overwrite the song's own source in the
        // history — the owner clicked the ORIGINAL row (e.g. a kugou
        // row whose playback was substituted by kuwo), so the record
        // carries the original entry's source/id, never the
        // substitute's. Before this, the substitute was cloned as-is
        // and the history showed the substitute's source (or, when the
        // substitute identity was later lost, fell back to the local
        // folder glyph) for a song that was never local.
        var attributed = AttributedEntry(track);
        var record = CloneTrackState(attributed);
        if (!ReferenceEquals(attributed, track))
        {
            // Attribution precedence (final5, 主人 2026-12-02 令):
            // this record's identity comes from PlayOrigin — the
            // authoritative source for history attribution. The mark
            // makes RepairHistoryOrigins skip the entry in every save
            // cycle, so a later repair pass can never rewrite it back
            // to the substitute that actually played (final4现场:
            // 归属记对了，又被 Normalize 回填按替身身份翻回 kuwo 并
            // 打上 OriginRepaired).
            record.OriginAttributed = true;
        }
        widget.PlayHistory.RemoveAll(entry => SameHistoryIdentity(entry, attributed));
        widget.PlayHistory.Insert(0, record);
        if (widget.PlayHistory.Count > HistoryLimit)
        {
            widget.PlayHistory.RemoveRange(
                HistoryLimit, widget.PlayHistory.Count - HistoryLimit);
        }
    }

    /// <summary>Same song for origin-repair purposes: exact title + artist, trimmed, case-insensitive.</summary>
    private static bool SameSongForRepair(MusicTrackState a, MusicTrackState b) =>
        !string.IsNullOrWhiteSpace(a.Title)
        && string.Equals(a.Title.Trim(), b.Title.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(
            (a.Artist ?? string.Empty).Trim(),
            (b.Artist ?? string.Empty).Trim(),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Stock repair for play-history entries whose recorded source was
    /// LOST (or fell to a substitute / local fallback) — the 第八条
    /// stock case: 《青花瓷》 recorded as kuwo/324244 although the song
    /// the owner selected is the kugou entry (kugou/37A8F5…). An entry
    /// is repaired only on hard evidence, never on a guess:
    /// (1) the same song (exact title + artist) exists in the
    ///     PERSISTENT lists as an online entry with a different
    ///     (source, id) identity, and that identity is the UNIQUE
    ///     candidate — the history entry then adopts that entry's full
    ///     identity (source / platform id / extra / stream path), i.e.
    ///     it is recognised back by the platform id the sibling entry
    ///     carries;
    /// (2) or no unique sibling exists but the entry's own Path is
    ///     still a companion stream URL — source / id are restored
    ///     from the URL's own query parameters.
    /// Genuine local entries (no online sibling, no stream URL) are
    /// left exactly as they are; ambiguous sibling sets never flip an
    /// entry to a sibling (the entry's own stream URL, when present,
    /// is the only fallback). Idempotent; returns how many entries
    /// were repaired. Afterwards the history is de-duplicated by
    /// identity (first occurrence wins), since a repair can land an
    /// entry on top of an existing one.
    ///
    /// Direct-play gate (final7, 主人 2026-12-02 令，final6 真机实锤）:
    /// the generic sibling backfill in (1) applies ONLY to entries
    /// whose identity is lost or self-contradictory, as decided by
    /// <see cref="HasLostOrContradictoryIdentity"/>:
    /// - source or platform id is missing while some online trace
    ///   remains (the other field, or a companion stream URL in Path);
    /// - the source fell back to "local" while an online id / stream
    ///   URL remains;
    /// - the (source, id) fields contradict the identity carried by
    ///   the entry's own companion stream URL.
    /// An entry carrying a complete, self-consistent online identity
    /// (a concrete Source + OnlineId, no loss / substitute marker —
    /// OriginAttributed / OriginRepaired / online PlayOrigin are
    /// already skipped above) is a DIRECT play record: the identity
    /// IS the row the owner clicked, and this pass must never rewrite
    /// it from a same-song sibling. In final6 a genuine QQ play of
    /// 《青花瓷》 (qq/0007LIOE…) was rewritten to kugou and merged
    /// away precisely because the history happened to hold a unique
    /// kugou sibling; an unmarked substitute-era residual and a fresh
    /// direct play are indistinguishable in the stored fields, so the
    /// gate errs on the side of never touching a complete identity —
    /// known stock cases are handled by attribution (RecordHistory)
    /// and the narrow targeted repair, not by this generic branch.
    ///
    /// Precedence &amp; pool discipline (final5, 主人 2026-12-02 令，
    /// final4 部署实测机理）:
    /// - ATTRIBUTION FIRST: PlayOrigin is the authoritative source for
    ///   a play's history attribution. An entry recorded through it
    ///   (<see cref="MusicTrackState.OriginAttributed"/>, set by
    ///   RecordHistory), or one that still carries an online
    ///   PlayOrigin itself, is NEVER rewritten by this repair and
    ///   never stamped with a substitute-pointing OriginRepaired —
    ///   in final4 the correctly attributed kugou record was flipped
    ///   back to the kuwo substitute by this very pass in the same
    ///   save cycle.
    /// - PERSISTENT POOL ONLY: candidates come from the play history
    ///   itself (the only persistent song list in the widget state;
    ///   我的歌单 is fetched live from the companion and never
    ///   persisted, and the current playlist is a transient queue —
    ///   point-and-play replaces it with whatever list was clicked,
    ///   search results included). The current queue / search results
    ///   must never serve as evidence: in final4 the unique "same
    ///   song" candidate in the transient search queue happened to be
    ///   a QQ row, and the stock 《青花瓷》 entry was rewritten to
    ///   qq/0007LIOE… on that basis alone. No unique persistent
    ///   candidate → leave the entry exactly as it is.
    /// - Candidates are resolved through AttributedEntry, so a
    ///   sibling that is itself a switch-source substitute counts as
    ///   its attributed (selected) entry, never as its substitute
    ///   identity.
    /// </summary>
    public static int RepairHistoryOrigins(MusicWidgetState widget)
    {
        // Persistent evidence pool: the play history itself. The
        // current playlist (a transient queue) is deliberately NOT
        // evidence — see the pool discipline note above.
        var pool = widget.PlayHistory;
        var repaired = 0;
        foreach (var entry in widget.PlayHistory)
        {
            // One-off targeted repair for the known-bad 《青花瓷》
            // stock entry (log-evidenced, see TryRepairKnownQingHuaCiOrigin).
            // Runs BEFORE the OriginRepaired skip on purpose, but is
            // itself gated ON OriginRepaired==true (final6): both
            // mis-recorded forms were already stamped by final4's
            // repair pass, so the gate leaves the stock repair fully
            // effective, while a skip-first order would leave the
            // wrong identity in place forever. A genuinely fresh play
            // of the kuwo/QQ row carries no such stamp and can never
            // be hit by this targeted rule. After it fires, the
            // entry's identity no longer matches the key, so it can
            // never oscillate either.
            if (TryRepairKnownQingHuaCiOrigin(entry))
            {
                repaired++;
                continue;
            }
            if (entry.OriginRepaired || entry.OriginAttributed
                || entry.PlayOrigin is { IsOnline: true })
            {
                // One-shot / attribution precedence: an entry already
                // repaired once is never re-judged (the substitute
                // still sitting in a list would otherwise qualify as
                // a "different identity" candidate and flip it back),
                // and an entry whose identity came from PlayOrigin
                // attribution is authoritative — repair must not
                // rewrite it to the substitute or stamp it.
                continue;
            }
            // Direct-play gate (final7): a complete, self-consistent
            // online identity is the clicked row itself — the generic
            // backfill must not rewrite it from a same-song sibling
            // (final6: a fresh qq play of 《青花瓷》 was flipped to
            // kugou because a unique kugou sibling sat in history).
            // Only lost / contradictory identities are eligible below.
            if (!HasLostOrContradictoryIdentity(entry, out var streamSource, out var streamId))
            {
                continue;
            }
            {
                // The identity a candidate must differ from: the
                // entry's fields when they form an online identity,
                // otherwise the identity its own stream URL carries
                // (the fields are lost, so the URL is what the entry
                // currently "says" — a sibling equal to it is no
                // repair at all).
                var hasStreamIdentity = streamSource.Length > 0;
                var candidateIdentities = new HashSet<string>(StringComparer.Ordinal);
                MusicTrackState? candidate = null;
                foreach (var sibling in pool)
                {
                    if (ReferenceEquals(sibling, entry))
                    {
                        continue;
                    }
                    // Resolve through attribution: a substitute
                    // sibling stands for the entry the owner selected.
                    var siblingIdentity = AttributedEntry(sibling);
                    if (!siblingIdentity.IsOnline
                        || !SameSongForRepair(siblingIdentity, entry)
                        || (string.Equals(siblingIdentity.Source, entry.Source, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(siblingIdentity.OnlineId, entry.OnlineId, StringComparison.Ordinal))
                        || (hasStreamIdentity
                            && string.Equals(siblingIdentity.Source, streamSource, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(siblingIdentity.OnlineId, streamId, StringComparison.Ordinal)))
                    {
                        continue;
                    }
                    if (candidateIdentities.Add(OnlineKey(siblingIdentity)))
                    {
                        candidate = siblingIdentity;
                    }
                }
                if (candidateIdentities.Count == 1 && candidate is not null)
                {
                    entry.Source = candidate.Source;
                    entry.OnlineId = candidate.OnlineId;
                    entry.Extra = candidate.Extra;
                    entry.Path = candidate.Path;
                    if (candidate.OnlineDurationSeconds > 0)
                    {
                        entry.OnlineDurationSeconds = candidate.OnlineDurationSeconds;
                    }
                    entry.PlayOrigin = null;
                    entry.OriginRepaired = true;
                    repaired++;
                }
                else if (hasStreamIdentity
                    && !(string.Equals(entry.Source, streamSource, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(entry.OnlineId, streamId, StringComparison.Ordinal)))
                {
                    // No unique sibling: the entry's own stream URL is
                    // the remaining hard evidence — restore the fields
                    // from it (lost fields, or fields contradicting
                    // the URL). Ambiguous sibling sets also land here:
                    // they never flip the entry to a sibling.
                    entry.Source = streamSource;
                    entry.OnlineId = streamId;
                    entry.OriginRepaired = true;
                    repaired++;
                }
            }
        }
        // De-duplicate by identity, first occurrence (most recent) wins.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        widget.PlayHistory.RemoveAll(entry => !seen.Add(HistoryIdentityKey(entry)));
        return repaired;
    }

    // ------------------------------------------------------------------
    // One-off targeted repair (final5, 主人 2026-12-02 定版口径：
    // 《青花瓷》能凭曲目 ID 认回酷狗就回填). This is a data repair
    // keyed on hard log evidence, NOT a general rule:
    // - music-play.log records the kugou row the owner actually
    //   selected: kugou / 37A8F50A9EC3B267C3CC6BEC633D9C4A
    //   (《青花瓷》, 周杰伦).
    // - The stock history entry was mis-recorded twice over: first as
    //   the switch-source substitute kuwo/324244 (final3 stock), then
    //   final4's queue-based repair rewrote it to qq/0007LIOE0B9ER7.
    // Key (ALL must hold, otherwise the entry is left untouched):
    //   OriginRepaired == true (one-shot gate, final6 — see below) AND
    //   Title (trimmed) == 《青花瓷》 AND Artist contains 周杰伦 AND
    //   current identity is (kuwo, 324244) or (qq, 0007LIOE0B9ER7 —
    //   the literal short form 0007LIOE from the owner's brief is
    //   accepted as the same key).
    // One-shot gate (final6, 独立复核员建议): both mis-recorded forms
    // were produced by earlier repair passes and already carry
    // OriginRepaired=true (final4 真机实证: the qq form in
    // widgets-before.json; the kuwo form was stamped by the same
    // pass). (kuwo,324244) and (qq,0007LIOE…) are also the REAL
    // platform identities of this song on kuwo/QQ, so without the
    // gate this "repair" would be a standing rule that rewrites any
    // future genuine kuwo/QQ play of 《青花瓷》 to kugou. A fresh
    // RecordHistory entry never carries OriginRepaired, so the gate
    // confines the rule to the stock entries it was written for.
    // On a hit the full identity is rewritten to the evidenced kugou
    // entry (source / id / extra / stream path rebuilt on the same
    // companion authority) and OriginRepaired stays stamped: the
    // repair is one-shot and cannot oscillate, because the rewritten
    // identity no longer matches the key.
    private const string QingHuaCiKugouId = "37A8F50A9EC3B267C3CC6BEC633D9C4A";

    private static bool TryRepairKnownQingHuaCiOrigin(MusicTrackState entry)
    {
        if (!entry.OriginRepaired)
        {
            return false;
        }
        if (!string.Equals((entry.Title ?? string.Empty).Trim(), "青花瓷", StringComparison.Ordinal)
            || !(entry.Artist ?? string.Empty).Contains("周杰伦", StringComparison.Ordinal))
        {
            return false;
        }
        var isKuwoMisrecord = string.Equals(entry.Source, "kuwo", StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.OnlineId, "324244", StringComparison.Ordinal);
        var isQqMisrecord = string.Equals(entry.Source, "qq", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(entry.OnlineId, "0007LIOE0B9ER7", StringComparison.Ordinal)
                || string.Equals(entry.OnlineId, "0007LIOE", StringComparison.Ordinal));
        if (!isKuwoMisrecord && !isQqMisrecord)
        {
            return false;
        }
        entry.Source = "kugou";
        entry.OnlineId = QingHuaCiKugouId;
        entry.Extra = "{\"file_hash\":\"" + QingHuaCiKugouId + "\"}";
        if (Uri.TryCreate(entry.Path, UriKind.Absolute, out var streamUri)
            && entry.Path.Contains("/music/", StringComparison.OrdinalIgnoreCase))
        {
            entry.Path = $"{streamUri.Scheme}://{streamUri.Authority}/music/download"
                + $"?id={QingHuaCiKugouId}&source=kugou"
                + $"&name={Uri.EscapeDataString(entry.Title)}"
                + $"&artist={Uri.EscapeDataString(entry.Artist ?? string.Empty)}&stream=1";
        }
        entry.PlayOrigin = null;
        entry.OriginRepaired = true;
        return true;
    }

    /// <summary>
    /// The final7 eligibility gate for the generic origin backfill:
    /// true only when the entry's recorded identity is LOST or
    /// SELF-CONTRADICTORY — never for a complete direct-play record.
    /// Lost means some online trace remains but the identity fields do
    /// not form a concrete online identity: Source or OnlineId is
    /// missing while the other field (or a companion stream URL in
    /// Path) survives, or Source fell back to "local" while an online
    /// id / stream URL survives. Contradictory means the entry IS
    /// online but its (Source, OnlineId) disagrees with the identity
    /// its own companion stream URL carries. A genuine local entry
    /// (no source, no id, a plain file path) has no online trace and
    /// is NOT lost — it returns false here and is never backfilled.
    /// The stream identity parsed from Path (when present) is handed
    /// back through the out parameters for the caller's fallback.
    /// </summary>
    private static bool HasLostOrContradictoryIdentity(
        MusicTrackState entry, out string streamSource, out string streamId)
    {
        var hasStreamIdentity = TryParseCompanionStreamIdentity(
            entry.Path, out streamSource, out streamId);
        if (entry.IsOnline && !MusicOnlineRules.IsLocalSource(entry.Source))
        {
            // Complete online identity: lost only in the contradictory
            // form — its own stream URL names a different identity.
            return hasStreamIdentity
                && !(string.Equals(entry.Source, streamSource, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(entry.OnlineId, streamId, StringComparison.Ordinal));
        }
        // Not a concrete online identity (a field is missing, or the
        // source fell back to "local"): lost only when an online
        // trace remains — the surviving field or the stream URL. A
        // genuine local entry has neither and stays untouched.
        return hasStreamIdentity
            || !string.IsNullOrWhiteSpace(entry.Source)
            || !string.IsNullOrWhiteSpace(entry.OnlineId);
    }

    private static string HistoryIdentityKey(MusicTrackState entry) =>
        entry.IsOnline ? "online\u001f" + OnlineKey(entry) : "local\u001f" + entry.Path;

    /// <summary>
    /// Reads (source, id) back out of a companion stream URL
    /// (…/music/download?id=…&amp;source=…&amp;…) — the URL an online
    /// entry's Path is built from, so an entry that lost its Source /
    /// OnlineId fields still carries its identity in its Path.
    /// </summary>
    private static bool TryParseCompanionStreamIdentity(
        string? path, out string source, out string id)
    {
        source = string.Empty;
        id = string.Empty;
        if (string.IsNullOrWhiteSpace(path)
            || !path.Contains("/music/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var queryIndex = path.IndexOf('?');
        if (queryIndex < 0)
        {
            return false;
        }
        foreach (var pair in path[(queryIndex + 1)..].Split('&'))
        {
            var equals = pair.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }
            var key = pair[..equals];
            var value = Uri.UnescapeDataString(pair[(equals + 1)..]);
            if (string.Equals(key, "source", StringComparison.OrdinalIgnoreCase))
            {
                source = value;
            }
            else if (string.Equals(key, "id", StringComparison.OrdinalIgnoreCase))
            {
                id = value;
            }
        }
        return source.Length > 0 && id.Length > 0
            && MusicOnlineRules.IsKnownSource(source)
            && !MusicOnlineRules.IsLocalSource(source);
    }

    /// <summary>
    /// Replaces the playlist entry identified by (source, online id)
    /// with <paramref name="replacement"/> IN PLACE, preserving its
    /// position, and returns its index. The switch-source chain uses
    /// this: the replacement is the same song from another source, so
    /// it must inherit the failed entry's queue slot — appending it at
    /// the end (the old AddOnlineTrack behaviour) stranded sequential
    /// advance at the playlist end. Returns -1 (playlist untouched)
    /// when the entry is gone or the replacement is not online.
    /// </summary>
    public static int ReplaceOnlineTrack(
        MusicWidgetState widget,
        string source,
        string onlineId,
        MusicTrackState replacement)
    {
        if (!replacement.IsOnline)
        {
            return -1;
        }
        for (var i = 0; i < widget.Playlist.Count; i++)
        {
            var existing = widget.Playlist[i];
            if (existing.IsOnline
                && string.Equals(existing.Source, source, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.OnlineId, onlineId, StringComparison.Ordinal))
            {
                widget.Playlist[i] = replacement;
                return i;
            }
        }
        return -1;
    }

    public static void CommitTitle(
        MusicWidgetState widget,
        string? rawTitle,
        IEnumerable<string>? otherTitles = null)
    {
        widget.Title = WidgetTitleRules.CommitUniqueTitle(
            rawTitle,
            EditableWidgetTitleKind.Music,
            otherTitles);
    }

    /// <summary>
    /// Builds a playlist entry from a file path. Title/artist come from the
    /// common "Artist - Title.ext" naming when present; otherwise the whole
    /// file name (without extension) is the title and the artist is empty.
    /// </summary>
    public static MusicTrackState CreateTrack(string path)
    {
        // Split the file name off by hand: playlist paths are Windows paths,
        // and Path.GetFileNameWithoutExtension does not treat '\\' as a
        // separator on non-Windows hosts (tests, tooling).
        var fileName = path.Trim();
        var separatorIndex = fileName.LastIndexOfAny(['\\', '/']);
        if (separatorIndex >= 0)
        {
            fileName = fileName[(separatorIndex + 1)..];
        }
        var dotIndex = fileName.LastIndexOf('.');
        var name = dotIndex > 0 ? fileName[..dotIndex] : fileName;
        var separator = name.IndexOf(" - ", StringComparison.Ordinal);
        return separator > 0 && separator + 3 < name.Length
            ? new MusicTrackState
            {
                Path = path,
                Artist = name[..separator].Trim(),
                Title = name[(separator + 3)..].Trim()
            }
            : new MusicTrackState { Path = path, Title = name.Trim() };
    }

    /// <summary>
    /// Appends the supported, not-already-listed paths to the playlist and
    /// returns how many were added. Comparison is by full path, ignoring
    /// case (Windows file system semantics). Existing order is preserved;
    /// new tracks keep the order they were handed in (callers sort folder
    /// scans themselves).
    /// </summary>
    public static int AddTracks(MusicWidgetState widget, IEnumerable<string> paths)
    {
        var known = new HashSet<string>(
            widget.Playlist.Select(track => track.Path), StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var path in paths)
        {
            if (!IsSupportedAudioFile(path) || !known.Add(path.Trim()))
            {
                continue;
            }
            widget.Playlist.Add(CreateTrack(path.Trim()));
            added++;
        }
        if (widget.CurrentTrackIndex < 0 && widget.Playlist.Count > 0)
        {
            widget.CurrentTrackIndex = 0;
        }
        ClampCurrentIndex(widget);
        return added;
    }

    /// <summary>Removes one entry; the current index follows the playing track.</summary>
    public static void RemoveTrackAt(MusicWidgetState widget, int index)
    {
        if (index < 0 || index >= widget.Playlist.Count)
        {
            return;
        }
        widget.Playlist.RemoveAt(index);
        if (widget.Playlist.Count == 0)
        {
            widget.CurrentTrackIndex = -1;
        }
        else if (index < widget.CurrentTrackIndex)
        {
            widget.CurrentTrackIndex--;
        }
        ClampCurrentIndex(widget);
    }

    public static void ClampCurrentIndex(MusicWidgetState widget)
    {
        widget.CurrentTrackIndex = widget.Playlist.Count == 0
            ? -1
            : Math.Clamp(widget.CurrentTrackIndex, 0, widget.Playlist.Count - 1);
    }

    /// <summary>
    /// The index to play when the current track ends (auto-advance) or the
    /// owner presses 下一首. Sequential stops at the end of the list (-1)
    /// only for auto-advance; a manual next wraps to the first track.
    /// RepeatAll wraps to the first track for auto-advance too — the list
    /// loops. RepeatOne stays. Shuffle picks a random other track through
    /// the injected picker (upper bound exclusive), so tests stay
    /// deterministic. Every mode only ever walks <see cref="MusicWidgetState.Playlist"/> —
    /// the list the owner opened — never anything outside it.
    /// </summary>
    public static int NextIndex(
        MusicWidgetState widget,
        bool autoAdvance,
        Func<int, int>? randomBelow = null)
    {
        var count = widget.Playlist.Count;
        if (count == 0)
        {
            return -1;
        }
        var current = Math.Clamp(widget.CurrentTrackIndex, 0, count - 1);
        switch (widget.PlayMode)
        {
            case MusicPlayMode.RepeatOne:
                return current;
            case MusicPlayMode.RepeatAll:
                return current + 1 < count ? current + 1 : 0;
            case MusicPlayMode.Shuffle:
                if (count == 1)
                {
                    return current;
                }
                var pick = (randomBelow ?? Random.Shared.Next)(count - 1);
                return pick >= current ? pick + 1 : pick;
            default:
                if (current + 1 < count)
                {
                    return current + 1;
                }
                return autoAdvance ? -1 : 0;
        }
    }

    /// <summary>The index for 上一首: sequential steps back and wraps; other modes step back too.</summary>
    public static int PreviousIndex(MusicWidgetState widget)
    {
        var count = widget.Playlist.Count;
        if (count == 0)
        {
            return -1;
        }
        var current = Math.Clamp(widget.CurrentTrackIndex, 0, count - 1);
        return current - 1 >= 0 ? current - 1 : count - 1;
    }

    /// <summary>The play mode after <paramref name="mode"/> in the card's cycle button.</summary>
    public static MusicPlayMode NextMode(MusicPlayMode mode) => mode switch
    {
        MusicPlayMode.Sequential => MusicPlayMode.RepeatAll,
        MusicPlayMode.RepeatAll => MusicPlayMode.RepeatOne,
        MusicPlayMode.RepeatOne => MusicPlayMode.Shuffle,
        _ => MusicPlayMode.Sequential
    };

    public static string PlayModeLabel(MusicPlayMode mode) => mode switch
    {
        MusicPlayMode.RepeatAll => "列表循环",
        MusicPlayMode.RepeatOne => "单曲循环",
        MusicPlayMode.Shuffle => "随机播放",
        _ => "顺序播放"
    };

    /// <summary>Playback position text for the card face: m:ss / m:ss.</summary>
    public static string FormatTime(TimeSpan value) =>
        $"{(int)value.TotalMinutes}:{value.Seconds:D2}";

    /// <summary>
    /// Schema v86: installs that predate the music card gain exactly one,
    /// empty playlist, volume at the default, sequential mode. Returns how
    /// many cards were added. Idempotent — re-running changes nothing.
    /// </summary>
    public static int EnsureDefaultCard(AppState state)
    {
        if (state.MusicWidgets.Count > 0)
        {
            return 0;
        }
        state.MusicWidgets.Add(CreateDefaultWidget());
        return 1;
    }
}
