using System.IO;
using System.Security.Cryptography;
using System.Text;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>
/// The companion's internal admin credential as held in memory. The
/// password exists only inside this object and the setup/login form
/// posts — never in the UI, logs, AppState or diagnostics — and
/// <see cref="ToString"/> is redacted so an accidental interpolation
/// cannot leak it.
/// </summary>
public sealed class MusicAdminCredential
{
    public required string Username { get; init; }
    public required string Password { get; init; }

    public override string ToString() => $"MusicAdminCredential({Username}, ***)";
}

/// <summary>
/// DPAPI-sealed storage of the internal admin credential, modelled on
/// the session.bin store in <see cref="MusicOnlineService"/>: the
/// payload (<see cref="MusicAdminCredentialRules.Serialize"/>) is
/// encrypted with <see cref="DataProtectionScope.CurrentUser"/> into
/// admin-cred.bin inside the companion data directory, next to
/// session.bin. All failures are reported through return values,
/// never thrown, and no failure path logs credential material.
/// </summary>
public sealed class MusicAdminCredentialStore
{
    public const string CredentialFileName = "admin-cred.bin";

    /// <param name="dataDirectory">
    /// The companion's data directory (the same one session.bin lives
    /// in: %LocalAppData%\BingLanWidgets\music-dl-data).
    /// </param>
    public MusicAdminCredentialStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(dataDirectory, CredentialFileName);
    }

    public string FilePath { get; }

    /// <summary>Whether a sealed credential file is present at all.</summary>
    public bool Exists => File.Exists(FilePath);

    /// <summary>
    /// Reads the sealed credential. False when the file is missing,
    /// cannot be decrypted, or its payload fails
    /// <see cref="MusicAdminCredentialRules.TryParse"/> — the caller
    /// treats "present but unreadable" as its own failure state and
    /// must NOT regenerate over it (the companion account may be keyed
    /// to exactly this credential).
    /// </summary>
    public bool TryLoad(out MusicAdminCredential credential)
    {
        credential = null!;
        try
        {
            if (!File.Exists(FilePath))
            {
                return false;
            }
            var encrypted = File.ReadAllBytes(FilePath);
            var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var payload = Encoding.UTF8.GetString(plain);
            if (!MusicAdminCredentialRules.TryParse(payload, out var username, out var password))
            {
                return false;
            }
            credential = new MusicAdminCredential { Username = username, Password = password };
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or CryptographicException or PlatformNotSupportedException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Setup-branch entry point: returns the stored credential when a
    /// valid one exists (a companion whose data was wiped externally
    /// re-aligns to the same account this way); otherwise generates a
    /// fresh one — fixed username plus a random password — and returns
    /// it ONLY after the sealed file is on disk and a read-back
    /// verifies byte-for-byte. Any failure returns null, and the
    /// caller must then NOT call SetupAsync: an account created
    /// without its key on disk would strand the companion in the
    /// external-initialized unknown state forever.
    /// </summary>
    public MusicAdminCredential? LoadOrCreate()
    {
        if (TryLoad(out var existing))
        {
            return existing;
        }
        // No valid credential on disk. LoadOrCreate is only called on
        // the SetupRequired branch, where the companion itself reports
        // that NO admin account exists — so an unreadable leftover file
        // cannot be the key to anything and is safe to replace. (The
        // login branch never comes here: it uses TryLoad directly and
        // must never regenerate — see the flow rules.)

        string? password = null;
        while (password is null)
        {
            password = MusicAdminCredentialRules.PasswordFromBytes(
                RandomNumberGenerator.GetBytes(64));
        }
        var credential = new MusicAdminCredential
        {
            Username = MusicAdminCredentialRules.InternalUsername,
            Password = password
        };
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            var plain = Encoding.UTF8.GetBytes(
                MusicAdminCredentialRules.Serialize(credential.Username, credential.Password));
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(FilePath, encrypted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or CryptographicException or PlatformNotSupportedException or NotSupportedException)
        {
            return null;
        }

        // Read-back verification: only a credential that provably
        // round-trips through the sealed file may be used for setup.
        if (TryLoad(out var verified)
            && string.Equals(verified.Username, credential.Username, StringComparison.Ordinal)
            && string.Equals(verified.Password, credential.Password, StringComparison.Ordinal))
        {
            return credential;
        }
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a half-written file that failed
            // verification would be rejected by TryLoad anyway.
        }
        return null;
    }
}
