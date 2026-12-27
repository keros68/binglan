namespace BingLan.Core.Taskbar;

/// <summary>How the host reaches the taskbar component of the current Explorer process.</summary>
public enum TaskbarXamlAttachPlan
{
    /// <summary>Explorer has no component yet: load it with the one permitted call.</summary>
    Inject,

    /// <summary>The component already lives in Explorer: hand it a new session.</summary>
    Rebind,

    /// <summary>Explorer was used before and cannot be reached again: keep the system default.</summary>
    Unavailable
}

/// <summary>
/// Fixed layout and decisions for the rendezvous the taskbar component keeps in Explorer
/// after its first load, so a later host takes over without loading it a second time.
/// </summary>
public static class TaskbarXamlResidentRules
{
    public const int Protocol = 0x424c5202;
    public const int MappingSize = 224;
    public const int ExplorerOffset = 4;
    public const int StateOffset = 8;
    public const int RequestSequenceOffset = 12;
    public const int AcceptedSequenceOffset = 16;
    public const int BindResultOffset = 20;
    public const int SessionNameOffset = 24;

    /// <summary>UTF-16 units, terminator included.</summary>
    public const int SessionNameCapacity = 100;

    public const int StateStarting = 0;
    public const int StateReady = 1;
    public const int StateBound = 2;

    public const int BusyResult = unchecked((int)0x800700AA);
    public const int TimeoutResult = unchecked((int)0x80070102);

    public static string MappingName(uint explorerPid) =>
        $@"Local\BingLan.Taskbar.Xaml.Resident.{explorerPid}";

    public static string WakeEventName(uint explorerPid) => MappingName(explorerPid) + ".Wake";

    public static string BindMutexName(uint explorerPid) => MappingName(explorerPid) + ".Bind";

    /// <summary>Whether the rendezvous was published by the component of this Explorer process.</summary>
    public static bool IsPublishedBy(int protocol, uint recordedExplorerPid, uint explorerPid) =>
        explorerPid != 0 && protocol == Protocol && recordedExplorerPid == explorerPid;

    public static bool IsAvailable(int protocol, uint recordedExplorerPid, uint explorerPid, int state) =>
        IsPublishedBy(protocol, recordedExplorerPid, explorerPid) && IsAvailable(state);

    /// <summary>Whether the component can take a session right now.</summary>
    public static bool IsAvailable(int state) => state is StateReady or StateBound;

    /// <summary>
    /// Whether a session can be handed over once the component is ready: also while it is
    /// still settling in after its load, never after it reported a failure.
    /// </summary>
    public static bool CanRebind(int state) => state is StateStarting or StateReady or StateBound;

    public static bool FitsSessionName(string sessionName) =>
        !string.IsNullOrEmpty(sessionName) && sessionName.Length < SessionNameCapacity;

    /// <summary>
    /// A component that is already in Explorer is reused. Without one, Explorer is loaded
    /// only if it was never loaded before: neither on record nor visible among its modules
    /// (a component left by an older version has no rendezvous).
    /// </summary>
    public static TaskbarXamlAttachPlan PlanAttach(
        bool residentAvailable,
        bool explorerAttempted,
        bool componentLoaded) =>
        residentAvailable
            ? TaskbarXamlAttachPlan.Rebind
            : explorerAttempted || componentLoaded
                ? TaskbarXamlAttachPlan.Unavailable
                : TaskbarXamlAttachPlan.Inject;
}
