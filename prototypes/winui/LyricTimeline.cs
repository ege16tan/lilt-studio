using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Lilt.MotionPrototype;

internal sealed record LyricWord(string Text, double? Start, double? End);
internal sealed record LyricLine(double? Start, List<LyricWord> Words);

internal static class LyricTimeline
{
    private static readonly Regex LineStamp = new(@"\[(\d+):(\d{2})(?:[.:](\d{1,3}))?\]");
    private static readonly Regex WordStamp = new(@"<(\d+):(\d{2})(?:[.:](\d{1,3}))?>");
    private static readonly Regex Metadata = new(@"^\s*\[[a-z]+:.*\]\s*$", RegexOptions.IgnoreCase);

    public static List<LyricLine> Parse(string text)
    {
        var result = new List<LyricLine>();
        double offset = 0;
        var offsetTag = Regex.Match(text, @"(?im)^\s*\[offset:([+-]?\d+)\]");
        if (offsetTag.Success && int.TryParse(offsetTag.Groups[1].Value, out var milliseconds))
            offset = -milliseconds / 1000.0;

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || Metadata.IsMatch(line)) continue;
            var starts = new List<double>();
            for (var match = LineStamp.Match(line); match.Success && match.Index == 0; match = LineStamp.Match(line))
            {
                starts.Add(Seconds(match));
                line = line[match.Length..];
            }
            var stamps = WordStamp.Matches(line);
            if (starts.Count == 0 && stamps.Count != 0) starts.Add(Seconds(stamps[0]));
            if (starts.Count == 0)
            {
                result.Add(new LyricLine(null, [new(line, null, null)]));
                continue;
            }

            foreach (double start in starts)
            {
                var words = new List<LyricWord>();
                double shift = start - starts[0] + offset;
                if (stamps.Count == 0) words.Add(new LyricWord(line, null, null));
                else
                {
                    if (stamps[0].Index > 0) words.Add(new LyricWord(line[..stamps[0].Index], null, null));
                    for (int i = 0; i < stamps.Count; i++)
                    {
                        var stamp = stamps[i];
                        int from = stamp.Index + stamp.Length;
                        int to = i + 1 < stamps.Count ? stamps[i + 1].Index : line.Length;
                        if (from == to) continue;
                        words.Add(new LyricWord(line[from..to], Seconds(stamp) + shift,
                            i + 1 < stamps.Count ? Seconds(stamps[i + 1]) + shift : null));
                    }
                }
                result.Add(new LyricLine(start + offset, words));
            }
        }
        return result.OrderBy(line => line.Start).ToList();
    }

    private static double Seconds(Match stamp)
    {
        double minutes = double.Parse(stamp.Groups[1].Value, CultureInfo.InvariantCulture);
        double seconds = double.Parse(stamp.Groups[2].Value, CultureInfo.InvariantCulture);
        if (stamp.Groups[3].Success)
            seconds += double.Parse("0." + stamp.Groups[3].Value, CultureInfo.InvariantCulture);
        return minutes * 60 + seconds;
    }
}
