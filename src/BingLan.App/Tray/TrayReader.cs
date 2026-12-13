using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Tray;

internal readonly record struct TrayIdentity(uint ExplorerProcessId, string RuntimeId);
internal sealed record TrayEntry(string Key, string Name, string Source, uint ExplorerProcessId,
    AutomationElement? Element, TrayRegisteredIcon? Registration = null)
{
    internal TrayIdentity Identity => new(ExplorerProcessId, Key);
}
internal sealed record TrayPanelEntry(
    TrayIdentity Identity,
    string Name,
    string Source,
    BitmapSource? Thumbnail,
    TrayActivationOwner? ActivationOwner = null,
    uint OwnerProcessId = 0,
    string? ExecutablePath = null);
internal sealed record ProbeNode(string Name, string Id, string Class, string Type, bool Offscreen, bool Enabled, string[] Patterns);
internal sealed record ChildReport(string Handle, string Class, bool Visible, string[] RawFirstChildren, int? AccessibleChildren, string? Error);
internal sealed record SurfaceReport(string Source, int ProcessId, string Class, ProbeNode[] Nodes, ChildReport[] Windows, string? Error);
internal sealed record TrayReport(string Windows, int SessionId, bool Interactive, SurfaceReport[] Surfaces, int Actionable, string Limitation);
internal sealed record TrayRead(TrayReport Report, TrayEntry[] Entries, uint ExplorerProcessId);
internal sealed record TraySnapshot(uint ExplorerProcessId, TrayPanelEntry[] Entries, bool HasReadableOverflow = false,
    bool HasOverflowReadError = false, string[]? PendingRegistrationKeys = null, bool HasUnresolvedOverflowArtwork = false,
    int RegisteredIconCount = 0)
{
    internal bool HasRegistrationShortfall => RegisteredIconCount > Entries.Length;
    internal bool NeedsHiddenIcons => !HasReadableOverflow || HasRegistrationShortfall;
    internal bool ShouldCheckHiddenIcons => NeedsHiddenIcons || PendingRegistrationKeys is { Length: > 0 };

    // A persistent missing thumbnail should not prompt on every open after a manual load.
    internal string[] HiddenIconKeys() => !ShouldCheckHiddenIcons && HasUnresolvedOverflowArtwork
        ? MissingArtworkKeys().ToArray()
        : PendingRegistrationKeys ?? [];

    internal IEnumerable<string> MissingArtworkKeys() => Entries
        .Where(entry => entry.Source == "existing-overflow" && entry.Thumbnail is null)
        .Select(entry => "artwork:" + entry.Identity.RuntimeId);
}

internal sealed class TraySnapshotCache(Func<uint> readExplorerProcessId, Func<TraySnapshot?> readSnapshot)
{
    private readonly object _gate = new();
    private Task<TraySnapshot?>? _read;
    private TraySnapshot? _cached;

    internal TrayPanelEntry[]? CachedSnapshot
    {
        get
        {
            lock (_gate) return ReadCurrentCache()?.Entries;
        }
    }

    internal Task<TraySnapshot?> ReadAsync(bool refresh)
    {
        lock (_gate)
        {
            // Provider calls cannot be interrupted. A canceled waiter must keep joining
            // the same worker until it returns, including across an Explorer restart.
            if (_read is { IsCompleted: false }) return _read;
            var cached = ReadCurrentCache();
            if (!refresh && cached is not null && _read is { IsCompletedSuccessfully: true }
                && _read.Result is not null) return _read;
            return _read = Task.Run<TraySnapshot?>(() =>
            {
                var snapshot = readSnapshot();
                lock (_gate)
                {
                    ReadCurrentCache();
                    if (snapshot is null || snapshot.ExplorerProcessId == 0
                        || snapshot.ExplorerProcessId != readExplorerProcessId()) return null;
                    _cached = snapshot;
                    return snapshot;
                }
            });
        }
    }

    private TraySnapshot? ReadCurrentCache()
    {
        if (_cached is not null && _cached.ExplorerProcessId != readExplorerProcessId()) _cached = null;
        return _cached;
    }
}

internal static class TrayReader
{
    internal static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(8);
    private const int MaximumSnapshotEntries = 128;
    private const int MaximumThumbnailDimension = 64;
    private static readonly TraySnapshotCache SnapshotCache = new(ReadExplorerProcessId, ReadSnapshot);
    private static readonly object OverflowCaptureGate = new();
    private static Task? _overflowCaptureTask;
    private static long _overflowCaptureGeneration;
    private static int _invoking;

    internal static TrayPanelEntry[]? CachedSnapshot => SnapshotCache.CachedSnapshot;

    internal static async Task<TrayPanelEntry[]?> WarmSnapshotAsync() =>
        (await SnapshotCache.ReadAsync(refresh: false).ConfigureAwait(false))?.Entries;

    internal static async Task<TrayPanelEntry[]?> RefreshSnapshotAsync() =>
        (await ReadSnapshotAsync().ConfigureAwait(false))?.Entries;

    internal static Task<TraySnapshot?> ReadSnapshotAsync() => SnapshotCache.ReadAsync(refresh: true);

    private static TraySnapshot? ReadSnapshot()
    {
        try
        {
            var read = Read();
            var entries = SelectSnapshotEntries(read);
            if (entries is null) return null;
            var previous = CachedSnapshot?.ToDictionary(entry => entry.Identity);
            var artworkLoad = TrayIconArtwork.LoadWithDiagnostics(entries);
            var pictures = artworkLoad.Artworks;
            var snapshot = new TrayPanelEntry[entries.Length];
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                BitmapSource? thumbnail = null;
                pictures.TryGetValue(entry.Key, out var artwork);
                if (artwork?.Image is { } image)
                {
                    var oldThumbnail = previous?.GetValueOrDefault(entry.Identity)?.Thumbnail;
                    thumbnail = CreateThumbnail(image, oldThumbnail);
                }
                var ownerPid = artwork?.OwnerProcessId ?? 0;
                if (ownerPid == 0 && entry.Registration is { ProcessId: > 0 } reg)
                {
                    ownerPid = reg.ProcessId;
                }
                snapshot[i] = new TrayPanelEntry(
                    entry.Identity,
                    artwork?.Name ?? entry.Name,
                    entry.Source,
                    thumbnail,
                    artwork?.ActivationOwner,
                    ownerPid,
                    artwork?.ExecutablePath);
            }
            var hasReadError = read.Report.Surfaces.Any(surface => surface.Source == "existing-overflow"
                && surface.ProcessId == read.ExplorerProcessId && surface.Error is not null);
            // Explorer can create the overflow HWND before publishing any actionable buttons.
            var isReadable = BingLan.Core.TopBar.TrayOverflowBootstrapRules.IsOverflowReadable(
                entries.Any(entry => entry.Source == "existing-overflow"), hasReadError);
            return new TraySnapshot(read.ExplorerProcessId, snapshot, isReadable, hasReadError,
                artworkLoad.PendingRegistrationKeys, artworkLoad.HasUnresolvedOverflowArtwork, artworkLoad.RegisteredIconCount);
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException
            or COMException or ArgumentException or NotSupportedException or System.IO.IOException)
        {
            return null;
        }
    }

    internal static TrayEntry[]? SelectSnapshotEntries(TrayRead read)
    {
        if (read.ExplorerProcessId == 0 || read.Entries.Any(entry => entry.ExplorerProcessId != read.ExplorerProcessId)) return null;
        // Every published identity must come from this read. A partial provider
        // failure must not revive entries whose identities are no longer present.
        var entries = read.Entries.OrderBy(entry => entry.Source == "taskbar" ? 0 : 1).Take(MaximumSnapshotEntries).ToArray();
        if (entries.Length > 0) return entries;
        var surfaces = read.Report.Surfaces.Where(surface => surface.ProcessId == read.ExplorerProcessId).ToArray();
        // Empty is authoritative only after the primary taskbar and all discovered
        // sources were read successfully. A failed MSAA fallback cannot prove empty.
        return surfaces.Any(surface => surface.Class == "Shell_TrayWnd" && surface.Error is null)
            && surfaces.All(surface => surface.Error is null) ? [] : null;
    }

    private static BitmapSource CreateThumbnail(BitmapSource image, BitmapSource? previous)
    {
        var scale = Math.Min(1, (double)MaximumThumbnailDimension / Math.Max(image.PixelWidth, image.PixelHeight));
        var resized = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
        var converted = new FormatConvertedBitmap(resized, PixelFormats.Pbgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        if (previous is not null && previous.PixelWidth == converted.PixelWidth && previous.PixelHeight == converted.PixelHeight)
        {
            var previousPixels = new byte[pixels.Length];
            previous.CopyPixels(previousPixels, stride, 0);
            if (pixels.AsSpan().SequenceEqual(previousPixels)) return previous;
        }

        // Copy the thumbnail so the frozen bitmap does not retain a decoder or the full-size artwork.
        var thumbnail = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96,
            PixelFormats.Pbgra32, null, pixels, stride);
        thumbnail.Freeze();
        return thumbnail;
    }

    internal static bool IsVisibleOverflowWindow(uint explorerProcessId)
    {
        if (explorerProcessId == 0) return false;
        var overflow = Native.FindWindowW("TopLevelWindowForOverflowXamlIsland", null);
        return overflow != 0 && Native.IsWindowVisible(overflow)
            && Native.GetWindowThreadProcessId(overflow, out var pid) != 0 && pid == explorerProcessId;
    }

    internal static void InvalidateOverflowBindingCapture() =>
        Interlocked.Increment(ref _overflowCaptureGeneration);

    internal static Task StartVisibleOverflowBindingCapture(uint explorerProcessId, CancellationToken cancellationToken)
    {
        if (explorerProcessId == 0 || cancellationToken.IsCancellationRequested) return Task.CompletedTask;
        lock (OverflowCaptureGate)
        {
            if (_overflowCaptureTask is { IsCompleted: false })
            {
                return _overflowCaptureTask;
            }
            var generation = Interlocked.Increment(ref _overflowCaptureGeneration);
            return _overflowCaptureTask = Task.Run(() =>
            {
                bool IsStillValid() =>
                    Volatile.Read(ref _overflowCaptureGeneration) == generation
                    && !cancellationToken.IsCancellationRequested
                    && IsVisibleOverflowWindow(explorerProcessId);

                CaptureVisibleOverflowBindingsCore(explorerProcessId, IsStillValid);
            });
        }
    }

    private static void CaptureVisibleOverflowBindingsCore(uint explorerProcessId, Func<bool> isStillValid)
    {
        if (!isStillValid()) return;
        try
        {
            var overflow = Native.FindWindowW("TopLevelWindowForOverflowXamlIsland", null);
            if (overflow == 0 || !Native.IsWindowVisible(overflow)
                || Native.GetWindowThreadProcessId(overflow, out var pid) == 0 || pid != explorerProcessId)
            {
                return;
            }
            var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon");
            var entries = new List<TrayEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rootHandle in GetAutomationRoots(overflow, explorerProcessId))
            {
                if (!isStillValid()) return;
                try
                {
                    var root = AutomationElement.FromHandle(rootHandle);
                    var descendants = root.FindAll(TreeScope.Descendants, condition);
                    for (var i = 0; i < Math.Min(descendants.Count, 512); i++)
                    {
                        if (!isStillValid()) return;
                        try
                        {
                            var element = descendants[i];
                            var runtimeId = element.GetRuntimeId();
                            if (runtimeId.Length is < 1 or > 64) continue;
                            var key = string.Join(".", runtimeId);
                            if (!seen.Add(key)) continue;
                            var current = element.Current;
                            if (current.ProcessId != explorerProcessId || current.AutomationId != "NotifyItemIcon"
                                || current.ClassName is not ("SystemTray.NotifyIconView" or "SystemTray.NormalButton")) continue;
                            var name = current.Name;
                            if (name.Length > 4096) name = name[..4096];
                            entries.Add(new TrayEntry(key, name, "existing-overflow", explorerProcessId, element));
                        }
                        catch (Exception exception) when (IsAccessibilityFailure(exception)) { }
                    }
                }
                catch (Exception exception) when (IsAccessibilityFailure(exception)) { }
            }
            if (entries.Count > 0 && isStillValid())
            {
                TrayIconArtwork.CaptureVisibleOverflowBindings(entries, isStillValid);
            }
        }
        catch (Exception exception) when (IsAccessibilityFailure(exception)) { }
    }

    internal static TrayRead Read(bool diagnostics = false)
    {
        var reports = new List<SurfaceReport>();
        var entries = new List<TrayEntry>();
        var condition = diagnostics ? System.Windows.Automation.Condition.TrueCondition
            : new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon");
        var tray = Native.FindWindowW("Shell_TrayWnd", null);
        Native.GetWindowThreadProcessId(tray, out var shellPid);
        var surfaces = new List<nint>();
        Native.EnumWindows((window, parameter) =>
        {
            var className = Native.ClassName(window);
            if (className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow") surfaces.Add(window);
            return true;
        }, 0);
        if (tray != 0 && !surfaces.Contains(tray)) surfaces.Add(tray);
        foreach (var window in surfaces)
        {
            var className = Native.ClassName(window);
            Native.GetWindowThreadProcessId(window, out var pid);
            if (pid != shellPid || pid == 0) continue;
            var source = className.Contains("Overflow", StringComparison.Ordinal) ? "existing-overflow" : "taskbar";
            var allowDisabledTaskbar = source == "taskbar" && !BingLan.App.Interop.DockNativeMethods.IsWindowEnabled(window);
            var windows = new List<ChildReport>();
            var children = GetShellChildren(window, shellPid);
            if (diagnostics)
            {
                windows.Add(ReadWindow(window));
                windows.AddRange(children.Select(ReadWindow));
            }
            var nodes = new List<ProbeNode>();
            var seen = new HashSet<string>();
            var reported = diagnostics ? new HashSet<string>() : null;
            string? error = null;
            foreach (var rootHandle in GetAutomationRoots(window, children))
            {
                try
                {
                    // Hidden XAML providers can be disconnected from their parent's UIA tree.
                    // Read their existing child HWND directly; never show or focus it.
                    var root = AutomationElement.FromHandle(rootHandle);
                    var descendants = root.FindAll(TreeScope.Descendants, condition);
                    // The provider controls FindAll; these limits bound only local traversal.
                    for (var i = 0; i < Math.Min(descendants.Count, 512); i++)
                    {
                        try
                        {
                            var element = descendants[i];
                            var runtimeId = element.GetRuntimeId();
                            if (runtimeId.Length is < 1 or > 64) continue;
                            var key = string.Join(".", runtimeId);
                            if (seen.Contains(key)) continue;
                            var current = element.Current;
                            if (reported is not null && !reported.Contains(key))
                            {
                                var patterns = element.GetSupportedPatterns().Select(p => p.ProgrammaticName).ToArray();
                                nodes.Add(new ProbeNode(current.Name, current.AutomationId, current.ClassName, current.ControlType.ProgrammaticName,
                                    current.IsOffscreen, current.IsEnabled, patterns));
                                reported.Add(key);
                            }
                            if (current.ProcessId != shellPid || current.AutomationId != "NotifyItemIcon"
                                || current.ClassName is not ("SystemTray.NotifyIconView" or "SystemTray.NormalButton")) continue;
                            var canInvoke = element.TryGetCurrentPattern(InvokePattern.Pattern, out _);
                            if (!canInvoke || (!current.IsEnabled && !allowDisabledTaskbar)) continue;
                            if (entries.Any(e => e.Key == key)) continue;
                            var name = current.Name;
                            if (name.Length > 4096) name = name[..4096];
                            entries.Add(new TrayEntry(key, name, source, shellPid, element));
                            seen.Add(key);
                        }
                        catch (Exception exception) when (IsAccessibilityFailure(exception)) { error = exception.Message; }
                    }
                }
                catch (Exception exception) when (IsAccessibilityFailure(exception)) { error = exception.Message; }
            }
            reports.Add(new SurfaceReport(source, (int)pid, className, nodes.ToArray(), windows.ToArray(), error));
        }
        if (tray != 0 && !entries.Any(entry => entry.Source == "taskbar"))
        {
            entries.AddRange(TrayAccessibleIcons.Read(tray, shellPid, out var accessibleFailed));
            if (accessibleFailed)
                reports.Add(new SurfaceReport("taskbar", (int)shellPid, "MSAA", [], [], "Registered tray buttons could not be read."));
        }
        return new TrayRead(new TrayReport(Environment.OSVersion.Version.ToString(), System.Diagnostics.Process.GetCurrentProcess().SessionId, Environment.UserInteractive, reports.ToArray(), entries.Count,
            "Actions require live buttons from the current Explorer process. Overflow icons require an existing accessibility surface."), entries.ToArray(), shellPid);
    }

    internal static IEnumerable<nint> GetAutomationRoots(nint window, uint explorerProcessId) =>
        GetAutomationRoots(window, GetShellChildren(window, explorerProcessId));

    private static IEnumerable<nint> GetAutomationRoots(nint window, IEnumerable<nint> children)
    {
        yield return window;
        foreach (var child in children)
            if (Native.ClassName(child) == "Windows.UI.Input.InputSite.WindowClass") yield return child;
    }

    private static List<nint> GetShellChildren(nint window, uint explorerProcessId)
    {
        var children = new List<nint>();
        Native.EnumChildWindows(window, (child, _) =>
        {
            Native.GetWindowThreadProcessId(child, out var childPid);
            if (childPid == explorerProcessId) children.Add(child);
            return children.Count < 32;
        }, 0);
        return children;
    }

    private static ChildReport ReadWindow(nint window)
    {
        var children = new List<string>();
        int? accessibleCount = null;
        string? error = null;
        try
        {
            var root = AutomationElement.FromHandle(window);
            var walker = TreeWalker.RawViewWalker;
            var child = walker.GetFirstChild(root);
            while (child is not null && children.Count < 32)
            {
                var current = child.Current;
                children.Add($"{current.ClassName}|{current.AutomationId}|{current.Name}");
                child = walker.GetNextSibling(child);
            }
            var iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
            var hr = Native.AccessibleObjectFromWindow(window, 0xFFFFFFFC, ref iid, out var accessible);
            if (hr == 0 && accessible is IAccessibleDispatch dispatch)
            {
                accessibleCount = dispatch.ChildCount;
                Marshal.ReleaseComObject(accessible);
            }
            else error = $"MSAA HRESULT=0x{hr:X8}";
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            error = exception.Message;
        }
        return new ChildReport($"0x{window:X}", Native.ClassName(window), Native.IsWindowVisible(window), children.ToArray(), accessibleCount, error);
    }

    /// <summary>
    /// Attempts to directly click the unique tray icon belonging to <paramref name="targetProcessIds"/>
    /// (for example QQ or a specific flashing account in dual WeChat) using the native overflow when needed on Windows 10.
    /// Re-verifies live process ownership before invoking, prepares silent taskbar input up-front when
    /// full-hide is active, confirms a visible window actually appears (retrying once on a silent drop),
    /// and returns <see langword="false"/> on ambiguity, unconfirmed wake, cancellation, or timeout so
    /// callers cleanly fall back to the tray panel instead of leaving a dead click.
    /// </summary>
    internal static async Task<bool> TryInvokeUniqueByProcessIdsAsync(
        IReadOnlySet<uint> targetProcessIds,
        CancellationToken token = default,
        bool confirmWindowShown = true,
        WeChatTrayRequest? weChat = null)
    {
        if (targetProcessIds.Count == 0 || token.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            var classic = Windows10TrayOverflow.IsSupported;
            var matched = classic ? null : await ResolveTrayEntryAsync(targetProcessIds, weChat, token);
            if ((!classic && matched is null) || token.IsCancellationRequested)
            {
                return false;
            }

            // Enable hidden taskbar input up-front when full-hide is active so Attempt 1 never
            // fires into a disabled Shell_TrayWnd and silently drops the click while returning S_OK.
            using var hiddenInput = await Services.ShellSurfaceService.PrepareHiddenTaskbarInputAsync();
            if (token.IsCancellationRequested || hiddenInput is { Ready: false })
            {
                return false;
            }

            var maxAttempts = confirmWindowShown
                ? BingLan.Core.Dock.TrayAppRevealRules.DirectTrayWakeMaxAttempts
                : 1;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (token.IsCancellationRequested)
                {
                    return false;
                }

                GrantForegroundPermission(targetProcessIds);
                var entry = matched;
                var result = entry is null
                    ? await Windows10TrayOverflow.InvokeTargetAsync(targetProcessIds, token)
                    : await InvokeAsync(entry.Identity, contextMenu: false, token,
                        TrayPanelWindow.ActivateTrayAppAsync, entry, verify: (live, buttons) =>
                            weChat?.Verify(entry, live, buttons, targetProcessIds)
                                ?? TrayIconArtwork.VerifyEntryBelongsToProcesses(live, targetProcessIds))
                        .WaitAsync(TimeSpan.FromSeconds(3), token);
                if (result == "owner-changed") return false;

                var invoked = result is "invoked" or "already-visible";
                var needsWindow = confirmWindowShown || result == "already-visible";
                var shownHandle = invoked && needsWindow
                    ? await WaitForShownWindowAsync(
                        targetProcessIds,
                        BingLan.Core.Dock.TrayAppRevealRules.DirectTrayWakeConfirmTimeout,
                        token)
                    : 0;

                if (BingLan.Core.Dock.TrayAppRevealRules.DidDirectTrayWakeSucceed(
                        invoked,
                        verificationRequired: needsWindow,
                        windowAppeared: shownHandle != 0))
                {
                    if (shownHandle != 0)
                    {
                        await Dock.WindowCommandService.EnsureRevealedWindowFocusedAsync(shownHandle, token);
                    }
                    return true;
                }

                if (attempt >= maxAttempts || !BingLan.Core.Dock.TrayAppRevealRules.ShouldRetryDirectTrayWake(
                        attempt,
                        windowAppeared: shownHandle != 0,
                        cancelled: token.IsCancellationRequested))
                {
                    return false;
                }

                if (classic)
                {
                    // A collapsed icon may have no rectangle until Explorer shows the overflow.
                    if (result is "no-visible-button" or "unresolved-owner")
                    {
                        if (!await Windows10TrayOverflow.TryOpenAsync(token)) return false;
                    }
                    else if (!invoked && result != "element-unavailable") return false;
                }
                await Task.Delay(BingLan.Core.Dock.TrayAppRevealRules.DirectTrayWakeRetryDelay, token);
                if (confirmWindowShown
                    && Dock.WindowCommandService.FindShownWindow(targetProcessIds) is var lateShown and not 0)
                {
                    await Dock.WindowCommandService.EnsureRevealedWindowFocusedAsync(lateShown, token);
                    return true;
                }
                if (!classic && result is ("element-unavailable" or "invoke-unavailable"))
                {
                    matched = await ResolveTrayEntryAsync(targetProcessIds, weChat, token);
                    if (matched is null)
                    {
                        return false;
                    }
                }
            }

            return false;
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            return false;
        }
    }

    private static async Task<TrayPanelEntry?> ResolveTrayEntryAsync(
        IReadOnlySet<uint> targetProcessIds,
        WeChatTrayRequest? weChat,
        CancellationToken token)
    {
        var entries = weChat is null
            ? (await ReadSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(2), token))?.Entries
            : await weChat.ReadButtonsAsync(token);
        if (entries is not { Length: > 0 } || token.IsCancellationRequested)
        {
            return null;
        }

        if (weChat?.Selection is { } selected)
        {
            return entries.FirstOrDefault(entry => entry.Identity == selected.Identity
                && entry.OwnerProcessId == selected.OwnerProcessId && entry.Name == selected.Name
                && entry.Source == selected.Source);
        }
        var candidates = entries
            .Select((entry, index) => new BingLan.Core.TopBar.TrayAttentionCandidate(index, entry.OwnerProcessId, entry.ExecutablePath))
            .ToArray();
        var targetIndex = BingLan.Core.TopBar.TrayAttentionMatchRules.FindUniqueTargetIndex(candidates, targetProcessIds);
        return targetIndex >= 0 ? entries[targetIndex] : null;
    }

    private static void GrantForegroundPermission(IReadOnlySet<uint> targetProcessIds)
    {
        var count = 0;
        foreach (var pid in targetProcessIds)
        {
            if (pid == 0) continue;
            _ = BingLan.App.Interop.DockNativeMethods.AllowSetForegroundWindow(pid);
            if (++count >= 16) break;
        }
    }

    private static async Task<nint> WaitForShownWindowAsync(
        IReadOnlySet<uint> targetProcessIds,
        TimeSpan timeout,
        CancellationToken token)
    {
        var immediate = Dock.WindowCommandService.FindShownWindow(targetProcessIds);
        if (immediate != 0)
        {
            return immediate;
        }

        var pollMs = (int)BingLan.Core.Dock.TrayAppRevealRules.DirectTrayWakePollInterval.TotalMilliseconds;
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline && !token.IsCancellationRequested)
        {
            await Task.Delay(pollMs, token);
            var handle = Dock.WindowCommandService.FindShownWindow(targetProcessIds);
            if (handle != 0)
            {
                return handle;
            }
        }

        return Dock.WindowCommandService.FindShownWindow(targetProcessIds);
    }

    internal static Task<string> InvokeAsync(
        TrayIdentity identity,
        bool contextMenu = false,
        CancellationToken cancellation = default,
        Func<TrayActivationOwner, CancellationToken, Task<bool?>>? activateApp = null,
        TrayPanelEntry? displayedEntry = null,
        TrayMenuAnchor? menuAnchor = null,
        Func<TrayEntry, TrayEntry[], bool>? verify = null)
        => RunActionAsync(async token =>
        {
            TrayContextMenuPlacement.CancelPending();
            try
            {
                if (token.IsCancellationRequested || !IsCurrentExplorer(identity.ExplorerProcessId)) return "element-unavailable";
                var currentEntries = Read().Entries;
                var fresh = currentEntries.SingleOrDefault(entry => entry.Identity == identity);
                if (fresh is null || token.IsCancellationRequested) return "element-unavailable";
                if (verify is not null && !verify(fresh, currentEntries)) return "owner-changed";
                var element = fresh.Element;
                int[]? runtimeId = null;
                if (element is not null)
                {
                    runtimeId = element.GetRuntimeId();
                    if (element.Current.ProcessId != identity.ExplorerProcessId || string.Join(".", runtimeId) != identity.RuntimeId)
                        return "element-unavailable";
                }
                if (contextMenu)
                {
                    Services.ShellLauncher.AllowLaunchedForeground();
                    var contextOwner = menuAnchor.HasValue ? TrayIconArtwork.ResolveContextMenuOwner(fresh, displayedEntry, currentEntries) : null;
                    return await TrayContextMenuPlacement.InvokeAsync(contextOwner, menuAnchor, () =>
                    {
                        if (token.IsCancellationRequested) return "cancelled-before-context";
                        if (fresh.Registration is { } accessibleRegistration)
                            return TrayAccessibleIcons.Invoke(accessibleRegistration, identity.ExplorerProcessId, contextMenu: true, token);
                        if (runtimeId is null) return "element-unavailable";
                        var cancellationHandle = token.WaitHandle.SafeWaitHandle;
                        if (token.IsCancellationRequested) return "cancelled-before-context";
                        var result = Native.BingLanTrayShowContextMenu(runtimeId, runtimeId.Length, identity.ExplorerProcessId, cancellationHandle);
                        return result >= 0 ? "context-requested" : $"context-error-0x{result:X8}";
                    }, token);
                }
                if (activateApp is not null && displayedEntry is not null
                    && TrayIconArtwork.VerifyActivationOwner(displayedEntry, fresh) is { } owner)
                {
                    if (!IsCurrentExplorer(identity.ExplorerProcessId) || token.IsCancellationRequested)
                        return "cancelled-before-invoke";
                    var activated = await activateApp(owner, token);
                    // Only an unclaimed action can fall back to Explorer's default action.
                    if (activated.HasValue) return activated.Value ? "invoked" : "activation-failed";
                }
                if (token.IsCancellationRequested) return "cancelled-before-invoke";
                if (fresh.Registration is { } registration)
                    return TrayAccessibleIcons.Invoke(registration, identity.ExplorerProcessId, contextMenu: false, token);
                if (element is null || !element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) || pattern is not InvokePattern invoke) return "invoke-unavailable";
                // After discovery, check the shell again before dispatching the action.
                if (!IsCurrentExplorer(identity.ExplorerProcessId) || token.IsCancellationRequested) return "cancelled-before-invoke";
                invoke.Invoke();
                return "invoked";
            }
            catch (ElementNotEnabledException)
            {
                return "invoke-unavailable";
            }
            catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException or COMException
                or DllNotFoundException or EntryPointNotFoundException)
            {
                return exception.GetType().Name;
            }
        }, cancellation, verify is null ? OperationTimeout : TimeSpan.FromSeconds(3));

    internal static Task<string> RunActionAsync(
        Func<CancellationToken, Task<string>> action, CancellationToken cancellation, TimeSpan timeout)
    {
        if (Interlocked.CompareExchange(ref _invoking, 1, 0) != 0) return Task.FromResult("action-in-progress");
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        lifetime.CancelAfter(timeout);
        var token = lifetime.Token;
        var work = Task.Run(async () =>
        {
            try { return await action(token); }
            finally { Volatile.Write(ref _invoking, 0); }
        });
        var wait = work.WaitAsync(token);
        _ = work.ContinueWith(completed =>
        {
            // The worker may still need the cancellation handle after the panel stops waiting.
            _ = completed.Exception;
            lifetime.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return wait;
    }

    private static bool IsAccessibilityFailure(Exception exception) =>
        exception is ElementNotAvailableException || TrayAccessibleIcons.IsRecoverableAccessibilityFailure(exception);

    private static bool IsCurrentExplorer(uint expectedProcessId) =>
        expectedProcessId != 0 && ReadExplorerProcessId() == expectedProcessId;

    internal static uint ReadExplorerProcessId()
    {
        var tray = Native.FindWindowW("Shell_TrayWnd", null);
        return tray != 0 && Native.GetWindowThreadProcessId(tray, out var processId) != 0 ? processId : 0;
    }
}

[ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
internal interface IAccessibleDispatch
{
    [DispId(-5001)] int ChildCount { get; }
}

internal static class Native
{
    [DllImport("BingLan.TrayContextNative.dll", ExactSpelling = true)]
    internal static extern int BingLanTrayShowContextMenu([In] int[] runtimeId, int runtimeIdLength,
        uint expectedExplorerPid, SafeWaitHandle cancellationHandle);
    internal delegate bool EnumProc(nint window, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindowW(string className, string? name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EnumWindows(EnumProc callback, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EnumChildWindows(nint parent, EnumProc callback, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(nint window);
    [DllImport("oleacc.dll")] internal static extern int AccessibleObjectFromWindow(nint window, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? accessible);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, System.Text.StringBuilder text, int count);
    internal static string ClassName(nint window)
    {
        var text = new System.Text.StringBuilder(256);
        GetClassNameW(window, text, text.Capacity);
        return text.ToString();
    }
}
