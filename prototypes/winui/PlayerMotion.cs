using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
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
}
