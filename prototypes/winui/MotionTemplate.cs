using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Lilt.MotionPrototype;

public readonly record struct MotionPose(double X, double Y, double Angle, double Scale);

public sealed record MotionKeyframe(double Seconds, double X, double Y, double Angle, double Scale)
{
    internal MotionPose Pose => new(X, Y, Angle, Scale);
}

public sealed class MotionTemplate
{
    public const int MaximumKeyframes = 128;
    public IReadOnlyList<MotionKeyframe> Keyframes { get; }

    public MotionTemplate(IEnumerable<MotionKeyframe> keyframes)
    {
        var frames = keyframes.Take(MaximumKeyframes + 1).ToArray();
        if (frames.Length is < 1 or > MaximumKeyframes)
            throw new ArgumentException("Eine Vorlage braucht 1 bis 128 Keyframes.");

        foreach (var frame in frames)
        {
            if (frame is null ||
                !InRange(frame.Seconds, 0, 60) ||
                !InRange(frame.X, -2000, 2000) || !InRange(frame.Y, -2000, 2000) ||
                !InRange(frame.Angle, -3600, 3600) || !InRange(frame.Scale, 0.05, 8))
                throw new ArgumentException("Ein Keyframe enthält einen ungültigen Wert.");
        }

        Array.Sort(frames, (left, right) => left.Seconds.CompareTo(right.Seconds));
        for (int i = 1; i < frames.Length; i++)
        {
            if (frames[i - 1].Seconds == frames[i].Seconds)
                throw new ArgumentException("Jeder Keyframe braucht eine eigene Zeit.");
        }
        Keyframes = Array.AsReadOnly(frames);
    }

    public MotionPose Sample(double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= Keyframes[0].Seconds) return Keyframes[0].Pose;
        if (seconds >= Keyframes[^1].Seconds) return Keyframes[^1].Pose;
        int left = 0;
        int right = Keyframes.Count - 1;
        while (right - left > 1)
        {
            int middle = left + (right - left) / 2;
            if (Keyframes[middle].Seconds <= seconds) left = middle;
            else right = middle;
        }
        var start = Keyframes[left];
        var end = Keyframes[right];
        double progress = (seconds - start.Seconds) / (end.Seconds - start.Seconds);
        return new MotionPose(Mix(start.X, end.X, progress), Mix(start.Y, end.Y, progress),
            Mix(start.Angle, end.Angle, progress), Mix(start.Scale, end.Scale, progress));
    }

    private static double Mix(double from, double to, double progress) => from + (to - from) * progress;
    private static bool InRange(double value, double minimum, double maximum) =>
        double.IsFinite(value) && value >= minimum && value <= maximum;

    [Conditional("DEBUG")]
    internal static void VerifySampling()
    {
        var template = new MotionTemplate([new(1, 0, 0, 0, 1), new(0, -40, 20, -40, 0.5)]);
        Debug.Assert(template.Sample(0.5) == new MotionPose(-20, 10, -20, 0.75));
        Debug.Assert(template.Sample(2) == new MotionPose(0, 0, 0, 1));
        Debug.Assert(template.Sample(0) == new MotionPose(-40, 20, -40, 0.5));
    }
}
