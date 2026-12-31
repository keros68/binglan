using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace BingLan.Core.TopBar;

/// <summary>Bounded, session-only application choices. Query text is never retained or persisted.</summary>
public sealed class SearchChoiceHistory
{
    public const int Capacity = 128;
    private const int MaxQueryLength = 128;
    private const int KeyLength = SHA256.HashSizeInBytes * 2;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _choices = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public string? PreferredPath(string query)
    {
        lock (_gate)
        {
            if (_choices.Count == 0) return null;
            Span<char> key = stackalloc char[KeyLength];
            return TryWriteKey(query, key)
                && _choices.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var path) ? path : null;
        }
    }

    /// <summary>Call only after the application was successfully launched.</summary>
    public void Record(string query, TopBarSearchCandidate candidate)
    {
        if (candidate.Kind != TopBarSearchItemKind.App || string.IsNullOrWhiteSpace(candidate.Path)) return;
        Span<char> buffer = stackalloc char[KeyLength];
        if (!TryWriteKey(query, buffer)) return;
        var key = new string(buffer);
        lock (_gate)
        {
            if (!_choices.ContainsKey(key))
            {
                if (_choices.Count == Capacity) _choices.Remove(_order.Dequeue());
                _order.Enqueue(key);
            }
            _choices[key] = candidate.Path;
        }
    }

    // This is a per-keystroke lookup. Only recording a choice needs a retained key.
    private static bool TryWriteKey(string query, Span<char> key)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > MaxQueryLength) return false;
        Span<char> text = stackalloc char[MaxQueryLength];
        var length = query.AsSpan().Trim().ToLowerInvariant(text);
        var used = 0;
        foreach (var c in text[..length])
        {
            if (!char.IsWhiteSpace(c)) text[used++] = c;
            else if (used > 0 && text[used - 1] != ' ') text[used++] = ' ';
        }
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(MemoryMarshal.AsBytes(text[..used]), digest);
        return Convert.TryToHexString(digest, key, out _);
    }
}
