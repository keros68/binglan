using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using BingLan.App.Interop;

namespace BingLan.App.Services;

internal enum ShellSurfaceResult
{
    Opened,
    Failed,
    /// <summary>An elevated window is in front, so injected shortcuts would be dropped.</summary>
    ElevatedForeground
}

/// <summary>Opens Windows-owned surfaces without hosting or moving their controls.</summary>
internal static class ShellSurfaceService
{
    // A click outside the panel can dismiss it just before the button handler runs;
    // treat that click as "close" instead of reopening the panel.
    private const long RecentCloseMs = 400;
    private static int _openingTray;
    private static int _openingKeyboardSurface;
    private static int _openingStart;
    private static int _openingShutdownDialog;
    private static int _watchingQuickSettings;
    private static long _quickSettingsClosedAt;

    internal static Func<Task<Taskbar.TaskbarFullHideController.Reveal?>>? PrepareTaskbar { get; set; }
    internal static Func<Task<Taskbar.TaskbarFullHideController.Reveal?>>? PrepareQuickLinkMenu { get; set; }
    internal static Func<Task<Taskbar.TaskbarFullHideController.Reveal?>>? PrepareHiddenTaskbarInput { get; set; }

    internal static Task<Taskbar.TaskbarFullHideController.Reveal?> RevealTaskbarAsync() =>
        PrepareTaskbar?.Invoke() ?? Task.FromResult<Taskbar.TaskbarFullHideController.Reveal?>(null);

    internal static Task<Taskbar.TaskbarFullHideController.Reveal?> PrepareHiddenTaskbarInputAsync() =>
        PrepareHiddenTaskbarInput?.Invoke() ?? Task.FromResult<Taskbar.TaskbarFullHideController.Reveal?>(null);

    /// <summary>
    /// Minimizes every window to show the desktop, or brings them back, the same as the
    /// taskbar's corner and Win+D. The shell's own command needs no key injection, so it
    /// also works while an elevated window is in front; Win+D is the fallback.
    /// </summary>
    internal static async Task<bool> ToggleDesktopAsync()
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is not null && Activator.CreateInstance(type) is { } shell)
            {
                try
                {
                    type.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
                    return true;
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
                }
            }
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException
            or System.Reflection.TargetInvocationException or InvalidCastException)
        {
            Debug.WriteLine($"Shell.Application 显示桌面失败，改用 Win+D：{exception.Message}");
        }
        return await RunWhenModifiersReleasedAsync(ShellSurfaceNativeMethods.ShowDesktop);
    }

    internal static async Task<ShellSurfaceResult> OpenStartMenuAsync()
    {
        if (Interlocked.CompareExchange(ref _openingStart, 1, 0) != 0) return ShellSurfaceResult.Opened;
        try
        {
            using var reveal = await RevealTaskbarAsync();
            if (reveal is { Ready: false }) return ShellSurfaceResult.Failed;
            if (ShellSurfaceNativeMethods.PostStartMenuCommand())
            {
                for (var check = 0; check < 16; check++)
                {
                    await Task.Delay(50);
                    if (ShellSurfaceNativeMethods.IsStartMenuForeground()) return ShellSurfaceResult.Opened;
                }
                Debug.WriteLine("开始菜单消息未确认，改用 UIA 开始按钮或 Ctrl+Esc");
            }
            if (ShellSurfaceNativeMethods.IsStartMenuForeground()) return ShellSurfaceResult.Opened;

            if (!ShellSurfaceNativeMethods.IsTaskbarElevated())
            {
                var (invoked, alreadyOpen) = await Task.Run(TryInvokeStartButton);
                if (alreadyOpen || ShellSurfaceNativeMethods.IsStartMenuForeground()) return ShellSurfaceResult.Opened;
                if (invoked)
                {
                    for (var check = 0; check < 12; check++)
                    {
                        await Task.Delay(50);
                        if (ShellSurfaceNativeMethods.IsStartMenuForeground()) return ShellSurfaceResult.Opened;
                    }
                    if (await Task.Run(IsStartButtonToggledOn)) return ShellSurfaceResult.Opened;
                }
            }

            if (ShellSurfaceNativeMethods.IsTaskbarElevated() || ShellSurfaceNativeMethods.IsForegroundElevated())
            {
                return ShellSurfaceResult.ElevatedForeground;
            }

            if (await RunWhenModifiersReleasedAsync(ShellSurfaceNativeMethods.OpenStartMenu))
            {
                return ShellSurfaceResult.Opened;
            }

            return ShellSurfaceNativeMethods.IsTaskbarElevated() || ShellSurfaceNativeMethods.IsForegroundElevated()
                ? ShellSurfaceResult.ElevatedForeground
                : ShellSurfaceResult.Failed;
        }
        finally
        {
            Volatile.Write(ref _openingStart, 0);
        }
    }

    internal static Task<ShellSurfaceResult> OpenQuickLinkMenuAsync() =>
        OpenKeyboardSurfaceAsync(
            ShellSurfaceNativeMethods.OpenQuickLinkMenu,
            PrepareQuickLinkMenu ?? PrepareTaskbar);

    internal static Task<ShellSurfaceResult> OpenTaskViewAsync() =>
        OpenKeyboardSurfaceAsync(ShellSurfaceNativeMethods.OpenTaskView);

    /// <summary>Opens the Windows action picker; Windows waits for the user's confirmation.</summary>
    internal static async Task<bool> OpenShutdownDialogAsync()
    {
        if (Interlocked.CompareExchange(ref _openingShutdownDialog, 1, 0) != 0) return true;
        try
        {
            // Shell may keep this COM call active while its dialog is open.
            return await Task.Run(() =>
            {
                object? shell = null;
                try
                {
                    var type = Type.GetTypeFromProgID("Shell.Application");
                    if (type is null || (shell = Activator.CreateInstance(type)) is null) return false;
                    type.InvokeMember("ShutdownWindows", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
                    return true;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Debug.WriteLine($"Shell.Application 关机对话框打开失败：{exception.Message}");
                    return false;
                }
                finally
                {
                    if (shell is not null) Marshal.FinalReleaseComObject(shell);
                }
            });
        }
        finally
        {
            Volatile.Write(ref _openingShutdownDialog, 0);
        }
    }

    private static async Task<ShellSurfaceResult> OpenKeyboardSurfaceAsync(
        Func<bool> open,
        Func<Task<Taskbar.TaskbarFullHideController.Reveal?>>? prepareTaskbar = null)
    {
        if (Interlocked.CompareExchange(ref _openingKeyboardSurface, 1, 0) != 0) return ShellSurfaceResult.Opened;
        try
        {
            if (ShellSurfaceNativeMethods.IsForegroundElevated()) return ShellSurfaceResult.ElevatedForeground;
            using var reveal = await (prepareTaskbar ?? RevealTaskbarAsync)();
            if (reveal is { Ready: false }) return ShellSurfaceResult.Failed;
            return await RunWhenModifiersReleasedAsync(open)
                ? ShellSurfaceResult.Opened
                : ShellSurfaceResult.Failed;
        }
        finally
        {
            Volatile.Write(ref _openingKeyboardSurface, 0);
        }
    }

    /// <summary>
    /// Shift+F10 or a modified click can still be held when WPF raises the request. Wait
    /// briefly; if the user keeps holding a modifier, ignore the request quietly rather
    /// than turn it into another shortcut or report a failure.
    /// </summary>
    private static async Task<bool> RunWhenModifiersReleasedAsync(Func<bool> action)
    {
        for (var attempt = 0; attempt < 10 && ShellSurfaceNativeMethods.HasHeldModifier(); attempt++)
        {
            await Task.Delay(50);
        }
        return ShellSurfaceNativeMethods.HasHeldModifier() || action();
    }

    internal static async Task<bool> OpenQuickSettingsAsync(string fallbackUri)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return await OpenTraySurfaceAsync(IsQuickSettingsButton, fallbackUri);
        }
        if (Interlocked.CompareExchange(ref _openingTray, 1, 0) != 0) return true;
        try
        {
            using var reveal = await RevealTaskbarAsync();
            if (reveal is { Ready: false }) return OpenSettings(fallbackUri);
            return await Task.Run(async () =>
            {
                // The top bar never takes activation, so an open panel keeps the
                // foreground: a second click closes it like the native tray button.
                if (ShellSurfaceNativeMethods.IsQuickSettingsForeground())
                {
                    ShellSurfaceNativeMethods.CloseQuickSettings();
                    return true;
                }
                if (Environment.TickCount64 - Interlocked.Read(ref _quickSettingsClosedAt) < RecentCloseMs) return true;
                // Win+A works even when auto-hide removes the taskbar's UIA buttons.
                // Input acceptance alone is not proof that the panel opened.
                var injected = !ShellSurfaceNativeMethods.IsForegroundElevated()
                    && ShellSurfaceNativeMethods.OpenQuickSettings();
                if (injected)
                {
                    if (await WaitForQuickSettingsAsync()) return true;
                    // The tray button is a toggle: invoking it now would close a panel
                    // that opened without being detected, then open Settings on top.
                    Debug.WriteLine("快速设置未确认出现，回退设置页");
                }
                else if (TryInvokeTrayButton(IsQuickSettingsButton, () => !IsQuickSettingsOpen())
                         && await WaitForQuickSettingsAsync())
                {
                    return true;
                }
                return IsQuickSettingsOpen() || OpenSettings(fallbackUri);
            });
        }
        finally
        {
            Volatile.Write(ref _openingTray, 0);
        }
    }

    internal static Task<bool> OpenInputMethodAsync() =>
        OpenTraySurfaceAsync(IsInputMethodButton, "ms-settings:keyboard");

    internal static bool OpenInputMethodSettings() =>
        OpenSettings("ms-settings:keyboard");

    internal static bool OpenSystemSettings(string uri) =>
        OpenSettings(uri);

    internal static bool IsStartButton(string id, string className) =>
        id == "StartButton" || className == "Start";

    // Explorer's control classes are implementation details. Match the known quick-
    // settings buttons only; an unknown tree falls back to the requested Settings page.
    // In particular, OmniButtonLeft/Right open the calendar/notifications, not settings.
    internal static bool IsQuickSettingsButton(string id, string className, string name) =>
        id == "SystemTrayIcon"
        && className is "SystemTray.OmniButton" or "SystemTray.OmniButtonCenter";

    // The IME mode icon also looks like an input indicator, but invoking it toggles
    // Chinese/English instead of opening the layout picker. Do not infer from its name.
    internal static bool IsInputMethodButton(string id, string className, string name) =>
        id == "InputIndicatorButton";

    internal static bool IsQuickSettingsSurface(string id, string className, string processName) =>
        (id == "ControlCenterRegion" || className == "ControlCenterWindow")
        && processName is "ShellHost" or "ShellExperienceHost";

    private static async Task<bool> WaitForQuickSettingsAsync()
    {
        // Bound this user-triggered check; no resident polling or cached Shell objects.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(100);
            if (!IsQuickSettingsOpen()) continue;
            WatchQuickSettings();
            return true;
        }
        return false;
    }

    // Native window state first; the UIA focus chain stays as the verified fallback.
    private static bool IsQuickSettingsOpen() =>
        ShellSurfaceNativeMethods.IsQuickSettingsForeground()
        || ShellSurfaceNativeMethods.IsQuickSettingsVisible()
        || IsQuickSettingsFocused();

    /// <summary>
    /// Watches only the panel this service just opened, and only until it loses the
    /// foreground, to record when it closed. No watcher runs while the panel is closed.
    /// </summary>
    private static void WatchQuickSettings()
    {
        if (Interlocked.CompareExchange(ref _watchingQuickSettings, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                for (var check = 0; check < 3000 && ShellSurfaceNativeMethods.IsQuickSettingsForeground(); check++)
                {
                    await Task.Delay(100);
                }
                Interlocked.Exchange(ref _quickSettingsClosedAt, Environment.TickCount64);
            }
            finally
            {
                Volatile.Write(ref _watchingQuickSettings, 0);
            }
        });
    }

    private static bool IsQuickSettingsFocused()
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            for (var depth = 0; element is not null && depth < 12; depth++)
            {
                var current = element.Current;
                if (current.AutomationId == "ControlCenterRegion" || current.ClassName == "ControlCenterWindow")
                {
                    using var process = Process.GetProcessById(current.ProcessId);
                    return !current.IsOffscreen && IsQuickSettingsSurface(current.AutomationId, current.ClassName, process.ProcessName);
                }
                element = TreeWalker.RawViewWalker.GetParent(element);
            }
        }
        catch (Exception exception) when (exception is ElementNotAvailableException
            or InvalidOperationException or COMException or ArgumentException or Win32Exception)
        {
            Debug.WriteLine($"快速设置状态不可用：{exception.Message}");
        }
        return false;
    }

    private static async Task<bool> OpenTraySurfaceAsync(
        Func<string, string, string, bool> matches, string fallbackUri)
    {
        // A single UIA walk serves this user action. Repeated clicks while it runs
        // are ignored, rather than queuing toggles or starting concurrent COM walks.
        if (Interlocked.CompareExchange(ref _openingTray, 1, 0) != 0)
        {
            return true;
        }
        try
        {
            return await Task.Run(() => TryInvokeTrayButton(matches)) || OpenSettings(fallbackUri);
        }
        finally
        {
            Volatile.Write(ref _openingTray, 0);
        }
    }

    private static AutomationElement? FindStartButtonElement()
    {
        var taskbar = AutomationElement.RootElement.FindFirst(
            TreeScope.Children,
            new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
        if (taskbar is null)
        {
            return null;
        }

        foreach (AutomationElement button in taskbar.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
        {
            var current = button.Current;
            if (IsStartButton(current.AutomationId, current.ClassName) && current.IsEnabled)
            {
                return button;
            }
        }

        return null;
    }

    private static (bool Invoked, bool AlreadyOpen) TryInvokeStartButton()
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var button = FindStartButtonElement();
                if (button is null)
                {
                    return (false, false);
                }

                var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
                if (tray != 0)
                {
                    DockNativeMethods.GetWindowThreadProcessId(tray, out var explorerPid);
                    if (explorerPid != 0)
                    {
                        _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
                    }
                }

                if (button.TryGetCurrentPattern(TogglePattern.Pattern, out var togglePattern)
                    && togglePattern is TogglePattern toggle)
                {
                    if (toggle.Current.ToggleState == ToggleState.On
                        || ShellSurfaceNativeMethods.IsStartMenuForeground())
                    {
                        return (false, true);
                    }
                    toggle.Toggle();
                    return (true, false);
                }

                if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var invokePattern)
                    && invokePattern is InvokePattern invoke)
                {
                    if (ShellSurfaceNativeMethods.IsStartMenuForeground())
                    {
                        return (false, true);
                    }
                    invoke.Invoke();
                    return (true, false);
                }

                return (false, false);
            }
            catch (Exception exception) when (exception is ElementNotAvailableException
                or ElementNotEnabledException or InvalidOperationException or COMException)
            {
                Debug.WriteLine($"UIA 开始按钮调用不可用：{exception.Message}");
            }
        }

        return (false, false);
    }

    private static bool IsStartButtonToggledOn()
    {
        try
        {
            var button = FindStartButtonElement();
            return button is not null
                && button.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern)
                && pattern is TogglePattern toggle
                && toggle.Current.ToggleState == ToggleState.On;
        }
        catch (Exception exception) when (exception is ElementNotAvailableException
            or InvalidOperationException or COMException)
        {
            return false;
        }
    }

    private static bool TryInvokeTrayButton(Func<string, string, string, bool> matches, Func<bool>? stillWanted = null)
    {
        // Re-read after an Explorer rebuild; there is no resident polling or cached UIA element.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var taskbar = AutomationElement.RootElement.FindFirst(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
                if (taskbar is null)
                {
                    return false;
                }
                foreach (AutomationElement button in taskbar.FindAll(TreeScope.Descendants,
                             new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                {
                    if (matches(button.Current.AutomationId, button.Current.ClassName, button.Current.Name)
                        && button.Current.IsEnabled
                        && button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                        && pattern is InvokePattern invoke)
                    {
                        // Re-check just before the toggle; a late panel must not be closed.
                        if (stillWanted is not null && !stillWanted()) return true;
                        invoke.Invoke();
                        return true;
                    }
                }
                return false;
            }
            catch (Exception exception) when (exception is ElementNotAvailableException
                or ElementNotEnabledException or InvalidOperationException or COMException)
            {
                Debug.WriteLine($"系统面板入口不可用：{exception.Message}");
            }
        }
        return false;
    }

    private static bool OpenSettings(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine($"系统设置无法打开：{exception.Message}");
            return false;
        }
    }
}
