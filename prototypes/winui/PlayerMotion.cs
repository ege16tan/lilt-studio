using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Lilt.MotionPrototype;

internal static class PlayerMotion
{
    private static readonly UISettings Settings = new();
    internal static bool Enabled => Settings.AnimationsEnabled;

    private static CubicBezierEasingFunction Ease(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new(0.18f, 0.8f), new(0.22f, 1));

    // Animate the rendered element without remeasuring surrounding content.
    internal static void Enter(UIElement element, float x, float y = 0, int duration = 310)
    {
        if (!Enabled) return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var ease = Ease(compositor);
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.Target = "Translation";
        move.Duration = TimeSpan.FromMilliseconds(duration);
        move.InsertKeyFrame(0, new Vector3(x, y, 0));
        move.InsertKeyFrame(1, Vector3.Zero, ease);
        element.StartAnimation(move);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.Duration = TimeSpan.FromMilliseconds(duration * 0.72);
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        element.StartAnimation(fade);
    }

    internal static void Press(UIElement element)
    {
        if (!Enabled) return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        element.CenterPoint = new Vector3(element.ActualSize / 2, 0);
        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Target = "Scale";
        scale.Duration = TimeSpan.FromMilliseconds(280);
        scale.InsertKeyFrame(0, new Vector3(0.80f, 0.80f, 1));
        scale.InsertKeyFrame(0.58f, new Vector3(1.07f, 1.07f, 1), Ease(compositor));
        scale.InsertKeyFrame(1, Vector3.One);
        element.StartAnimation(scale);
    }

    internal static Grid Ring(float width, float height, float angle, int delay)
    {
        var host = new Grid { Width = width, Height = height, IsHitTestVisible = false };
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var visual = compositor.CreateShapeVisual();
        // A rotated ellipse can extend beyond its unrotated bounds. Give the
        // shape visual a square viewport so it never cuts off the stroke.
        var size = new Vector2(width, height);
        visual.Size = new Vector2(Math.Max(width, height) + 2);
        visual.Offset = new Vector3((size - visual.Size) / 2, 0);
        var ellipse = compositor.CreateEllipseGeometry();
        ellipse.Center = visual.Size / 2;
        ellipse.Radius = size / 2 - new Vector2(1.5f);
        var stroke = compositor.CreateSpriteShape(ellipse);
        stroke.StrokeThickness = 3;
        stroke.StrokeBrush = compositor.CreateColorBrush(StudioTheme.Ink.Color);
        stroke.StrokeStartCap = stroke.StrokeEndCap = CompositionStrokeCap.Round;
        stroke.CenterPoint = ellipse.Center;
        stroke.RotationAngleInDegrees = angle;
        visual.Shapes.Add(stroke);
        ElementCompositionPreview.SetElementChildVisual(host, visual);
        host.Loaded += Draw;
        return host;

        void Draw(object sender, RoutedEventArgs args)
        {
            host.Loaded -= Draw;
            if (!Enabled) return;
            var draw = compositor.CreateScalarKeyFrameAnimation();
            draw.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            draw.DelayTime = TimeSpan.FromMilliseconds(delay);
            draw.Duration = TimeSpan.FromMilliseconds(520 + width * 4);
            draw.InsertKeyFrame(0, 0);
            draw.InsertKeyFrame(1, 1, compositor.CreateCubicBezierEasingFunction(new(0.45f, 0), new(0.15f, 1)));
            ellipse.StartAnimation("TrimEnd", draw);
        }
    }
}
