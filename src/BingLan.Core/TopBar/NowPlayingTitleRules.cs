using System.Text.RegularExpressions;

namespace BingLan.Core.TopBar;

/// <summary>Formats track metadata reported by SMTC players for the now-playing module.</summary>
public static partial class NowPlayingTitleRules
{
    /// <summary>
    /// The label shown in the top bar: <c>歌手 - 歌名</c> when both are present, or just the title
    /// when the artist is absent or already embedded.
    /// </summary>
    public static string Format(string? artist, string? title)
    {
        var cleanTitle = CollapseSingleLine(title);
        var cleanArtist = CollapseSingleLine(artist);
        if (cleanTitle.Length == 0)
        {
            return cleanArtist;
        }

        if (cleanArtist.Length == 0)
        {
            return cleanTitle;
        }

        if (cleanTitle.StartsWith($"{cleanArtist} -", StringComparison.OrdinalIgnoreCase)
            || cleanTitle.StartsWith($"{cleanArtist}-", StringComparison.OrdinalIgnoreCase)
            || cleanTitle.EndsWith($"- {cleanArtist}", StringComparison.OrdinalIgnoreCase))
        {
            return cleanTitle;
        }

        return $"{cleanArtist} - {cleanTitle}";
    }

    private static string CollapseSingleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return WhitespacePattern().Replace(value.Replace('\r', ' ').Replace('\n', ' '), " ").Trim();
    }

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();
}
