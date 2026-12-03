namespace BingLan.Core.Services;

/// <summary>
/// One step of the internal-admin auth flow (P3 补项一): what
/// <c>MusicOnlineService.EnsureAdminSessionAsync</c> should do next,
/// decided purely from the probe verdict, whether our sealed
/// credential file exists, and whether a setup token is in hand.
/// </summary>
public enum MusicAuthFlowAction
{
    /// <summary>Already logged in: show the platform rows.</summary>
    ShowSources,

    /// <summary>Not initialized and a token is available: set up with the internal credential.</summary>
    Setup,

    /// <summary>
    /// Not initialized but the token is unavailable (the running
    /// companion was adopted, its stdout is not ours): safely restart
    /// the companion to capture a fresh token, then set up.
    /// </summary>
    RestartCompanionThenSetup,

    /// <summary>Initialized but logged out, and our credential file exists: log in with it.</summary>
    Login,

    /// <summary>
    /// Initialized but logged out, and our credential file does NOT
    /// exist: the companion was initialized outside BingLan (an
    /// unknown state). Never wipe its data, never guess a login —
    /// report it and let a human sort it out.
    /// </summary>
    FailExternalInitialized,

    /// <summary>The companion could not be asked at all.</summary>
    FailUnreachable
}

/// <summary>
/// The decision table of the one-click auth flow. Pure so every cell
/// is smoke-testable; the App-side orchestration only executes the
/// verdict (at most one restart, one setup and one login per click).
/// </summary>
public static class MusicAuthFlowRules
{
    public static MusicAuthFlowAction Decide(
        MusicSetupProbeVerdict verdict, bool credentialExists, bool setupTokenAvailable) =>
        verdict switch
        {
            MusicSetupProbeVerdict.LoggedIn => MusicAuthFlowAction.ShowSources,
            MusicSetupProbeVerdict.SetupRequired => setupTokenAvailable
                ? MusicAuthFlowAction.Setup
                : MusicAuthFlowAction.RestartCompanionThenSetup,
            MusicSetupProbeVerdict.NotLoggedIn => credentialExists
                ? MusicAuthFlowAction.Login
                : MusicAuthFlowAction.FailExternalInitialized,
            _ => MusicAuthFlowAction.FailUnreachable
        };
}
