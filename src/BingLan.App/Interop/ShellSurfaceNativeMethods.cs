using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BingLan.Core.Dock;

namespace BingLan.App.Interop;

internal static class ShellSurfaceNativeMethods
{
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 0x0002;
    private const ushort TabKey = 0x09;
    private const ushort ControlKey = 0x11;
    private const ushort EscapeKey = 0x1B;
    private const ushort WindowsKey = 0x5B;
    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;
    private const int VkMButton = 0x04;
    private const nint ScTaskList = 0xF130;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;
    private const int ErrorAccessDenied = 5;
    private const string QuickSettingsClass = "ControlCenterWindow";

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputData Data;
    }

    // INPUT contains a union: its size/alignment must include MOUSEINPUT even for
    // keyboard-only input (40 bytes on x64, 28 on x86).
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal KeyboardInput Keyboard;
        [FieldOffset(0)] internal MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort VirtualKey, Scan;
        internal uint Flags, Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X, Y;
        internal uint MouseData, Flags, Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size, Tick;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint desiredAccess, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        nint token, int informationClass, out int information, int informationLength, out int returnLength);

    internal static bool OpenStartMenu() => SendChord(ControlKey, EscapeKey);

    internal static bool ShowDesktop() => SendChord(WindowsKey, 0x44);

    internal static bool OpenTaskView() => SendChord(WindowsKey, TabKey);

    internal static uint? GetLastInputTick()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? info.Tick : null;
    }

    /// <summary>
    /// Asks Explorer itself to open Start (WM_SYSCOMMAND/SC_TASKLIST). Prefers the taskbar
    /// on <paramref name="targetMonitorHandle"/> when specified, falling back to the primary
    /// taskbar. Grants Explorer foreground activation rights before posting because a click
    /// on a WS_EX_NOACTIVATE dock leaves last-input ownership with BingLan.
    /// </summary>
    internal static bool PostStartMenuCommand(nint targetMonitorHandle = 0)
    {
        var tray = ResolveTaskbarForMonitor(targetMonitorHandle);
        if (tray == 0)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(tray, out var explorerPid);
        if (explorerPid != 0)
        {
            _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
        }
        return DockNativeMethods.PostMessageW(tray, DockNativeMethods.WmSysCommand, ScTaskList, 0);
    }

    internal static nint ResolveTaskbarForMonitor(nint targetMonitorHandle)
    {
        if (targetMonitorHandle != 0)
        {
            foreach (var bar in BingLan.App.Taskbar.TaskbarAdapter.FindTaskbars())
            {
                if (DockNativeMethods.MonitorFromWindow(bar, DockNativeMethods.MonitorDefaultToNearest) == targetMonitorHandle)
                {
                    return bar;
                }
            }
        }
        return TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
    }

    internal static bool OpenQuickLinkMenu() => SendChord(WindowsKey, 0x58);

    internal static bool OpenQuickSettings() => SendChord(WindowsKey, 0x41);

    // Windows 10 combines notifications and quick actions in Action Center.
    internal static char NotificationCenterKey => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 'N' : 'A';

    internal static bool OpenNotificationCenter() => SendChord(WindowsKey, NotificationCenterKey);

    /// <summary>Opens the Windows "Project" panel (Win+P).</summary>
    internal static bool OpenProjection() => SendChord(WindowsKey, 0x50);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool LockWorkStation();

    /// <summary>Closes the quick settings panel only while it holds the foreground.</summary>
    internal static bool CloseQuickSettings() => IsQuickSettingsForeground() && SendKey(EscapeKey);

    internal static bool DismissForegroundPopupWithEscape(nint popup)
    {
        var foreground = DockNativeMethods.GetForegroundWindow();
        return popup != 0 && (foreground == popup || DockNativeMethods.GetAncestor(foreground, DockNativeMethods.GaRoot) == popup)
            && SendKey(EscapeKey);
    }

    internal static bool HasHeldModifier() =>
        (GetAsyncKeyState(0x10) & 0x8000) != 0
        || (GetAsyncKeyState(0x11) & 0x8000) != 0
        || (GetAsyncKeyState(0x12) & 0x8000) != 0
        || (GetAsyncKeyState(0x5B) & 0x8000) != 0
        || (GetAsyncKeyState(0x5C) & 0x8000) != 0;

    internal static bool HasHeldWindowCloseKey() =>
        HasHeldModifier()
        || (GetAsyncKeyState(0x1B) & 0x8000) != 0
        || (GetAsyncKeyState(0x0D) & 0x8000) != 0
        || (GetAsyncKeyState(0x20) & 0x8000) != 0
        || (GetAsyncKeyState(0x73) & 0x8000) != 0;

    internal static bool IsAnyMouseButtonPressed() =>
        (GetAsyncKeyState(VkLButton) & 0x8000) != 0
        || (GetAsyncKeyState(VkRButton) & 0x8000) != 0
        || (GetAsyncKeyState(VkMButton) & 0x8000) != 0;

    internal static bool IsSystemMenuForeground() =>
        IsOpenSystemMenu(DockNativeMethods.GetForegroundWindow());

    internal static bool IsOpenSystemMenu(nint window) =>
        TryGetSystemMenu(window, out var kind, out var bounds) && ShellSurfaceWindows.IsOpenSystemMenu(kind, bounds);

    internal static bool TryGetSystemMenu(
        nint window,
        out BingLan.Core.Dock.SystemSurfaceKind surfaceKind,
        out BingLan.Core.Dock.PixelRect bounds)
    {
        surfaceKind = BingLan.Core.Dock.SystemSurfaceKind.None;
        bounds = default;
        var name = ClassNameOf(window);
        // Keyboard focus can sit in a XAML child of the native taskbar or tray panel.
        if (name is "Windows.UI.Composition.DesktopWindowContentBridge" or "Windows.UI.Input.InputSite.WindowClass")
        {
            window = DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRoot);
            name = ClassNameOf(window);
        }
        if (!ShellSurfaceWindows.IsTaskbar(name) && !ShellSurfaceWindows.IsSystemPanelClass(name)
            && !IsTaskbarPopupClass(name)) return false;
        if (ProcessNameOf(window) is not { } processName)
        {
            return false;
        }

        surfaceKind = ReadSystemSurface(window, name, processName);
        // Keep passive shell windows out of ordinary foreground overlap checks too.
        if (surfaceKind == SystemSurfaceKind.PassiveShellWindow) return true;
        if (surfaceKind == BingLan.Core.Dock.SystemSurfaceKind.None)
        {
            return false;
        }

        if ((surfaceKind is BingLan.Core.Dock.SystemSurfaceKind.Taskbar or BingLan.Core.Dock.SystemSurfaceKind.TaskbarPopup)
            && (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsWindowCloaked(window)
                || (surfaceKind == SystemSurfaceKind.Taskbar && Taskbar.TaskbarVisibilityMask.IsMasked(window))))
        {
            return true;
        }

        if ((surfaceKind == BingLan.Core.Dock.SystemSurfaceKind.TaskbarPopup
            && DockNativeMethods.DwmGetWindowAttribute(
                window, DockNativeMethods.DwmwaExtendedFrameBounds, out DockNativeMethods.NativeRect rect,
                Marshal.SizeOf<DockNativeMethods.NativeRect>()) == 0)
            || DockNativeMethods.GetWindowRect(window, out rect))
        {
            bounds = new BingLan.Core.Dock.PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        return true;
    }

    internal static bool IsStartMenuForeground()
    {
        var window = DockNativeMethods.GetForegroundWindow();
        var name = ClassNameOf(window);
        return ProcessNameOf(window) is { } processName && IsStartMenuSurface(name, processName)
            && ReadSystemSurface(window, name, processName) == SystemSurfaceKind.GlobalSystemMenu;
    }

    /// <summary>
    /// The Start menu is a CoreWindow of StartMenuExperienceHost (or SearchHost on
    /// Windows 11 24H2+, or ShellExperienceHost on older builds); classic/third-party
    /// menus hosted by explorer use DV2ControlHost or OpenShellMenu.CMenuContainer.
    /// </summary>
    internal static bool IsStartMenuSurface(string className, string processName) =>
        BingLan.Core.Dock.ShellSurfaceWindows.IsStartMenu(className, processName);

    internal static bool IsQuickSettingsForeground()
    {
        var window = DockNativeMethods.GetForegroundWindow();
        return ClassNameOf(window) == QuickSettingsClass && IsQuickSettingsProcess(ProcessNameOf(window));
    }

    /// <summary>
    /// Whether a quick settings host window is shown. ShellHost keeps the window while the
    /// panel is closed, so a cloaked or empty window does not count.
    /// </summary>
    internal static bool IsQuickSettingsVisible()
    {
        var found = false;
        NativeMethods.EnumWindows((window, _) =>
        {
            if (!NativeMethods.IsWindowVisible(window) || ClassNameOf(window) != QuickSettingsClass
                || NativeMethods.IsWindowCloaked(window)
                || !DockNativeMethods.GetWindowRect(window, out var rect)
                || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
            found = IsQuickSettingsProcess(ProcessNameOf(window));
            return !found;
        }, 0);
        return found;
    }

    private static bool IsQuickSettingsProcess(string? processName) =>
        processName is "ShellHost" or "ShellExperienceHost";

    /// <summary>
    /// UIPI blocks or drops input injected toward a higher-integrity foreground window
    /// (Task Manager, apps run as administrator); SendInput returns 0 under UIPI on
    /// Windows 11, and SetForegroundWindow/ShowWindowAsync also fail across integrity
    /// levels. An elevated BingLan is not affected.
    /// </summary>
    internal static bool IsForegroundElevated() =>
        GetForegroundElevationStatus() != WindowElevationStatus.Normal;

    internal static WindowElevationStatus GetForegroundElevationStatus() =>
        GetWindowElevationStatus(DockNativeMethods.GetForegroundWindow());

    internal static bool IsTaskbarElevated()
    {
        var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        return tray != 0 && GetWindowElevationStatus(tray) != WindowElevationStatus.Normal;
    }

    internal static bool IsWindowElevated(nint window) =>
        GetWindowElevationStatus(window) != WindowElevationStatus.Normal;

    internal static WindowElevationStatus GetWindowElevationStatus(nint window)
    {
        if (Environment.IsPrivilegedProcess || window == 0)
        {
            return WindowElevationStatus.Normal;
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || processId == (uint)Environment.ProcessId)
        {
            return WindowElevationStatus.Normal;
        }

        return QueryProcessElevationStatus(processId);
    }

    /// <summary>
    /// Reads whether the desktop shell (Explorer) itself is elevated, independent of
    /// whether BingLan is currently elevated (used to avoid false warnings when UAC is off).
    /// Returns <see cref="WindowElevationStatus.Unknown"/> when Explorer cannot be queried.
    /// </summary>
    internal static WindowElevationStatus GetExplorerElevationStatus()
    {
        var shellWindow = DockNativeMethods.GetShellWindow();
        if (shellWindow == 0)
        {
            shellWindow = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        }
        if (shellWindow == 0)
        {
            return WindowElevationStatus.Unknown;
        }

        NativeMethods.GetWindowThreadProcessId(shellWindow, out var processId);
        if (processId == 0)
        {
            return WindowElevationStatus.Unknown;
        }

        return QueryProcessElevationStatus(processId);
    }

    internal static bool IsExplorerElevated() =>
        GetExplorerElevationStatus() == WindowElevationStatus.Elevated;

    // Moving an existing window needs a confirmed result, even when BingLan itself is elevated.
    internal static WindowElevationStatus QueryProcessElevationStatus(uint processId, bool requireVerification = false)
    {
        var process = DockNativeMethods.OpenProcess(DockNativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return requireVerification || Marshal.GetLastWin32Error() == ErrorAccessDenied
                ? WindowElevationStatus.Unknown
                : WindowElevationStatus.Normal;
        }
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token))
            {
                // Protected or higher-integrity processes may refuse token queries;
                // report Unknown rather than claiming administrator privileges outright.
                return requireVerification || Marshal.GetLastWin32Error() == ErrorAccessDenied
                    ? WindowElevationStatus.Unknown
                    : WindowElevationStatus.Normal;
            }
            try
            {
                if (!GetTokenInformation(token, TokenElevationClass, out var elevated, sizeof(int), out _))
                {
                    return WindowElevationStatus.Unknown;
                }
                return elevated != 0
                    ? WindowElevationStatus.Elevated
                    : WindowElevationStatus.Normal;
            }
            finally
            {
                DockNativeMethods.CloseHandle(token);
            }
        }
        finally
        {
            DockNativeMethods.CloseHandle(process);
        }
    }

    /// <summary>
    /// Runs <see cref="TryLaunchUnelevatedViaExplorer"/> on a dedicated STA thread with a bounded
    /// timeout so a busy Explorer never stalls the WPF UI thread.
    /// </summary>
    internal static async Task<bool> TryLaunchUnelevatedViaExplorerAsync(
        string executablePath,
        string? arguments = null,
        int timeoutMs = 5000)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.TrySetResult(TryLaunchUnelevatedViaExplorer(executablePath, arguments));
            }
            catch
            {
                completion.TrySetResult(false);
            }
        })
        {
            IsBackground = true,
            Name = "BingLan.UnelevatedShellLaunch"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        var finished = await Task.WhenAny(completion.Task, Task.Delay(timeoutMs));
        return ReferenceEquals(finished, completion.Task) && await completion.Task;
    }

    /// <summary>
    /// Asks the non-elevated desktop Explorer shell to start <paramref name="executablePath"/>
    /// via <c>IShellWindows</c> → <c>IShellBrowser</c> → <c>IShellView</c> → <c>IShellDispatch2.ShellExecute</c>.
    /// </summary>
    internal static bool TryLaunchUnelevatedViaExplorer(string executablePath, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        object? shellWindows = null;
        object? desktopDispatch = null;
        object? shellBrowser = null;
        object? shellView = null;
        object? backgroundDispatch = null;
        object? shellApplication = null;
        try
        {
            var shellWindowsType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
            if (shellWindowsType is null)
            {
                return false;
            }

            shellWindows = Activator.CreateInstance(shellWindowsType);
            if (shellWindows is null)
            {
                return false;
            }

            const int swcDesktop = 0x08;
            const int swfoNeedDispatch = 0x01;
            const int csidlDesktop = 0x0000;
            var findArgs = new object?[] { csidlDesktop, null, swcDesktop, 0, swfoNeedDispatch };
            var findModifiers = new[] { new ParameterModifier(5) };
            findModifiers[0][0] = true;
            findModifiers[0][1] = true;
            findModifiers[0][3] = true;
            desktopDispatch = shellWindowsType.InvokeMember(
                "FindWindowSW",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shellWindows,
                args: findArgs,
                modifiers: findModifiers,
                culture: null,
                namedParameters: null);
            if (desktopDispatch is not IComServiceProvider serviceProvider)
            {
                return false;
            }

            var topLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var shellBrowserIid = typeof(IComShellBrowser).GUID;
            if (serviceProvider.QueryService(ref topLevelBrowser, ref shellBrowserIid, out shellBrowser) != 0
                || shellBrowser is not IComShellBrowser browser)
            {
                return false;
            }

            if (browser.QueryActiveShellView(out shellView) != 0 || shellView is not IComShellView view)
            {
                return false;
            }

            const uint svgioBackground = 0x00000000;
            var dispatchIid = new Guid("00020400-0000-0000-C000-000000000046");
            if (view.GetItemObject(svgioBackground, ref dispatchIid, out backgroundDispatch) != 0
                || backgroundDispatch is null)
            {
                return false;
            }

            shellApplication = backgroundDispatch.GetType().InvokeMember(
                "Application",
                BindingFlags.GetProperty,
                binder: null,
                target: backgroundDispatch,
                args: null);
            if (shellApplication is null)
            {
                return false;
            }

            var workingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty;
            shellApplication.GetType().InvokeMember(
                "ShellExecute",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shellApplication,
                args: [executablePath, arguments ?? string.Empty, workingDirectory, "open", 1]);
            return true;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or TargetInvocationException or UnauthorizedAccessException or MissingMethodException)
        {
            Debug.WriteLine($"经资源管理器以普通权限启动失败：{exception}");
            return false;
        }
        finally
        {
            ReleaseCom(shellApplication);
            ReleaseCom(backgroundDispatch);
            ReleaseCom(shellView);
            ReleaseCom(shellBrowser);
            ReleaseCom(desktopDispatch);
            ReleaseCom(shellWindows);
        }
    }

    private static void ReleaseCom(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppvObject);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComShellBrowser
    {
        [PreserveSig] int GetWindow(out nint phwnd);
        [PreserveSig] int ContextSensitiveHelp(bool fEnterMode);
        [PreserveSig] int InsertMenusSB(nint hmenuShared, nint lpMenuWidths);
        [PreserveSig] int SetMenuSB(nint hmenuShared, nint holemenuRes, nint hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(nint hmenuShared);
        [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string pszStatusText);
        [PreserveSig] int EnableModelessSB(bool fEnable);
        [PreserveSig] int TranslateAcceleratorSB(nint lpmsg, ushort wID);
        [PreserveSig] int BrowseObject(nint pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out nint ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out nint lphwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, nint wParam, nint lParam, out nint pret);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object? ppshv);
    }

    [ComImport]
    [Guid("000214E3-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComShellView
    {
        [PreserveSig] int GetWindow(out nint phwnd);
        [PreserveSig] int ContextSensitiveHelp(bool fEnterMode);
        [PreserveSig] int TranslateAccelerator(nint lpmsg);
        [PreserveSig] int EnableModeless(bool fEnable);
        [PreserveSig] int UIActivate(uint uState);
        [PreserveSig] int Refresh();
        [PreserveSig] int CreateViewWindow(nint psvPrevious, nint pfs, nint psb, nint prcView, out nint phWnd);
        [PreserveSig] int DestroyViewWindow();
        [PreserveSig] int GetCurrentInfo(nint lpfs);
        [PreserveSig] int AddPropertySheetPages(uint dwReserved, nint pfn, nint lparam);
        [PreserveSig] int SaveViewState();
        [PreserveSig] int SelectItem(nint pidlItem, uint uFlags);
        [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);
    }

    internal static string ClassNameOf(nint window) =>
        DockNativeMethods.ReadClassName(window, stackalloc char[128]).ToString();

    internal static string? ProcessNameOf(nint window)
    {
        try
        {
            NativeMethods.GetWindowThreadProcessId(window, out var processId);
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    internal static BingLan.Core.Dock.SystemSurfaceKind ClassifySystemMenu(string className, string processName) =>
        BingLan.Core.Dock.ShellSurfaceWindows.ClassifySystemMenu(className, processName);

    internal static SystemSurfaceKind ReadSystemSurface(nint window, string name, string processName)
    {
        var overflow = ShellSurfaceWindows.IsTrayOverflow(name);
        if (!overflow && !ShellSurfaceWindows.IsSharedShellWindow(name, processName))
            return ClassifySystemMenu(name, processName);

        if (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsWindowCloaked(window)
            || !DockNativeMethods.GetWindowRect(window, out var rect)
            || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return ShellSurfaceWindows.ClassifySystemMenu(name, processName, isPresented: false);

        if (overflow) return ClassifySystemMenu(name, processName);
        var caption = new StringBuilder(64);
        DockNativeMethods.GetWindowTextW(window, caption, caption.Capacity);
        return ShellSurfaceWindows.ClassifySystemMenu(name, processName, caption.ToString());
    }

    internal static bool IsSystemMenu(string className, string processName) =>
        ClassifySystemMenu(className, processName) != BingLan.Core.Dock.SystemSurfaceKind.None;

    internal static bool IsExplorerTaskbarPopup(nint window, ReadOnlySpan<char> className) =>
        IsTaskbarPopupClass(className) && BingLan.Core.Dock.ShellSurfaceWindows.IsExplorer(ProcessNameOf(window));

    /// <summary>Captures currently visible Explorer taskbar popups so a newly opened flyout can be distinguished.</summary>
    internal static HashSet<nint> SnapshotVisibleExplorerTaskbarPopups()
    {
        var popups = new HashSet<nint>();
        NativeMethods.EnumWindows((window, _) =>
        {
            if (IsVisibleExplorerTaskbarPopup(window))
            {
                popups.Add(window);
            }
            return true;
        }, 0);
        return popups;
    }

    /// <summary>
    /// Finds a newly opened visible Explorer taskbar popup (such as the Win+X quick-link menu)
    /// that was not present in <paramref name="excluded"/>.
    /// </summary>
    internal static bool TryGetVisibleExplorerTaskbarPopup(out nint popup, IReadOnlySet<nint>? excluded = null)
    {
        nint found = 0;
        NativeMethods.EnumWindows((window, _) =>
        {
            if (!IsVisibleExplorerTaskbarPopup(window))
            {
                return true;
            }

            if (excluded is not null && excluded.Contains(window))
            {
                return true;
            }

            found = window;
            return false;
        }, 0);
        popup = found;
        return popup != 0;
    }

    internal static bool IsTopmost(nint window) =>
        window != 0
        && DockNativeMethods.IsWindow(window)
        && (NativeMethods.GetExStyleOf(window) & NativeMethods.WsExTopmost) != 0;

    internal static bool RestoreNoTopmost(
        nint window,
        uint expectedThreadId = 0,
        uint expectedProcessId = 0,
        string? expectedClassName = null)
    {
        if (window == 0 || !DockNativeMethods.IsWindow(window))
        {
            return false;
        }

        if (expectedProcessId != 0)
        {
            var threadId = NativeMethods.GetWindowThreadProcessId(window, out var processId);
            if (processId != expectedProcessId || (expectedThreadId != 0 && threadId != expectedThreadId))
            {
                return false;
            }
        }

        if (!string.IsNullOrEmpty(expectedClassName)
            && !string.Equals(ClassNameOf(window), expectedClassName, StringComparison.Ordinal))
        {
            return false;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        return NativeMethods.SetWindowPos(window, DockNativeMethods.HwndNoTopmost, 0, 0, 0, 0, flags);
    }

    internal static bool TryCapturePopupIdentity(
        nint window,
        out uint threadId,
        out uint processId,
        out string className)
    {
        threadId = NativeMethods.GetWindowThreadProcessId(window, out processId);
        className = threadId != 0 && processId != 0 ? ClassNameOf(window) : string.Empty;
        return threadId != 0 && processId != 0 && !string.IsNullOrEmpty(className);
    }

    internal static bool IsSameVisibleExplorerTaskbarPopup(
        nint window,
        uint expectedThreadId,
        uint expectedProcessId,
        string expectedClassName)
    {
        if (expectedThreadId == 0 || expectedProcessId == 0 || string.IsNullOrEmpty(expectedClassName))
        {
            return false;
        }

        return NativeMethods.GetWindowThreadProcessId(window, out var processId) == expectedThreadId
            && processId == expectedProcessId
            && string.Equals(ClassNameOf(window), expectedClassName, StringComparison.Ordinal)
            && IsVisibleExplorerTaskbarPopup(window);
    }

    internal static bool IsVisibleExplorerTaskbarPopup(nint window)
    {
        if (window == 0
            || !DockNativeMethods.IsWindow(window)
            || !NativeMethods.IsWindowVisible(window)
            || NativeMethods.IsWindowCloaked(window))
        {
            return false;
        }

        if (!IsExplorerTaskbarPopup(window, ClassNameOf(window)))
        {
            return false;
        }

        return DockNativeMethods.GetWindowRect(window, out var rect)
            && rect.Right > rect.Left
            && rect.Bottom > rect.Top;
    }

    /// <summary>
    /// Promotes an Explorer popup to the top of the topmost band so a topmost dock does not
    /// paint over a Win+X flyout while it stays open.
    /// </summary>
    internal static bool RaiseAboveTopmost(nint window)
    {
        if (window == 0 || !DockNativeMethods.IsWindow(window))
        {
            return false;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        return NativeMethods.SetWindowPos(window, DockNativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
    }

    private static bool IsTaskbarPopupClass(ReadOnlySpan<char> className) =>
        BingLan.Core.Dock.ShellSurfaceWindows.IsTaskbarPopup(className);

    internal static bool SendChord(ushort modifier, ushort key) => SendChord([modifier], key);

    internal static bool SendChord(ushort[] modifiers, ushort key)
    {
        // Do not release a modifier the user is holding, or turn a modified click
        // into another shortcut. Entry points send documented Windows shortcuts or an
        // app's own registered hotkey.
        if (HasHeldModifier())
        {
            return false;
        }
        Input Key(ushort key, bool up = false) => new()
        {
            Type = InputKeyboard,
            Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = key, Flags = up ? KeyUp : 0 } }
        };
        var releases = new[] { Key(key, true) }
            .Concat(modifiers.Reverse().Select(modifier => Key(modifier, true)))
            .ToArray();
        var inputs = modifiers.Select(modifier => Key(modifier))
            .Append(Key(key))
            .Concat(releases)
            .ToArray();
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent > 0 && sent < inputs.Length)
        {
            _ = SendInput((uint)releases.Length, releases, Marshal.SizeOf<Input>());
        }
        if (sent != inputs.Length) Debug.WriteLine($"SendInput 未完整发送：{sent}/{inputs.Length} error={Marshal.GetLastWin32Error()}");
        return sent == inputs.Length;
    }

    private static bool SendKey(ushort key)
    {
        if (HasHeldModifier()) return false;
        var inputs = new[]
        {
            new Input { Type = InputKeyboard, Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = key } } },
            new Input { Type = InputKeyboard, Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = key, Flags = KeyUp } } }
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }
}
