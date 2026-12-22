using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Button = System.Windows.Controls.Button;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private ScaleTransform AddHoverZoom(Button button, UIElement icon)
    {
        var scale = new ScaleTransform(1, 1);
        var translate = new TranslateTransform(0, 0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        var (originX, originY) = DockEdgeRules.MagnificationOrigin(CurrentEdge);
        icon.RenderTransformOrigin = new Point(originX, originY);
        icon.RenderTransform = group;
        _magSlots.Add(new MagnificationSlot(button, scale, translate));
        button.MouseEnter += (_, _) =>
        {
            if (!_state.HoverMagnification)
            {
                Zoom(scale, DesktopStyleRules.HoverZoom(Motion, SystemParameters.ClientAreaAnimation));
            }
        };
        button.MouseLeave += (_, _) =>
        {
            if (!_state.HoverMagnification)
            {
                Zoom(scale, 1);
            }
        };
        return scale;
    }

    private void ApplyOverflowLayout(double thicknessDip, double overflowDip)
    {
        var edge = CurrentEdge;
        var vertical = DockEdgeRules.IsVertical(edge);
        _topOverflowDip = overflowDip;
        var padding = _state.InnerPaddingDip;
        const double ends = DockLayoutMetrics.AxisPaddingDip;
        DockContentHost.Padding = vertical
            ? new Thickness(padding, ends, padding, ends)
            : new Thickness(ends, padding, ends, padding);
        if (vertical)
        {
            DockSurface.Width = thicknessDip;
            DockSurface.Height = double.NaN;
            DockSurface.HorizontalAlignment = edge == DockEdge.Left
                ? System.Windows.HorizontalAlignment.Left
                : System.Windows.HorizontalAlignment.Right;
            DockSurface.VerticalAlignment = VerticalAlignment.Stretch;
            ItemScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            ItemScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            ItemScroller.Margin = overflowDip > 0d
                ? edge == DockEdge.Left
                    ? new Thickness(0, 0, -overflowDip, 0)
                    : new Thickness(-overflowDip, 0, 0, 0)
                : new Thickness(0);
            ItemPanel.Orientation = Orientation.Vertical;
            ItemPanel.HorizontalAlignment = edge == DockEdge.Left
                ? System.Windows.HorizontalAlignment.Left
                : System.Windows.HorizontalAlignment.Right;
            ItemPanel.VerticalAlignment = VerticalAlignment.Stretch;
            return;
        }

        DockSurface.Width = double.NaN;
        DockSurface.Height = thicknessDip;
        DockSurface.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        DockSurface.VerticalAlignment = VerticalAlignment.Bottom;
        ItemScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        ItemScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        ItemScroller.Margin = overflowDip > 0d
            ? new Thickness(0, -overflowDip, 0, 0)
            : new Thickness(0);
        ItemPanel.Orientation = Orientation.Horizontal;
        ItemPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        ItemPanel.VerticalAlignment = VerticalAlignment.Bottom;
    }

    private void OnDockSurfacePreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_closing || _dragging || _externalDragActive || _menuOpen || _morph.ActiveKind != DockMorphKind.None)
        {
            return;
        }

        var maxScale = DockMagnificationRules.EffectiveMaxScale(
            _state.HoverMagnification,
            _state.HoverMagnificationScale,
            Motion,
            SystemParameters.ClientAreaAnimation);
        if (maxScale <= 1d || _magSlots.Count == 0)
        {
            return;
        }

        var edge = CurrentEdge;
        var vertical = DockEdgeRules.IsVertical(edge);
        var pointer = e.GetPosition(ItemPanel);
        QueueMagnificationTarget(vertical ? pointer.Y : pointer.X, maxScale);
    }

    private void QueueMagnificationTarget(double cursorAxis, double maxScale)
    {
        // The item cells form one continuous strip between the command and widget areas.
        // Keep the gaps between icons active without extending the bell across either end.
        var first = LayoutInformation.GetLayoutSlot(_magSlots[0].Button);
        var last = LayoutInformation.GetLayoutSlot(_magSlots[^1].Button);
        if (IsVertical
            ? cursorAxis < first.Top || cursorAxis >= last.Bottom
            : cursorAxis < first.Left || cursorAxis >= last.Right)
        {
            ReturnMagnification();
            return;
        }

        // A high-report-rate mouse can deliver several positions before a frame is drawn.
        // The frame only needs the latest one to read the layout and compute every icon target.
        _magPendingTarget = (cursorAxis, maxScale);
        if (_magReturnAnimating)
        {
            _hoverFrames?.Finish(completed: false);
            _magReturnAnimating = false;
            _magReturnGeneration++;
            foreach (var slot in _magSlots)
            {
                if (slot.Scale.HasAnimatedProperties || slot.Translate.HasAnimatedProperties)
                {
                    DetachSlotAnimations(slot);
                }
            }
        }
        if (!_magRegionExpanded)
        {
            _magRegionExpanded = true;
            SyncMagnificationHitRegion();
        }
        if (!_magTimer.IsEnabled)
        {
            if (!_magClock.IsRunning)
            {
                _magClock.Restart();
            }
            _magLastTicks = _magClock.ElapsedTicks;
            _hoverFrames?.Begin("hover-magnify", useOwnRendering: false);
            _magTimer.Start();
        }
    }

    private void UpdateMagnificationTargets(double cursorAxis, double maxScale)
    {
        var edge = CurrentEdge;
        var vertical = DockEdgeRules.IsVertical(edge);
        var radiusDip = DockLayoutMetrics.ItemCell(_effectiveIconSize) * DockMagnificationRules.InfluenceRadiusCells;
        var motion = Motion;
        for (var i = 0; i < _magSlots.Count; i++)
        {
            var slot = _magSlots[i];
            if (slot.Scale.HasAnimatedProperties || slot.Translate.HasAnimatedProperties)
            {
                DetachSlotAnimations(slot);
            }
            var offset = VisualTreeHelper.GetOffset(slot.Button);
            var centerAxis = vertical
                ? offset.Y + (slot.Button.ActualHeight * 0.5d)
                : offset.X + (slot.Button.ActualWidth * 0.5d);
            var targetScale = DockMagnificationRules.ComputeScale(cursorAxis - centerAxis, radiusDip, maxScale);
            var (liftX, liftY) = DockEdgeRules.ComputeLiftVectorDip(edge, targetScale, _effectiveIconSize, motion);
            slot.TargetScale = targetScale;
            slot.TargetLiftX = liftX;
            slot.TargetLiftY = liftY;
        }
    }

    private void OnDockSurfaceMouseLeave(object sender, MouseEventArgs e)
        => ReturnMagnification();

    private void ReturnMagnification()
    {
        if (_magRegionExpanded && !_magReturnAnimating)
        {
            StopMagnification(animateReturn: true);
        }
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closing || !_state.HoverMagnification)
        {
            return;
        }

        if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or null or ""))
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            () =>
            {
                if (_closing || !_state.HoverMagnification)
                {
                    return;
                }

                var desiredOverflow = DockMagnificationRules.RequiredTopOverflowDip(
                    _state.HoverMagnification,
                    _state.HoverMagnificationScale,
                    _effectiveIconSize,
                    Motion,
                    SystemParameters.ClientAreaAnimation);
                if (Math.Abs(desiredOverflow - _topOverflowDip) > 0.01d)
                {
                    ApplyState();
                }
            });
    }

    private void StepMagnification()
    {
        if (_closing || _magSlots.Count == 0)
        {
            _hoverFrames?.Finish(completed: false);
            _magTimer.Stop();
            return;
        }

        if (_magPendingTarget is { } pending)
        {
            _magPendingTarget = null;
            UpdateMagnificationTargets(pending.CursorAxis, pending.MaxScale);
        }

        var nowTicks = _magClock.ElapsedTicks;
        var dt = Math.Clamp((nowTicks - _magLastTicks) / (double)System.Diagnostics.Stopwatch.Frequency, 0.001d, 0.05d);
        _magLastTicks = nowTicks;

        var rate = DockMagnificationRules.SmoothingRatePerSecond(Motion);
        var alpha = double.IsPositiveInfinity(rate) ? 1d : 1d - Math.Exp(-rate * dt);
        var anyPending = false;

        for (var i = 0; i < _magSlots.Count; i++)
        {
            var slot = _magSlots[i];
            var nextScale = slot.CurrentScale + ((slot.TargetScale - slot.CurrentScale) * alpha);
            var nextLiftX = slot.CurrentLiftX + ((slot.TargetLiftX - slot.CurrentLiftX) * alpha);
            var nextLiftY = slot.CurrentLiftY + ((slot.TargetLiftY - slot.CurrentLiftY) * alpha);
            if (Math.Abs(slot.TargetScale - nextScale) < 0.0015d
                && Math.Abs(slot.TargetLiftX - nextLiftX) < 0.05d
                && Math.Abs(slot.TargetLiftY - nextLiftY) < 0.05d)
            {
                nextScale = slot.TargetScale;
                nextLiftX = slot.TargetLiftX;
                nextLiftY = slot.TargetLiftY;
            }
            else
            {
                anyPending = true;
            }

            if (nextScale != slot.CurrentScale)
            {
                slot.CurrentScale = nextScale;
                slot.Scale.ScaleX = nextScale;
                slot.Scale.ScaleY = nextScale;
            }
            if (nextLiftX != slot.CurrentLiftX)
            {
                slot.CurrentLiftX = nextLiftX;
                slot.Translate.X = nextLiftX;
            }
            if (nextLiftY != slot.CurrentLiftY)
            {
                slot.CurrentLiftY = nextLiftY;
                slot.Translate.Y = nextLiftY;
            }
        }

        _hoverFrames?.Observe(_magTimer.LastFrame);
        if (!anyPending)
        {
            _hoverFrames?.Finish(completed: true);
            _magTimer.Stop();
        }
    }

    private void StopMagnification(bool animateReturn)
    {
        // Always stop the animation timer immediately when leaving or hiding the dock.
        _hoverFrames?.Finish(completed: false);
        _magTimer.Stop();
        _magPendingTarget = null;
        var generation = ++_magReturnGeneration;
        if (_magSlots.Count == 0)
        {
            _magReturnAnimating = false;
            _magRegionExpanded = false;
            SyncMagnificationHitRegion();
            return;
        }

        var returnDuration = animateReturn && SystemParameters.ClientAreaAnimation
            ? DockMagnificationRules.ReturnDuration(Motion)
            : TimeSpan.Zero;
        if (returnDuration > TimeSpan.Zero)
        {
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            var scaleBack = new DoubleAnimation(1d, new Duration(returnDuration)) { EasingFunction = ease };
            var liftBack = new DoubleAnimation(0d, new Duration(returnDuration)) { EasingFunction = ease };
            scaleBack.Freeze();
            liftBack.Freeze();

            var startedAny = false;
            ScaleTransform? completionHost = null;
            for (var i = 0; i < _magSlots.Count; i++)
            {
                var slot = _magSlots[i];
                var wasMagnified = Math.Abs(slot.CurrentScale - 1d) > 0.001d
                    || Math.Abs(slot.CurrentLiftX) > 0.05d
                    || Math.Abs(slot.CurrentLiftY) > 0.05d;
                slot.CurrentScale = 1d;
                slot.TargetScale = 1d;
                slot.CurrentLiftX = 0d;
                slot.TargetLiftX = 0d;
                slot.CurrentLiftY = 0d;
                slot.TargetLiftY = 0d;
                if (wasMagnified)
                {
                    if (completionHost is null)
                    {
                        completionHost = slot.Scale;
                        _hoverFrames?.Begin("hover-return", useOwnRendering: true);
                        var completionScaleBack = new DoubleAnimation(1d, new Duration(returnDuration))
                        {
                            EasingFunction = ease
                        };
                        completionScaleBack.Completed += (_, _) =>
                        {
                            if (_closing || _magReturnGeneration != generation)
                            {
                                return;
                            }
                            _hoverFrames?.Finish(completed: true);
                            _magReturnAnimating = false;
                            _magRegionExpanded = false;
                            ResetMagnificationSlotsImmediate();
                            SyncMagnificationHitRegion();
                        };
                        slot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, completionScaleBack);
                        slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleBack);
                    }
                    else
                    {
                        slot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleBack);
                        slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleBack);
                    }
                    slot.Translate.BeginAnimation(TranslateTransform.XProperty, liftBack);
                    slot.Translate.BeginAnimation(TranslateTransform.YProperty, liftBack);
                    startedAny = true;
                }
            }
            _magReturnAnimating = startedAny;
            if (!startedAny)
            {
                _magRegionExpanded = false;
                SyncMagnificationHitRegion();
            }
            return;
        }

        _magReturnAnimating = false;
        _magRegionExpanded = false;
        ResetMagnificationSlotsImmediate();
        SyncMagnificationHitRegion();
    }

    private double ReadHoverScale()
    {
        var largest = 1d;
        foreach (var slot in _magSlots)
        {
            largest = Math.Max(largest, slot.Scale.ScaleX);
        }
        return largest;
    }

    private static void DetachSlotAnimations(MagnificationSlot slot)
    {
        var currentScale = slot.Scale.ScaleX;
        var currentLiftX = slot.Translate.X;
        var currentLiftY = slot.Translate.Y;
        slot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        slot.Translate.BeginAnimation(TranslateTransform.XProperty, null);
        slot.Translate.BeginAnimation(TranslateTransform.YProperty, null);
        if (!double.IsFinite(currentScale) || currentScale <= 0d)
        {
            currentScale = 1d;
        }
        if (!double.IsFinite(currentLiftX))
        {
            currentLiftX = 0d;
        }
        if (!double.IsFinite(currentLiftY))
        {
            currentLiftY = 0d;
        }

        slot.CurrentScale = currentScale;
        slot.Scale.ScaleX = currentScale;
        slot.Scale.ScaleY = currentScale;
        slot.CurrentLiftX = currentLiftX;
        slot.Translate.X = currentLiftX;
        slot.CurrentLiftY = currentLiftY;
        slot.Translate.Y = currentLiftY;
    }

    private void ResetMagnificationSlotsImmediate()
    {
        for (var i = 0; i < _magSlots.Count; i++)
        {
            var slot = _magSlots[i];
            slot.CurrentScale = 1d;
            slot.TargetScale = 1d;
            slot.CurrentLiftX = 0d;
            slot.TargetLiftX = 0d;
            slot.CurrentLiftY = 0d;
            slot.TargetLiftY = 0d;
            slot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            slot.Translate.BeginAnimation(TranslateTransform.XProperty, null);
            slot.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            slot.Scale.ScaleX = 1d;
            slot.Scale.ScaleY = 1d;
            slot.Translate.X = 0d;
            slot.Translate.Y = 0d;
        }
    }

    private void SyncMagnificationHitRegion()
    {
        if (_closing || _handle == 0 || !DockNativeMethods.GetWindowRect(_handle, out var native))
        {
            return;
        }

        var edge = CurrentEdge;
        var widthPx = native.Right - native.Left;
        var heightPx = native.Bottom - native.Top;
        var overflowPx = 0;
        if (_topOverflowDip > 0d && PresentationSource.FromVisual(this) is { CompositionTarget: { } target })
        {
            var dpiX = target.TransformToDevice.M11;
            var dpiY = target.TransformToDevice.M22;
            if (DockSurface.IsLoaded && DockSurface.ActualWidth > 0d && DockSurface.ActualHeight > 0d)
            {
                var surfaceOrigin = DockSurface.TransformToAncestor(this).Transform(new Point(0d, 0d));
                overflowPx = edge switch
                {
                    DockEdge.Left => Math.Max(0, (int)Math.Floor((ActualWidth - (surfaceOrigin.X + DockSurface.ActualWidth)) * dpiX)),
                    DockEdge.Right => Math.Max(0, (int)Math.Floor(surfaceOrigin.X * dpiX)),
                    _ => Math.Max(0, (int)Math.Floor(surfaceOrigin.Y * dpiY))
                };
            }
            if (overflowPx <= 0)
            {
                var axisDpi = DockEdgeRules.IsVertical(edge) ? dpiX : dpiY;
                overflowPx = Math.Max(0, (int)Math.Round(_topOverflowDip * axisDpi));
            }
        }

        var desired = DockMagnificationRules.ComputeHitRegionRect(
            widthPx,
            heightPx,
            edge,
            overflowPx,
            _magRegionExpanded,
            _morph.ActiveKind != DockMorphKind.None);
        if (_hasAppliedHitRegion && _appliedHitRegion == desired)
        {
            return;
        }

        NativeMethods.ApplyWindowRegion(_handle, desired);
        _appliedHitRegion = desired;
        _hasAppliedHitRegion = true;
    }

    private static void Zoom(ScaleTransform scale, double target)
    {
        // Honour the system "show animations" setting and the style's motion level:
        // no zoom at all when either turns it off.
        if (!SystemParameters.ClientAreaAnimation || Motion == MotionLevel.Off)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            return;
        }

        var fromX = scale.ScaleX;
        var fromY = scale.ScaleY;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = target;
        scale.ScaleY = target;
        if (Math.Abs(fromX - target) < 0.0001d && Math.Abs(fromY - target) < 0.0001d)
        {
            return;
        }

        var duration = new Duration(DesktopStyleRules.HoverZoomDuration(Motion));
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        var animationX = new DoubleAnimation(fromX, target, duration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        };
        var animationY = new DoubleAnimation(fromY, target, duration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        };
        animationX.Freeze();
        animationY.Freeze();
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animationX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animationY);
    }
}
