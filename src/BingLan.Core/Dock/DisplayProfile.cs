using System.Security.Cryptography;
using System.Text;
using BingLan.Core.Models;

namespace BingLan.Core.Dock;

public sealed record LayoutScreen(string Id, PixelRect Bounds, PixelRect WorkingArea, uint Dpi, bool IsPrimary);

/// <summary>A machine-local display environment with identities separated from its live geometry.</summary>
public sealed class DisplayProfile
{
    public IReadOnlyList<LayoutScreen> Screens { get; }
    public bool Remote { get; }
    public bool Independent { get; }
    public bool HasReliableIdentity { get; }
    public string GeometryKey { get; }
    public string Key { get; }
    public string LayoutKey { get; }

    public DisplayProfile(IEnumerable<LayoutScreen> screens, bool independent, bool remote)
    {
        ArgumentNullException.ThrowIfNull(screens);
        Independent = independent;
        Remote = remote;
        var ordered = screens
            .Where(screen => screen.Bounds.HasArea)
            .OrderBy(screen => screen.Bounds.Left)
            .ThenBy(screen => screen.Bounds.Top)
            .ThenBy(screen => screen.Bounds.Right)
            .ThenBy(screen => screen.Bounds.Bottom)
            .ThenBy(screen => screen.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var normalizedIds = ordered.Select(screen => NormalizeId(screen.Id)).ToArray();
        var identityCounts = normalizedIds
            .Where(id => id.Length > 0)
            .GroupBy(id => id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        HasReliableIdentity = !remote && ordered.Length > 0
            && normalizedIds.All(id => id.Length > 0 && identityCounts[id] == 1);

        Screens = Array.AsReadOnly(ordered.Select((screen, index) => screen with
        {
            Id = remote ? $"remote:{index}"
                : normalizedIds[index].Length > 0 && identityCounts[normalizedIds[index]] == 1
                    ? Hash(normalizedIds[index])
                    : $"unknown:{index}"
        }).ToArray());

        GeometryKey = DisplayLayoutRules.Key(Screens.Select(screen => (screen.Bounds, screen.Dpi)));
        if (Screens.Count == 0)
        {
            Key = LayoutKey = string.Empty;
            return;
        }

        string Signature(IEnumerable<LayoutScreen> sequence) =>
            string.Join(';', sequence.Select(screen => $"{screen.Id}:{(screen.IsPrimary ? 1 : 0)}"));
        var identitySignature = Signature(Screens.OrderBy(screen => screen.Id, StringComparer.Ordinal));
        var identityScope = remote ? "remote" : HasReliableIdentity ? "physical" : "unknown";
        var session = remote ? "remote" : HasReliableIdentity ? "local" : "unknown";
        Key = $"{(independent ? "independent" : "shared")}:{session}:{Hash(identityScope + ";" + identitySignature)}";
        LayoutKey = $"{Key}|{Hash(Signature(Screens))}/{GeometryKey}";
    }

    public LayoutScreen? FindPhysicalScreen(string monitorKey)
    {
        var id = Hash(NormalizeId(monitorKey));
        return Screens.FirstOrDefault(screen => screen.Id == id);
    }

    public LayoutScreen? FindScreen(PixelRect bounds)
    {
        if (!bounds.HasArea)
        {
            return null;
        }
        LayoutScreen? best = null;
        long greatestArea = 0;
        foreach (var screen in Screens)
        {
            var width = Math.Max(0L, (long)Math.Min(bounds.Right, screen.Bounds.Right) - Math.Max(bounds.Left, screen.Bounds.Left));
            var height = Math.Max(0L, (long)Math.Min(bounds.Bottom, screen.Bounds.Bottom) - Math.Max(bounds.Top, screen.Bounds.Top));
            var area = width * height;
            if (area > greatestArea)
            {
                best = screen;
                greatestArea = area;
            }
        }
        return best;
    }

    public PixelRect? Project(
        string? screenId, PixelRect bounds, PixelRect workArea, uint dpi, string? requiredScreenId = null)
    {
        if (!bounds.HasArea || !workArea.HasArea)
        {
            return null;
        }
        var target = requiredScreenId is not null
            ? Screens.FirstOrDefault(screen => screen.Id == requiredScreenId)
            : Screens.FirstOrDefault(screen => screen.Id == screenId)
                ?? Screens.FirstOrDefault(screen => screen.IsPrimary)
                ?? Screens.FirstOrDefault();
        return target is { WorkingArea.HasArea: true }
            ? ScreenProfileAccessor.ProjectBetweenWorkAreas(bounds, workArea, dpi, target.WorkingArea, target.Dpi)
            : null;
    }

    private static string NormalizeId(string? id) => id?.Trim().ToUpperInvariant() ?? string.Empty;

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));
}
