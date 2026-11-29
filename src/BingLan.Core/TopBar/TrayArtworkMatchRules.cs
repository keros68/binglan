namespace BingLan.Core.TopBar;

public static class TrayArtworkMatchRules
{
    private static readonly string[] SegmentSeparators =
    [
        " - ", " – ", " — ", ": ", "：", " | ", " · ", " (", "（", " [", "【"
    ];

    public static string Normalize(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string FirstLine(string value) =>
        value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    public static string Compact(string value) =>
        new(value.Where(char.IsLetterOrDigit).ToArray());

    public static string Product(string application) =>
        application.Equals("WeChat", StringComparison.OrdinalIgnoreCase)
        || application.Equals("Weixin", StringComparison.OrdinalIgnoreCase)
            ? "weixin"
            : application;

    public static string LeadingSegment(string firstLine)
    {
        if (firstLine.Length == 0) return "";
        var cut = firstLine.Length;
        foreach (var separator in SegmentSeparators)
        {
            var index = firstLine.IndexOf(separator, StringComparison.Ordinal);
            if (index > 0 && index < cut) cut = index;
        }
        return firstLine[..cut].Trim();
    }

    public static bool HasLabelPrefix(string current, string label) =>
        label.Length >= 2 && current.Length > label.Length
        && current.StartsWith(label, StringComparison.OrdinalIgnoreCase)
        && IsLabelBoundary(current[label.Length]);

    public static int MatchLabel(
        string currentFull,
        string currentFirstLine,
        string registeredTooltip,
        string registeredFirstLine,
        string applicationName,
        string? productName = null,
        string? fileDescription = null)
    {
        if (registeredTooltip.Length > 0 && currentFull.Equals(registeredTooltip, StringComparison.OrdinalIgnoreCase))
            return 5;

        if (registeredFirstLine.Length >= 2 && currentFirstLine.Equals(registeredFirstLine, StringComparison.OrdinalIgnoreCase))
            return 4;

        // Shell tooltips may be truncated at the native tooltip capacity.
        var shorter = currentFull.Length < registeredTooltip.Length ? currentFull : registeredTooltip;
        var longer = currentFull.Length < registeredTooltip.Length ? registeredTooltip : currentFull;
        if (shorter.Length >= 120 && longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase))
            return 3;

        if (registeredFirstLine.Length >= 2)
        {
            if (HasLabelPrefix(currentFirstLine, registeredFirstLine)
                || HasLabelPrefix(registeredFirstLine, currentFirstLine))
                return 3;

            var currentLead = LeadingSegment(currentFirstLine);
            var registeredLead = LeadingSegment(registeredFirstLine);
            if (currentLead.Length >= 2 && registeredLead.Length >= 2
                && currentLead.Equals(registeredLead, StringComparison.OrdinalIgnoreCase))
                return 3;
        }

        if (MatchesMetadata(currentFirstLine, productName) || MatchesMetadata(currentFirstLine, fileDescription))
            return 2;

        if (applicationName.Length < 2) return 0;
        if (Product(applicationName) == "weixin" && currentFirstLine is "微信" or "Weixin" or "WeChat")
            return 1;

        var application = Compact(applicationName);
        if (application.Length < 2) return 0;
        var matched = 0;
        for (var index = 0; index < currentFirstLine.Length; index++)
        {
            if (!char.IsLetterOrDigit(currentFirstLine[index])) continue;
            if (char.ToUpperInvariant(currentFirstLine[index]) != char.ToUpperInvariant(application[matched++])) return 0;
            if (matched != application.Length) continue;
            return index + 1 == currentFirstLine.Length || !char.IsLetterOrDigit(currentFirstLine[index + 1]) ? 1 : 0;
        }
        return 0;
    }

    private static bool MatchesMetadata(string currentFirstLine, string? rawMetadata)
    {
        if (string.IsNullOrWhiteSpace(rawMetadata)) return false;
        var metadata = Normalize(FirstLine(rawMetadata));
        if (metadata.Length < 2) return false;
        if (currentFirstLine.Equals(metadata, StringComparison.OrdinalIgnoreCase)) return true;
        if (HasLabelPrefix(currentFirstLine, metadata) || HasLabelPrefix(metadata, currentFirstLine)) return true;

        var currentLead = LeadingSegment(currentFirstLine);
        var metadataLead = LeadingSegment(metadata);
        return currentLead.Length >= 2 && metadataLead.Length >= 2
            && currentLead.Equals(metadataLead, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLabelBoundary(char ch) =>
        char.IsWhiteSpace(ch) || ch is ':' or '：' or '-' or '–' or '—' or '|' or '·' or '(' or '（' or '[' or '【' or '/';
}
