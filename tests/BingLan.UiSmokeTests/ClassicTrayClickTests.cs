using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using BingLan.App.Interop;
using BingLan.App.Tray;

/// <summary>Exercise the Windows toolbar itself without showing a window or sending desktop input.</summary>
internal static class ClassicTrayClickTests
{
    private const int WmGetText = 0x0d, WmCommand = 0x111, WmNotify = 0x4e;
    private const uint WmLeftDown = 0x201, WmLeftUp = 0x202, WmRightDown = 0x204, WmRightUp = 0x205;
    private const uint TbButtonStructSize = 0x41e, TbAddButtonsW = 0x444, TbGetItemRect = 0x41d;
    private const int NmRightClick = -5;

    internal static void Run()
    {
        MenuOwnerMustHaveAnExclusiveSlot();
        MenuDispatchFailure();
        Check(TrayAccessibleIcons.ClassicClickResult(ToolbarClickResult.ReleasePending, true) == "context-requested"
            && TrayAccessibleIcons.ClassicClickResult(ToolbarClickResult.PressPending, true) == "context-unconfirmed",
            "右键松开后应用可能正在同步显示菜单，应继续观察菜单。仅发出按下时不能确认菜单");
        Check(TrayAccessibleIcons.ClassicClickResult(ToolbarClickResult.ReleasePending, false) == "invoke-pending"
            && TrayAccessibleIcons.ClassicClickResult(ToolbarClickResult.PressPending, false) == "invoke-pending"
            && TrayAccessibleIcons.ClassicClickResult(ToolbarClickResult.Unavailable, false) == "invoke-unavailable",
            "已发出的左键事件即使超时也不能当作尚未发送的操作重试");
        var events = new List<uint>();
        var commands = new List<int>();
        var menus = new List<int>();
        var localTitleReads = 0;
        nint toolbar = 0;
        nint Observe(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
        {
            if (message is WmLeftDown or WmLeftUp or WmRightDown or WmRightUp) events.Add(message);
            return DefSubclassProc(window, message, wParam, lParam);
        }
        nint Host(nint window, int message, nint wParam, nint lParam, ref bool handled)
        {
            if (message == WmGetText) localTitleReads++;
            if (message == WmCommand && lParam == toolbar) commands.Add((int)(wParam & 0xffff));
            if (message == WmNotify && lParam != 0 && Marshal.ReadInt32(lParam, IntPtr.Size * 2) == NmRightClick)
            {
                var click = Marshal.PtrToStructure<MouseNotification>(lParam);
                if (click.Source == toolbar)
                {
                    menus.Add((int)click.Command);
                    handled = true;
                    return 1;
                }
            }
            return 0;
        }

        using var host = new HwndSource(new HwndSourceParameters("BingLan.ClassicTrayTest", 340, 70)
        {
            WindowStyle = unchecked((int)0x80000000), PositionX = -400, PositionY = 200
        });
        host.AddHook(Host);
        var localProcesses = new Dictionary<uint, string> { [(uint)Environment.ProcessId] = Environment.ProcessPath! };
        _ = TrayIconArtwork.LocateRegisteredIcons([], localProcesses, out var titles);
        Check(localTitleReads == 0 && titles.Count == 0,
            "查找托盘图标归属时不能向本进程窗口同步请求标题，窗口线程可能没有处理消息");
        var init = new CommonControls { Size = 8, Classes = 4 }; // ICC_BAR_CLASSES
        Check(InitCommonControlsEx(ref init), "初始化原生工具栏");
        toolbar = CreateWindowExW(0, "ToolbarWindow32", "", 0x5000080C, 0, 0, 330, 64,
            host.Handle, 0, 0, 0);
        Check(toolbar != 0, "创建隐藏父窗口中的真实工具栏");
        var monitor = new Subclass(Observe);
        Check(SetWindowSubclass(toolbar, monitor, 1, 0), "观察测试工具栏收到的消息");
        try
        {
            SendMessageW(toolbar, TbButtonStructSize, Marshal.SizeOf<ToolbarButton>(), 0);
            AddButton(toolbar, 120, "First");
            AddButton(toolbar, 121, "Second");
            Check(ReadRect(toolbar, TbGetItemRect, 1, out var item) != 0, "读取第二个按钮");
            var position = new DockNativeMethods.NativePoint { X = item.Left, Y = item.Top };
            Check(ClientToScreen(toolbar, ref position), "换算副屏物理坐标");
            var slot = new Rect(position.X, position.Y, item.Right - item.Left, item.Bottom - item.Top);
            var pid = (uint)Environment.ProcessId;
            var issued = 0;
            string Click(bool menu, string name = "Second", CancellationToken token = default) =>
                TrayAccessibleIcons.InvokeClassicButton(toolbar, pid, name, slot, menu, token, () => issued++);
            Check(Click(true, "First") == "element-unavailable" && Click(true, token: new(true)) == "element-unavailable"
                && TrayAccessibleIcons.InvokeClassicButton(toolbar, pid + 1, "Second", slot, false, default)
                    == "element-unavailable" && events.Count == 0 && issued == 0,
                "名称变化、操作取消或进程变化均不能产生点击");
            Check(DockNativeMethods.GetCursorPos(out var before), "读取点击前的指针位置");
            var right = Click(true);
            Check(right == "context-requested" && events.SequenceEqual([WmRightDown, WmRightUp])
                && menus.SequenceEqual([121]) && commands.Count == 0,
                $"右键应向第二个按钮发出一对消息且只触发一次菜单，结果 {right}，消息 {string.Join(',', events)}，菜单 {string.Join(',', menus)}");
            events.Clear();
            issued = 0;
            var left = Click(false);
            Check(left == "invoked" && issued == 1 && events.SequenceEqual([WmLeftDown, WmLeftUp])
                && commands.SequenceEqual([121]) && menus.Count == 1,
                $"左键应触发第二个按钮一次，结果 {left}，消息 {string.Join(',', events)}，命令 {string.Join(',', commands)}");
            Check(DockNativeMethods.GetCursorPos(out var after) && before.X == after.X && before.Y == after.Y,
                "操作隐藏的传统托盘按钮不能移动鼠标指针");
            events.Clear();
            EnableWindow(host.Handle, false);
            Check(Click(false) != "invoked" && Click(true) != "context-requested"
                && events.Count == 0 && issued == 1, "父窗口输入禁用时不能向工具栏发出消息");
        }
        finally { RemoveWindowSubclass(toolbar, monitor, 1); }
    }

    private static void MenuDispatchFailure()
    {
        var calls = 0;
        var anchor = new TrayMenuAnchor(new Rect(-155, 64, 36, 36), 1);
        string Dispatch(Exception error, CancellationToken token = default) =>
            ClassicTrayPanel.InvokeMenuAsync(null, anchor, () =>
            {
                calls++;
                throw error;
            }, token).GetAwaiter().GetResult();
        Check(Dispatch(new ElementNotAvailableException()) == "element-unavailable"
            && Dispatch(new COMException()) == "invoke-unavailable"
            && Dispatch(new System.ComponentModel.Win32Exception()) == "invoke-unavailable"
            && calls == 3, "菜单等待中的旧按钮和提供程序故障应分别返回，不能重发右键");
        try
        {
            Dispatch(new COMException(), new CancellationToken(canceled: true));
            throw new InvalidOperationException("取消应传给调用者");
        }
        catch (OperationCanceledException) { }
        Check(calls == 3, "取消后不得发送菜单请求");
    }

    private static void MenuOwnerMustHaveAnExclusiveSlot()
    {
        var slot = new Rect(-155, 64, 36, 36);
        var first = new TrayRegisteredIcon(100, 10, 1, Guid.Empty, new Rect(-149, 70, 24, 24));
        var neighbor = new TrayRegisteredIcon(200, 20, 1, Guid.Empty, new Rect(-113, 70, 24, 24));
        var shared = neighbor with { Bounds = first.Bounds };
        Check(ClassicTrayPanel.SelectMenuRegistration(slot, [neighbor, first, first]) == first,
            "副屏按钮可对应唯一居中的注册图标");
        Check(ClassicTrayPanel.SelectMenuRegistration(slot, [neighbor]) is null
            && ClassicTrayPanel.SelectMenuRegistration(slot, [first, shared]) is null
            && ClassicTrayPanel.SelectMenuRegistration(slot, [first with { Owner = 0 }]) is null
            && ClassicTrayPanel.SelectMenuRegistration(slot, [first, shared with { Owner = 0, IconGuid = Guid.NewGuid() }]) is null
            && ClassicTrayPanel.SelectMenuRegistration(Rect.Empty, [first]) is null,
            "相邻、共享或缺少可信窗口的注册图标不能指定菜单归属");
    }

    private static void AddButton(nint toolbar, int id, string name)
    {
        var label = Marshal.StringToHGlobalUni(name);
        try
        {
            var button = new ToolbarButton { Bitmap = -2, Command = id, State = 4, Style = 0x50, Text = label };
            Check(Add(toolbar, TbAddButtonsW, 1, ref button) != 0, "添加原生工具栏按钮");
        }
        finally { Marshal.FreeHGlobal(label); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommonControls { internal int Size, Classes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ToolbarButton
    {
        internal int Bitmap, Command;
        internal byte State, Style;
        internal nint Data, Text;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseNotification
    {
        internal nint Source, Id;
        internal int Code;
        internal nint Command;
    }
    private delegate nint Subclass(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool InitCommonControlsEx(ref CommonControls controls);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, Subclass proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, Subclass proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int width, int height,
        nint owner, nint menu, nint module, nint param);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wp, nint lp);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint Add(nint window, uint message, nint count, ref ToolbarButton button);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint ReadRect(nint window, uint message, nint index, out DockNativeMethods.NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref DockNativeMethods.NativePoint point);
    [DllImport("user32.dll")] private static extern bool EnableWindow(nint window, bool enable);
}
