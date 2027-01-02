using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Lilt.MotionPrototype;

internal sealed class WaveformSeek : Grid
{
    private const int BarCount = 72;
    private const double HoverRadius = 4;
    private readonly List<Border> bars = [];
    private readonly LinearGradientBrush playhead = new() { EndPoint = new(1, 0) };
    private readonly GradientStop played = new() { Color = StudioTheme.Ink.Color };
    private readonly GradientStop remaining = new() { Color = StudioTheme.LineBrush.Color };
    private int currentBar;
    private double hoverCenter = -HoverRadius;
    private uint? dragPointer;
    private double progress;
    private bool canSeek;

    public event Action<double>? SeekRequested;

    public WaveformSeek()
    {
        ColumnSpacing = 2;
        Height = 56;
        IsTabStop = false;
        UseSystemFocusVisuals = true;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetName(this, "Wiedergabeposition");
        playhead.GradientStops.Add(played);
        playhead.GradientStops.Add(remaining);
        for (int i = 0; i < BarCount; i++)
        {
            ColumnDefinitions.Add(new ColumnDefinition());
            double wave = Math.Abs(Math.Sin(i * 0.31) * Math.Cos(i * 0.09 + 0.4));
            double noise = new Random(i * 7919 + 13).NextDouble() * 0.18;
            var bar = new Border
            {
                Background = StudioTheme.LineBrush,
                IsHitTestVisible = false,
                Height = Math.Round(10 + 46 * Math.Min(1, wave + noise)),
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            bar.CenterPoint = new Vector3(0, (float)bar.Height / 2, 0);
            bars.Add(bar);
            Children.Add(bar);
            Grid.SetColumn(bar, i);
        }
        bars[0].Background = playhead;
        PointerPressed += (_, e) =>
        {
            if (!canSeek || dragPointer.HasValue || ActualWidth <= 0) return;
            var point = e.GetCurrentPoint(this);
            if (!point.Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer)) return;
            dragPointer = e.Pointer.PointerId;
            Focus(FocusState.Pointer);
            SetHover(point.Position.X);
            RequestSeek(point.Position.X / ActualWidth);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (!canSeek || ActualWidth <= 0 || (dragPointer.HasValue && dragPointer != e.Pointer.PointerId)) return;
            var point = e.GetCurrentPoint(this);
            SetHover(point.Position.X);
            if (!dragPointer.HasValue) return;
            if (point.Properties.IsLeftButtonPressed) RequestSeek(point.Position.X / ActualWidth);
            else EndDrag();
            e.Handled = true;
        };
        PointerExited += (_, _) => { if (!dragPointer.HasValue) SetHover(null); };
        PointerReleased += (_, e) =>
        {
            if (dragPointer != e.Pointer.PointerId) return;
            var position = e.GetCurrentPoint(this).Position;
            if (canSeek && ActualWidth > 0 && Math.Clamp(position.X / ActualWidth, 0, 1) != progress)
                RequestSeek(position.X / ActualWidth);
            bool hovering = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse &&
                position.X >= 0 && position.X <= ActualWidth && position.Y >= 0 && position.Y <= ActualHeight;
            EndDrag(hovering ? position.X : null);
            e.Handled = true;
        };
        PointerCanceled += (_, e) => { if (dragPointer == e.Pointer.PointerId) EndDrag(); };
        PointerCaptureLost += (_, e) => { if (dragPointer == e.Pointer.PointerId) EndDrag(); };
        Unloaded += (_, _) => EndDrag();
        KeyDown += (_, e) =>
        {
            if (!canSeek || dragPointer.HasValue) return;
            switch (e.Key)
            {
                case VirtualKey.Left: RequestSeek(progress - 0.01); break;
                case VirtualKey.Right: RequestSeek(progress + 0.01); break;
                case VirtualKey.Home: RequestSeek(0); break;
                case VirtualKey.End: RequestSeek(1); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    public void SetState(double value, bool seekable)
    {
        if (canSeek != seekable)
        {
            IsTabStop = canSeek = seekable;
            if (!canSeek) EndDrag();
        }
        // Keep the playhead under the pointer while the player catches up.
        if (!dragPointer.HasValue) SetProgress(value);
    }

    private void EndDrag(double? hoverX = null)
    {
        SetHover(hoverX);
        if (!dragPointer.HasValue) return;
        dragPointer = null;
        ReleasePointerCaptures();
    }

    private void RequestSeek(double value)
    {
        SetProgress(value);
        SeekRequested?.Invoke(progress);
    }

    private void SetProgress(double value)
    {
        value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        if (progress == value) return;
        progress = value;
        double position = progress * BarCount;
        int next = Math.Min((int)position, BarCount - 1);
        if (next != currentBar)
        {
            for (int i = currentBar; i < next; i++) bars[i].Background = StudioTheme.Ink;
            for (int i = currentBar; i > next; i--) bars[i].Background = StudioTheme.LineBrush;
            currentBar = next;
            bars[currentBar].Background = playhead;
        }
        // Coincident gradient stops create a sharp edge inside just the active bar.
        played.Offset = remaining.Offset = position - currentBar;
    }

    private void SetHover(double? x)
    {
        bool animate = PlayerMotion.Enabled;
        double center = animate && x.HasValue && ActualWidth > 0
            ? Math.Clamp(x.Value / ActualWidth, 0, 1) * BarCount - 0.5
            : -HoverRadius;
        if (center == hoverCenter) return;
        for (int i = 0; i < BarCount; i++)
        {
            double distance = Math.Abs(center - i);
            if (distance >= HoverRadius && Math.Abs(hoverCenter - i) >= HoverRadius) continue;
            var bar = bars[i];
            if (animate) bar.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(125) };
            else bar.ScaleTransition = null;
            double weight = 0.5 + 0.5 * Math.Cos(Math.PI * Math.Min(1, distance / HoverRadius));
            double lift = Math.Min(7, Height - bar.Height) * weight;
            bar.Scale = new Vector3(1, (float)(1 + lift / bar.Height), 1);
        }
        hoverCenter = center;
    }
}
