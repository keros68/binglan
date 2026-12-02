using System.Text.Json;

namespace BingLan.Core.Services;

/// <summary>
/// One soda SMS-branch snapshot parsed out of a QR poll result's
/// `extra` object. Field set and string-"true" flag semantics are the
/// companion web UI's own (app.js `showSodaSMSLogin` /
/// `qrLoginExtraFlag`, verified against the live app.js on
/// 2026-12-02 — see music-fusion/invest-soda-qr.md §2). Empty string
/// means "the companion did not send this field".
/// </summary>
public sealed record MusicQrSmsState(
    string EncryptUid,
    string VerifyParams,
    string Mobile,
    bool NeedSmsCode,
    bool IsUpSms,
    string UpSmsMobile,
    string UpSmsContent);

/// <summary>
/// Pure rules for the two QR-login additions that do not fit the
/// original four sources' shape (2026-12-02, invest-soda-qr.md):
/// soda's SMS branch (action keys are the create key plus
/// `|action|encrypt_uid|verify_params[|code]`, re-polled through the
/// same check endpoint) and qq_wx (WeChat scan for QQ Music — its
/// session key is an opaque composite passed through verbatim, its
/// QR image is a REMOTE https URL rather than a data URI, and its
/// cookie lands on qq, so every status lookup must use qq). Also the
/// full-form cookie payload rule for the paste-a-cookie sources:
/// app.js `saveCookies` always POSTs EVERY source's current value,
/// so a single-source save must merge into the live map first, and
/// clearing a source is an empty string in that same full form —
/// app.js has no dedicated clear endpoint or function.
/// </summary>
public static class MusicQrLoginRules
{
    /// <summary>The source whose cookie / login state a QR source feeds.</summary>
    public static string CookieSourceFor(string? source) =>
        string.Equals(source?.Trim(), "qq_wx", StringComparison.OrdinalIgnoreCase)
            ? "qq"
            : source?.Trim().ToLowerInvariant() ?? string.Empty;

    /// <summary>
    /// Poll cadence: the companion's own UI polls soda every 2000 ms
    /// (`QR_LOGIN_POLL_INTERVAL_MS = { soda: 2000 }`) and every other
    /// source at the 2200 ms default.
    /// </summary>
    public static int PollIntervalMs(string? source) =>
        string.Equals(source?.Trim(), "soda", StringComparison.OrdinalIgnoreCase) ? 2000 : 2200;

    /// <summary>True when the image payload is a remote http(s) URL, not a data URI or QR text.</summary>
    public static bool IsRemoteImageUrl(string? imageUrl) =>
        !string.IsNullOrWhiteSpace(imageUrl)
        && (imageUrl.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || imageUrl.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when a poll result's extra carries need_sms="true" (string comparison, as upstream).</summary>
    public static bool NeedsSms(string? extraJson) =>
        string.Equals(GetExtraString(extraJson, "need_sms"), "true", StringComparison.Ordinal);

    /// <summary>Parses the SMS-branch fields out of a poll result's extra; all-empty when absent/unparseable.</summary>
    public static MusicQrSmsState ParseSmsState(string? extraJson) =>
        new(
            GetExtraString(extraJson, "encrypt_uid") ?? string.Empty,
            GetExtraString(extraJson, "verify_params") ?? string.Empty,
            GetExtraString(extraJson, "mobile") ?? string.Empty,
            string.Equals(GetExtraString(extraJson, "need_sms_code"), "true", StringComparison.Ordinal),
            string.Equals(GetExtraString(extraJson, "need_user_sms"), "true", StringComparison.Ordinal)
                || string.Equals(GetExtraString(extraJson, "sms_mode"), "up", StringComparison.Ordinal),
            GetExtraString(extraJson, "up_sms_mobile") ?? string.Empty,
            GetExtraString(extraJson, "up_sms_content") ?? string.Empty);

    /// <summary>
    /// Builds the composite check key for one soda SMS action
    /// (app.js `sodaSMSActionKey`): parts are
    /// [baseKey, action, encryptUid, verifyParams] joined with '|',
    /// with the code appended ONLY for action "validate" — an empty
    /// verifyParams still occupies its slot. Null when the base key
    /// or the encrypt uid is missing (upstream refuses with
    /// 「缺少短信验证参数」 in that case).
    /// </summary>
    public static string? BuildSmsActionKey(
        string? baseKey, string? action, string? encryptUid, string? verifyParams, string? code = null)
    {
        if (string.IsNullOrWhiteSpace(baseKey) || string.IsNullOrWhiteSpace(encryptUid)
            || string.IsNullOrWhiteSpace(action))
        {
            return null;
        }
        var parts = new List<string>
        {
            baseKey.Trim(), action.Trim(), encryptUid.Trim(), verifyParams?.Trim() ?? string.Empty
        };
        if (string.Equals(action.Trim(), "validate", StringComparison.Ordinal))
        {
            parts.Add(code?.Trim() ?? string.Empty);
        }
        return string.Join("|", parts);
    }

    /// <summary>
    /// The full-form cookie payload for one save: every currently
    /// stored source value carried over verbatim, with the target
    /// source replaced by the new value (trimmed; an empty value is
    /// the clear operation — see the class summary for the app.js
    /// basis). Keys are normalized to lowercase like the form's
    /// `cookie-&lt;source&gt;` input ids.
    /// </summary>
    public static IReadOnlyDictionary<string, string> BuildCookiePayload(
        IReadOnlyDictionary<string, string>? current, string source, string? value)
    {
        var payload = new Dictionary<string, string>(StringComparer.Ordinal);
        if (current is not null)
        {
            foreach (var pair in current)
            {
                var key = pair.Key?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(key))
                {
                    payload[key] = pair.Value ?? string.Empty;
                }
            }
        }
        var target = source?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(target))
        {
            payload[target] = value?.Trim() ?? string.Empty;
        }
        return payload;
    }

    /// <summary>A source counts as logged in exactly when its stored cookie value is non-empty.</summary>
    public static bool HasCookie(IReadOnlyDictionary<string, string>? cookies, string? source)
    {
        if (cookies is null || string.IsNullOrWhiteSpace(source))
        {
            return false;
        }
        foreach (var pair in cookies)
        {
            if (string.Equals(pair.Key?.Trim(), source.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrEmpty(pair.Value);
            }
        }
        return false;
    }

    private static string? GetExtraString(string? extraJson, string property)
    {
        if (string.IsNullOrWhiteSpace(extraJson))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(extraJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(property, out var element)
                && element.ValueKind == JsonValueKind.String
                ? element.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
