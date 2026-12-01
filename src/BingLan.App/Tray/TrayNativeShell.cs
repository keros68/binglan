using System.IO;
using System.Runtime.InteropServices;
using BingLan.App.Interop;

namespace BingLan.App.Tray;

/// <summary>
/// Windows 10 原生托盘折叠区交互。
///
/// 原理（与 Win10 Explorer 自身行为完全一致）：
/// 1. Win10 没有 Win11 的 UIA NotifyItemIcon/NotifyIconSettings 托盘接口，托盘图标本质是
///    应用通过 Shell_NotifyIcon 注册到 Explorer 的 {hWnd, uID, uCallbackMessage}。
/// 2. 实验结论（%TEMP%\binglan_tray.log）：Explorer 只派发"用户亲手点击"，
///    合成消息、SendInput 真实注入、UIA Invoke 全部被忽略 → 与其自绘托盘面板再合成点击，
///    不如把 Explorer 自己的原生折叠区（NotifyIconOverflowWindow）展开到顶栏"托盘"按钮旁，
///    让用户亲手点击真实图标：Explorer 命中按钮后自行派发回调给应用（版本语义、坐标、
///    前台授权全部由系统处理，提权应用也有效）。
/// 3. 折叠区内容尺寸用 TB_GETBUTTON/TB_GETITEMRECT（跨进程读 Explorer，Win10 有效，
///    Win11 22H2+ 被 UIPI 禁用）从工具栏按钮矩形读出。
/// 4. WH_MOUSE_LL 低级鼠标钩子实现原生式关闭：点击折叠区以外的任何区域（含其他窗口、
///    桌面）自动收起；点击折叠区内部和所属顶栏不收起（顶栏小三角由它自己的开合逻辑处理）。
/// </summary>
internal static class TrayNativeShell
{
    private const uint TBGetButton = 0x0417;       // WM_USER+23
    private const uint TBButtonCount = 0x0418;     // WM_USER+24
    private const uint TBGetItemRect = 0x041D;     // WM_USER+29
    private const uint SmToAbortIfHung = 0x0002;
    private const uint ProcessVmOperation = 0x0008;
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessVmWrite = 0x0020;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint MemRelease = 0x8000;
    private const uint PageReadWrite = 0x04;

    /// <summary>展开折叠区时所属的窗口（顶栏）：点击它不算"点外面"，由它自己的开合逻辑处理。</summary>
    internal static nint FlyoverOwnerWindow { get; set; }

    /// <summary>折叠区当前是否可见（顶栏按钮开合切换用）。</summary>
    internal static bool IsFlyoverVisible
    {
        get
        {
            var ov = Native.FindWindowW("NotifyIconOverflowWindow", null);
            return ov != 0 && Native.IsWindowVisible(ov);
        }
    }

    internal static void CloseFlyover()
    {
        var ov = Native.FindWindowW("NotifyIconOverflowWindow", null);
        if (ov != 0) ShowWindow(ov, 0);
        UninstallFlyoverClickGuard();
    }

    /// <summary>
    /// 把原生折叠区展开到顶栏"托盘"按钮旁（完全替代自绘托盘面板）。
    /// above=true：折叠区底边贴 edgeY 向上展开；否则顶边贴 edgeY 向下。水平中心对齐 anchorCenterX。
    /// 展开后把前台交给折叠区（与原生飞出行为一致）。收起完全由用户控制：再点一次顶栏托盘小三角，
    /// 点图标/打开菜单/应用抢前台都不会自动关闭。
    /// </summary>
    internal static void OpenNativeFlyoverAt(double anchorCenterX, double edgeY, bool above)
    {
        var logPath = Path.Combine(Path.GetTempPath(), "binglan_tray.log");
        void Log(string msg)
        {
            try { File.AppendAllText(logPath, $"[Flyover] {msg}{Environment.NewLine}"); } catch { }
        }
        try
        {
            var ov = Native.FindWindowW("NotifyIconOverflowWindow", null);
            var tb = ov != 0 ? FindWindowExW(ov, 0, "ToolbarWindow32", null) : 0;
            if (ov == 0 || tb == 0) { Log("折叠区窗口不存在"); return; }
            ShowWindow(ov, 8);   // SW_SHOWNA
            Thread.Sleep(80);
            var (contentW, contentH) = ReadLayoutBounds(tb);
            if (contentW <= 0 || contentH <= 0) { contentW = 250; contentH = 160; }
            contentW += 16;
            contentH += 16;
            var x = (int)(anchorCenterX - contentW / 2.0);
            var y = (int)(above ? edgeY - contentH - 8 : edgeY + 8);
            SetWindowPos(ov, HWND_TOPMOST, x, y, contentW, contentH, 0x0010 | 0x0040);   // NOACTIVATE | SHOWWINDOW
            // 关键：把前台交给折叠区（原生飞出的行为），这样"点外面收起"才成立、也不会闪退
            SetForegroundWindow(ov);
            InstallFlyoverClickGuard(ov);
            StartFlyoverAutoHide(ov);
            Log($"已展开到顶栏旁 ({x},{y}) {contentW}x{contentH} above={above}");
        }
        catch (Exception exception) { Log($"展开失败: {exception.Message}"); }
    }

    private static int _flyoverWatching;
    private static nint _flyoverWindow;
    private static nint _mouseHook;
    private static HookProc? _mouseHookProc;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint SetWindowsHookExW(int idHook, HookProc proc, nint module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern nint GetModuleHandleW(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint childAfter, string? className, string? windowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Win32Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct { public int X, Y; }

    private static bool ContainsPoint(Win32Rect rect, int x, int y) =>
        x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;

    /// <summary>
    /// 装低级鼠标钩子实现原生式关闭：点击折叠区以外的任何区域（含其他窗口、桌面）都收起；
    /// 点击折叠区内部和所属顶栏不收起（顶栏小三角由它自己的开合逻辑处理）。
    /// </summary>
    private static void InstallFlyoverClickGuard(nint ov)
    {
        UninstallFlyoverClickGuard();
        _flyoverWindow = ov;
        _mouseHookProc = FlyoverMouseHook;
        _mouseHook = SetWindowsHookExW(14 /* WH_MOUSE_LL */, _mouseHookProc, GetModuleHandleW(null), 0);
    }

    private static void UninstallFlyoverClickGuard()
    {
        if (_mouseHook != 0)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }
        _mouseHookProc = null;
    }

    private static nint FlyoverMouseHook(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var msg = (uint)wParam;
            // 左键/右键按下（客户区 + 非客户区标题栏）
            if (msg is 0x0201 or 0x0204 or 0x00A1 or 0x00A4)
            {
                var ov = _flyoverWindow != 0 && IsWindow(_flyoverWindow)
                    ? _flyoverWindow
                    : Native.FindWindowW("NotifyIconOverflowWindow", null);
                if (ov == 0 || !Native.IsWindowVisible(ov))
                {
                    UninstallFlyoverClickGuard();   // 折叠区已不在，摘钩子
                }
                else
                {
                    var hs = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
                    GetWindowRect(ov, out var flyoverRect);
                    if (!ContainsPoint(flyoverRect, hs.X, hs.Y))
                    {
                        var owner = FlyoverOwnerWindow;
                        var insideOwner = false;
                        if (owner != 0 && IsWindow(owner))
                        {
                            GetWindowRect(owner, out var ownerRect);
                            insideOwner = ContainsPoint(ownerRect, hs.X, hs.Y);
                        }
                        if (!insideOwner)
                        {
                            ShowWindow(ov, 0);      // 点到折叠区以外 → 收起
                            UninstallFlyoverClickGuard();
                        }
                    }
                }
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    /// <summary>折叠区收起完全由用户控制（再点一次顶栏托盘小三角），点图标/开菜单都不会自动关闭。</summary>
    private static void StartFlyoverAutoHide(nint ov)
    {
        if (Interlocked.Exchange(ref _flyoverWatching, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                // 只兜底：折叠区被 Explorer 销毁/隐藏时结束看护，不主动收起
                while (true)
                {
                    if (!IsWindow(ov) || !Native.IsWindowVisible(ov)) return;
                    Thread.Sleep(250);
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref _flyoverWatching, 0); }
        });
    }

    /// <summary>枚举工具栏全部按钮矩形，返回内容宽高。</summary>
    private static (int W, int H) ReadLayoutBounds(nint toolbar)
    {
        Native.GetWindowThreadProcessId(toolbar, out var pid);
        var hProcess = OpenProcess(ProcessVmOperation | ProcessVmRead | ProcessVmWrite, false, (int)pid);
        if (hProcess == 0) return (0, 0);
        var remote = VirtualAllocEx(hProcess, 0, 32, MemCommit | MemReserve, PageReadWrite);
        try
        {
            SendMessageTimeoutW(toolbar, TBButtonCount, 0, 0, SmToAbortIfHung, 300, out var countPtr);
            var count = (int)countPtr;
            var buffer = new byte[32];
            var maxR = 0; var maxB = 0;
            for (var i = 0; i < count && i < 256; i++)
            {
                if (!SendMessageTimeoutW(toolbar, TBGetButton, (nint)i, remote, SmToAbortIfHung, 300, out _)
                    || !ReadProcessMemory(hProcess, remote, buffer, buffer.Length, out _)) continue;
                if (!SendMessageTimeoutW(toolbar, TBGetItemRect, (nint)i, remote, SmToAbortIfHung, 300, out _)) continue;
                var rectBuf = new byte[16];
                if (!ReadProcessMemory(hProcess, remote, rectBuf, rectBuf.Length, out _)) continue;
                maxR = Math.Max(maxR, BitConverter.ToInt32(rectBuf, 8));
                maxB = Math.Max(maxB, BitConverter.ToInt32(rectBuf, 12));
            }
            return (maxR, maxB);
        }
        finally { VirtualFreeEx(hProcess, remote, 0, MemRelease); CloseHandle(hProcess); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAllocEx(nint process, nint address, nint size, uint type, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFreeEx(nint process, nint address, nint size, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(nint process, nint baseAddress, byte[] buffer,
        nint size, out nint read);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam,
        uint flags, uint timeout, out nint result);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int cmd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);

    private static readonly nint HWND_TOPMOST = -1;
}
