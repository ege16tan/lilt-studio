using System;
using System.Collections.Generic;

namespace Lilt.MotionPrototype;

internal readonly record struct WordPose(double Fill, double Lift);

internal static class LyricMotion
{
    // Plain LRC has one untimed text run per cue. Estimate its words once for
    // display only, leaving the original timeline and all ELRC stamps intact.
    internal static IReadOnlyList<LyricWord> PlaybackWords(LyricLine line, double? nextLine)
    {
        if (line.Start is not double start || line.Words is not [{ Start: null } run])
            return line.Words;

        string[] tokens = run.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        double estimate = Math.Clamp(run.Text.Length * 0.11, 2.5, 10);
        double duration = Math.Max(0, (nextLine ?? start + estimate) - start);
        if (duration > 2 * estimate) duration = estimate;
        var spans = LyricTiming.InterpolateWords(tokens, 0, (long)Math.Round(duration * 1000), TimingMode.Word);
        var result = new LyricWord[spans.Count];
        for (int i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            string text = i == spans.Count - 1 ? span.Text : span.Text + " ";
            result[i] = new LyricWord(text, start + span.StartMs / 1000.0, start + span.EndMs / 1000.0);
        }
        return result;
    }

    internal static bool ShouldFollow(int current, int next, double previousTime, double seconds, bool playing) =>
        playing && next == current + 1 && seconds - previousTime is >= 0 and < 0.35;

    // The parser orders untimed lines first, then cues by ascending start time.
    internal static int FindLine(IReadOnlyList<LyricLine> lines, double seconds)
    {
        int left = 0, right = lines.Count;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (lines[mid].Start > seconds) right = mid;
            else left = mid + 1;
        }
        return left > 0 && lines[left - 1].Start.HasValue ? left - 1 : -1;
    }

    internal static WordPose Sample(LyricWord word, double? nextLine, double seconds, bool animate)
    {
        if (word.Start is not double start) return new(1, 0);
        if (seconds < start) return new(0, 0);
        // An open-ended final syllable should settle before an instrumental break.
        double end = Math.Min(word.End ?? start + 0.65, nextLine ?? double.PositiveInfinity);
        if (!animate || seconds >= end) return new(1, 0);

        double progress = (seconds - start) / (end - start);
        double height = Math.Min(3.5, (end - start) * 9);
        double arc = Math.Sin(Math.PI * progress);
        return new(progress, height * arc * arc);
    }
}
