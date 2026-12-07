using System.Globalization;
using System.Text.Json;

namespace BingLan.Core.TopBar;

/// <summary>
/// Builds documented HTTPS requests and parses JSON responses for the public LRCLIB lyrics API
/// (<c>https://lrclib.net</c>). Never emits plaintext HTTP or undocumented third-party endpoints.
/// </summary>
public static class LrclibResponseParser
{
    public const string BaseOrigin = "https://lrclib.net";

    private static readonly char[] ArtistSeparators = ['/', '、', '&', ',', ';', '，', '；'];

    /// <summary>
    /// Builds the documented <c>GET /api/get</c> HTTPS URI, or returns <c>null</c> when required
    /// track or artist metadata is missing.
    /// </summary>
    public static Uri? BuildGetUri(string? title, string? artist, string? album, TimeSpan duration)
    {
        var cleanTitle = LyricTitleRules.CleanTitle(title);
        var cleanArtist = LyricTitleRules.CleanArtist(artist);
        if (cleanTitle.Length == 0 || cleanArtist.Length == 0)
        {
            return null;
        }

        var query = $"track_name={EscapeQueryValue(cleanTitle)}&artist_name={EscapeQueryValue(cleanArtist)}";
        var cleanAlbum = album?.Trim();
        if (!string.IsNullOrEmpty(cleanAlbum))
        {
            var escapedAlbum = EscapeQueryValue(cleanAlbum);
            if (escapedAlbum.Length > 0)
            {
                query += $"&album_name={escapedAlbum}";
            }
        }

        var seconds = (int)Math.Round(duration.TotalSeconds);
        if (seconds > 0)
        {
            query += $"&duration={seconds.ToString(CultureInfo.InvariantCulture)}";
        }

        return new Uri($"{BaseOrigin}/api/get?{query}", UriKind.Absolute);
    }

    /// <summary>
    /// Builds the documented <c>GET /api/search</c> HTTPS URI, or returns <c>null</c> when both
    /// title and artist are empty.
    /// </summary>
    public static Uri? BuildSearchUri(string? title, string? artist)
    {
        var cleanTitle = LyricTitleRules.CleanTitle(title);
        var cleanArtist = LyricTitleRules.CleanArtist(artist);
        if (cleanTitle.Length == 0 && cleanArtist.Length == 0)
        {
            return null;
        }

        if (cleanTitle.Length > 0 && cleanArtist.Length > 0)
        {
            var query = $"track_name={EscapeQueryValue(cleanTitle)}&artist_name={EscapeQueryValue(cleanArtist)}";
            return new Uri($"{BaseOrigin}/api/search?{query}", UriKind.Absolute);
        }

        var keyword = LyricTitleRules.BuildSearchQuery(title, artist);
        var escapedKeyword = EscapeQueryValue(keyword);
        return escapedKeyword.Length == 0
            ? null
            : new Uri($"{BaseOrigin}/api/search?q={escapedKeyword}", UriKind.Absolute);
    }

    private static string EscapeQueryValue(string value)
    {
        var sanitized = StripUnpairedSurrogates(value);
        return sanitized.Length == 0 ? string.Empty : Uri.EscapeDataString(sanitized);
    }

    private static string StripUnpairedSurrogates(string value)
    {
        var hasUnpaired = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    i++;
                }
                else
                {
                    hasUnpaired = true;
                    break;
                }
            }
            else if (char.IsLowSurrogate(value[i]))
            {
                hasUnpaired = true;
                break;
            }
        }

        if (!hasUnpaired)
        {
            return value;
        }

        var buffer = new char[value.Length];
        var written = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    buffer[written++] = ch;
                    buffer[written++] = value[++i];
                }
            }
            else if (!char.IsLowSurrogate(ch))
            {
                buffer[written++] = ch;
            }
        }

        return new string(buffer, 0, written);
    }

    /// <summary>Parses a single LRCLIB <c>/api/get</c> JSON object into a validated <see cref="LyricDocument"/>.</summary>
    public static LyricDocument ParseSingleResponse(string? json, TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return LyricDocument.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return LyricDocument.Empty;
            }

            return ExtractUsableDocument(doc.RootElement, duration);
        }
        catch (JsonException)
        {
            return LyricDocument.Empty;
        }
    }

    /// <summary>
    /// Parses an LRCLIB <c>/api/search</c> JSON array, ranks synced candidates by track/artist/album/duration fit,
    /// and returns the highest-ranked usable <see cref="LyricDocument"/>.
    /// </summary>
    public static LyricDocument ParseSearchResponse(
        string? json,
        string? title,
        string? artist,
        string? album,
        TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return LyricDocument.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return LyricDocument.Empty;
            }

            var wantedTitle = LyricTitleRules.NormalizeForCompare(LyricTitleRules.CleanTitle(title));
            var wantedArtist = LyricTitleRules.NormalizeForCompare(LyricTitleRules.CleanArtist(artist));
            var wantedAlbum = LyricTitleRules.NormalizeForCompare(album);
            var preferLive = IsLiveTag(title);

            var ranked = new List<(int Score, LyricDocument Document)>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var candidateDoc = ExtractUsableDocument(entry, duration);
                if (!candidateDoc.HasLines)
                {
                    continue;
                }

                var score = ScoreCandidate(entry, wantedTitle, wantedArtist, wantedAlbum, duration, preferLive);
                if (score <= 0)
                {
                    continue;
                }

                ranked.Add((score, candidateDoc));
            }

            if (ranked.Count == 0)
            {
                return LyricDocument.Empty;
            }

            ranked.Sort(static (left, right) => right.Score.CompareTo(left.Score));
            return ranked[0].Document;
        }
        catch (JsonException)
        {
            return LyricDocument.Empty;
        }
    }

    private static LyricDocument ExtractUsableDocument(JsonElement element, TimeSpan duration)
    {
        if (element.TryGetProperty("instrumental", out var instrumental)
            && instrumental.ValueKind == JsonValueKind.True)
        {
            return LyricDocument.Empty;
        }

        if (!element.TryGetProperty("syncedLyrics", out var synced)
            || synced.ValueKind != JsonValueKind.String)
        {
            return LyricDocument.Empty;
        }

        var parsed = LyricParserRules.Parse(synced.GetString());
        if (!parsed.HasLines
            || LyricParserRules.IsPlaceholder(parsed)
            || !LyricTimelineRules.IsPlausibleForDuration(parsed.Lines, duration))
        {
            return LyricDocument.Empty;
        }

        return parsed;
    }

    private static int ScoreCandidate(
        JsonElement entry,
        string wantedTitle,
        string wantedArtist,
        string wantedAlbum,
        TimeSpan duration,
        bool preferLive)
    {
        var rawName = ReadStringProperty(entry, "trackName");
        if (rawName.Length == 0)
        {
            rawName = ReadStringProperty(entry, "name");
        }
        var rawArtist = ReadStringProperty(entry, "artistName");
        var rawAlbum = ReadStringProperty(entry, "albumName");

        var candidateTitle = LyricTitleRules.NormalizeForCompare(LyricTitleRules.CleanTitle(rawName));
        if (candidateTitle.Length == 0)
        {
            candidateTitle = LyricTitleRules.NormalizeForCompare(rawName);
        }

        var score = 0;
        if (wantedTitle.Length > 0)
        {
            if (candidateTitle == wantedTitle)
            {
                score += 100;
            }
            else if (candidateTitle.Length > 0
                && (candidateTitle.Contains(wantedTitle, StringComparison.Ordinal)
                    || wantedTitle.Contains(candidateTitle, StringComparison.Ordinal)))
            {
                score += 45;
            }
            else
            {
                return 0;
            }
        }
        else
        {
            score += 20;
        }

        if (wantedArtist.Length > 0 && rawArtist.Length > 0)
        {
            var candidateArtist = LyricTitleRules.NormalizeForCompare(rawArtist);
            var artistScore = 0;
            foreach (var part in wantedArtist.Split(ArtistSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (candidateArtist == part)
                {
                    artistScore = Math.Max(artistScore, 50);
                }
                else if (candidateArtist.Contains(part, StringComparison.Ordinal)
                    || part.Contains(candidateArtist, StringComparison.Ordinal))
                {
                    artistScore = Math.Max(artistScore, 30);
                }
            }

            score += artistScore;
        }

        if (wantedAlbum.Length > 0 && rawAlbum.Length > 0)
        {
            var candidateAlbum = LyricTitleRules.NormalizeForCompare(rawAlbum);
            if (candidateAlbum == wantedAlbum)
            {
                score += 20;
            }
            else if (candidateAlbum.Contains(wantedAlbum, StringComparison.Ordinal)
                || wantedAlbum.Contains(candidateAlbum, StringComparison.Ordinal))
            {
                score += 10;
            }
        }

        if (duration > TimeSpan.Zero
            && entry.TryGetProperty("duration", out var durationElement)
            && durationElement.ValueKind == JsonValueKind.Number
            && durationElement.TryGetDouble(out var candidateSeconds)
            && candidateSeconds > 0d)
        {
            var diffSeconds = Math.Abs(candidateSeconds - duration.TotalSeconds);
            if (diffSeconds <= 3d)
            {
                score += 50;
            }
            else if (diffSeconds <= 15d)
            {
                score += 15;
            }
            else if (diffSeconds > 60d)
            {
                score -= 40;
            }
        }

        var candidateIsLive = IsLiveTag(rawName) || IsLiveTag(rawAlbum);
        if (preferLive && candidateIsLive)
        {
            score += 25;
        }
        else if (!preferLive && candidateIsLive)
        {
            score -= 25;
        }

        return score;
    }

    private static string ReadStringProperty(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;

    private static bool IsLiveTag(string? text) =>
        !string.IsNullOrEmpty(text)
        && (text.Contains("live", StringComparison.OrdinalIgnoreCase)
            || text.Contains("现场", StringComparison.Ordinal)
            || text.Contains("演唱会", StringComparison.Ordinal));
}
