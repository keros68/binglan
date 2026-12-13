using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;

/// <summary>
/// A card moved while the arrangement of monitors is changing keeps the position it had
/// on the earlier arrangement, and goes back there once that arrangement returns.
/// </summary>
internal static class DisplayLayoutWindowTests
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    internal static void Run(Action<Window> show, Action pump)
    {
        var settled = typeof(WindowScreenRecovery).GetField("_settledLayout", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("找不到显示器排列状态");
        var state = new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 240, Top = 220, Width = 300, Height = 320 }
        };
        var window = new TodoWidgetWindow(state);
        var raised = 0;
        void OnChanged() => raised++;
        WindowScreenRecovery.LayoutChanged += OnChanged;
        show(window);
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            WindowScreenRecovery.SettleLayout();
            window.CaptureState();
            GetWindowRect(handle, out var home);
            var layout = WindowScreenRecovery.CurrentLayout();
            var dip = (state.Placement.Left, state.Placement.Top, state.Placement.Width, state.Placement.Height);
            if (!DisplayLayoutRules.TryRecall(state.Placement, layout, out var remembered)
                || remembered != new PixelRect(home.Left, home.Top, home.Right, home.Bottom))
            {
                throw new InvalidOperationException("当前排列下应记住卡片位置");
            }

            // Windows moves the card while the new arrangement has not been handled yet.
            settled.SetValue(null, "earlier-arrangement");
            SetWindowPos(handle, 0, home.Left + 300, home.Top + 120, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            pump();
            window.CaptureState();
            window.CaptureState();
            if (!DisplayLayoutRules.TryRecall(state.Placement, layout, out remembered)
                || remembered.Left != home.Left || remembered.Top != home.Top)
            {
                throw new InvalidOperationException("排列切换过程中被挪动的位置不应覆盖记住的位置");
            }
            if (raised != 1)
            {
                throw new InvalidOperationException($"未处理的排列应只通知一次，实际 {raised} 次");
            }

            // The game has returned to the original resolution, but the desktop
            // windows still have the reduced-resolution positions.
            settled.SetValue(null, layout);
            window.CaptureState();
            if (!WindowScreenRecovery.IsLayoutTransitioning()
                || WindowScreenRecovery.SettleLayout("superseded-arrangement")
                || (state.Placement.Left, state.Placement.Top, state.Placement.Width, state.Placement.Height) != dip
                || !DisplayLayoutRules.TryRecall(state.Placement, layout, out remembered)
                || remembered != new PixelRect(home.Left, home.Top, home.Right, home.Bottom))
            {
                throw new InvalidOperationException("在恢复窗口前，原分辨率重现和过期回调均不得解锁布局写入");
            }

            if (!window.RestoreDisplayLayout())
            {
                throw new InvalidOperationException("回到记住的排列时卡片应移回原位");
            }
            pump();
            GetWindowRect(handle, out var restored);
            if (restored.Left != home.Left || restored.Top != home.Top
                || restored.Right != home.Right || restored.Bottom != home.Bottom)
            {
                throw new InvalidOperationException(
                    $"卡片应回到 {home.Left},{home.Top}，实际 {restored.Left},{restored.Top}");
            }
            if (!WindowScreenRecovery.SettleLayout(layout) || WindowScreenRecovery.IsLayoutTransitioning())
            {
                throw new InvalidOperationException("窗口恢复完成后应重新允许保存用户调整");
            }
            window.HideFromApp();
            var hidden = new WindowPlacement { Left = -1, Top = -1 };
            window.CopyPlacementTo(hidden);
            if (hidden.DisplayLayouts.Count != 0 || hidden.Left != -1 || hidden.Top != -1)
                throw new InvalidOperationException("隐藏窗口的旧坐标不能成为新屏幕的首个位置");
            window.Show();
            pump();
            var guarded = new WindowPlacement();
            WindowScreenRecovery.ArrangeCards(() => window.CopyPlacementTo(guarded), () => window.CopyPlacementTo(guarded));
            if (guarded.DisplayLayouts.Count != 0)
                throw new InvalidOperationException("恢复显示和统一避让完成前不得保存中间坐标");
            window.CopyPlacementTo(guarded);
            if (!DisplayLayoutRules.TryRecall(guarded, layout, out _))
                throw new InvalidOperationException("恢复显示后应重新允许保存布局");
            SetWindowPos(handle, 0, home.Left + 20, home.Top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            pump();
            window.CaptureState();
            if (!DisplayLayoutRules.TryRecall(state.Placement, layout, out remembered) || remembered.Left != home.Left)
            {
                throw new InvalidOperationException("布局稳定后系统再次移动窗口也不能覆盖用户原位");
            }

            var committed = new List<string>();
            window.PlacementCommitted += (_, key) => committed.Add(key);
            if (!window.BeginDrag(500, 400)) throw new InvalidOperationException("稳定后应允许拖动卡片");
            window.DragTo(542, 412);
            window.EndDrag(committed: true);
            if (!committed.SequenceEqual([layout]))
                throw new InvalidOperationException("用户在稳定桌面上松手后应提交当前卡片的位置");
            committed.Clear();
            WindowScreenRecovery.BeginLayoutChange();
            WindowScreenRecovery.WaitForMonitors();
            window.CaptureState();
            window.CaptureState();
            if (raised != 2 || !WindowScreenRecovery.IsLayoutTransitioning())
                throw new InvalidOperationException("显示器重新出现时应仅重新调度一次恢复，恢复前仍保护布局");
            foreach (var commit in new[] { false, true })
            {
                if (!window.BeginDrag(500, 400)) throw new InvalidOperationException("应允许在恢复延后期间拖动卡片");
                window.DragTo(536, 410);
                window.EndDrag(committed: commit);
                pump();
            }
            if (!committed.SequenceEqual([layout]))
                throw new InvalidOperationException("仅明确松手的拖动可在延后恢复期间记住当前排列的位置");
            if (!WindowScreenRecovery.SettleLayout(layout) || !window.BeginDrag(500, 400, ResizeEdges.Right))
                throw new InvalidOperationException("稳定排列应允许调整卡片宽度");
            WindowScreenRecovery.BeginLayoutChange();
            window.DragTo(546, 400);
            window.EndDrag(committed: true);
            if (!committed.SequenceEqual([layout, layout]))
                throw new InvalidOperationException("缩放中途收到同排列通知时仍应记住松手后的尺寸");
        }
        finally
        {
            WindowScreenRecovery.SettleLayout();
            settled.SetValue(null, null);
            WindowScreenRecovery.LayoutChanged -= OnChanged;
            window.Close();
        }
    }
}
