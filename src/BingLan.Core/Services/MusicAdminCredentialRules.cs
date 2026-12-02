namespace BingLan.Core.Services;

/// <summary>
/// Pure rules for the music companion's INTERNAL admin credential
/// (P3 补项一「一键直开登录」). The companion's config routes sit
/// behind a local admin account — an upstream hard requirement — so
/// BingLan owns one credential itself: a fixed username plus a long
/// random password, sealed with DPAPI by the App-side store and only
/// ever passed through the setup/login form posts. It never reaches
/// the UI, logs, AppState or diagnostics. These functions are pure
/// string/byte work so the shapes are smoke-testable; generation and
/// storage live in the App layer.
/// </summary>
public static class MusicAdminCredentialRules
{
    /// <summary>The fixed internal username of the companion admin account.</summary>
    public const string InternalUsername = "binglan";

    /// <summary>Length of a generated password (the design floor is 24; we take 32).</summary>
    public const int PasswordLength = 32;

    /// <summary>Minimum length a stored password must have to count as valid.</summary>
    public const int MinimumPasswordLength = 24;

    /// <summary>
    /// The 56 characters a generated password may use — the visually
    /// ambiguous ones (0/O/1/l/I) are excluded so a human reading the
    /// sealed value back in an emergency never misreads it.
    /// </summary>
    public const string PasswordAlphabet =
        "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>
    /// Deterministic byte → password mapping with rejection sampling:
    /// only bytes below 224 (= 56 × 4, the largest multiple of the
    /// alphabet size that fits a byte) are accepted, each mapping to
    /// <c>PasswordAlphabet[b % 56]</c> so every character is equally
    /// likely. Returns null when the span yields fewer than
    /// <see cref="PasswordLength"/> accepted bytes — the caller draws
    /// fresh random bytes and retries.
    /// </summary>
    public static string? PasswordFromBytes(ReadOnlySpan<byte> randomBytes)
    {
        Span<char> chars = stackalloc char[PasswordLength];
        var count = 0;
        foreach (var b in randomBytes)
        {
            if (b >= 224)
            {
                continue;
            }
            chars[count++] = PasswordAlphabet[b % PasswordAlphabet.Length];
            if (count == PasswordLength)
            {
                return new string(chars);
            }
        }
        return null;
    }

    /// <summary>
    /// A password counts as valid when it is at least
    /// <see cref="MinimumPasswordLength"/> long and uses only
    /// <see cref="PasswordAlphabet"/> characters — anything else in the
    /// sealed file means the file is not one of ours (or is damaged).
    /// </summary>
    public static bool IsValidPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinimumPasswordLength)
        {
            return false;
        }
        foreach (var c in password)
        {
            if (!PasswordAlphabet.Contains(c))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// The sealed payload: username and password on two lines. The
    /// password alphabet contains no newline, so the format is
    /// unambiguous.
    /// </summary>
    public static string Serialize(string username, string password) =>
        username + "\n" + password;

    /// <summary>
    /// Parses a sealed payload back. Exactly two lines, a non-empty
    /// username and a password that passes <see cref="IsValidPassword"/>;
    /// anything else is rejected (never throws).
    /// </summary>
    public static bool TryParse(string? payload, out string username, out string password)
    {
        username = string.Empty;
        password = string.Empty;
        if (string.IsNullOrEmpty(payload))
        {
            return false;
        }
        var lines = payload.Split('\n');
        if (lines.Length != 2)
        {
            return false;
        }
        var user = lines[0].TrimEnd('\r');
        var pass = lines[1].TrimEnd('\r');
        if (user.Length == 0 || !IsValidPassword(pass))
        {
            return false;
        }
        username = user;
        password = pass;
        return true;
    }
}
