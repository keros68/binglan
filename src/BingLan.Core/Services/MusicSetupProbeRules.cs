namespace BingLan.Core.Services;

/// <summary>Verdict of probing the music companion's admin session state.</summary>
public enum MusicSetupProbeVerdict
{
    LoggedIn,
    NotLoggedIn,
    SetupRequired,
    Unreachable
}

/// <summary>
/// Pure classification of one GET /music/cookies probe response
/// (P2-D1). The companion answers JSON callers with 200/401, but a
/// request without an Accept: application/json header is treated as a
/// browser navigation and answered 302 → /music/setup while the admin
/// account does not exist yet. That redirect is therefore a second,
/// independent SetupRequired signal; every other status means the
/// probe could not settle the state.
/// </summary>
public static class MusicSetupProbeRules
{
    /// <param name="statusCode">HTTP status of the probe response.</param>
    /// <param name="redirectLocation">Location header, when the response is a redirect.</param>
    /// <param name="unauthorizedBodySaysSetupRequired">
    /// For a 401: whether its body carries the setupRequired flag.
    /// Null when no 401 body was read.
    /// </param>
    public static MusicSetupProbeVerdict Classify(
        int statusCode, string? redirectLocation, bool? unauthorizedBodySaysSetupRequired)
    {
        if (statusCode == 200)
        {
            return MusicSetupProbeVerdict.LoggedIn;
        }
        if (statusCode == 401)
        {
            return unauthorizedBodySaysSetupRequired == true
                ? MusicSetupProbeVerdict.SetupRequired
                : MusicSetupProbeVerdict.NotLoggedIn;
        }
        if (statusCode is 301 or 302 or 303 or 307 or 308
            && redirectLocation is not null
            && redirectLocation.Contains("/music/setup", StringComparison.Ordinal))
        {
            return MusicSetupProbeVerdict.SetupRequired;
        }
        return MusicSetupProbeVerdict.Unreachable;
    }
}
