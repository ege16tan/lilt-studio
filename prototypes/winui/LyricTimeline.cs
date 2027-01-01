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
    private const string Timestamp = @"([0-9]+):([0-5]?[0-9])(?:[.,:]([0-9]{1,3}))?";
    private static readonly Regex LineStamp = new(@"^\s*\[" + Timestamp + @"\]");
    private static readonly Regex WordStamp = new("<" + Timestamp + ">");
    private static readonly Regex Metadata = new(@"^\s*\[[a-z]+:.*\]\s*$", RegexOptions.IgnoreCase);

    public static List<LyricLine> Parse(string text, bool requireLineStamp = false)
    {
        var result = new List<LyricLine>();
        text = text.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        double offset = 0;
        var offsetTag = Regex.Match(text, @"(?im)^\s*\[offset:([+-]?\d+)\]");
        if (offsetTag.Success && int.TryParse(offsetTag.Groups[1].Value, out var milliseconds))
            offset = -milliseconds / 1000.0;

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || Metadata.IsMatch(line)) continue;
            var starts = new List<double>();
            for (var match = LineStamp.Match(line); match.Success; match = LineStamp.Match(line))
            {
                starts.Add(Seconds(match));
                line = line[match.Length..];
            }
            var stamps = WordStamp.Matches(line);
            if (starts.Count == 0 && !requireLineStamp && stamps.Count != 0) starts.Add(Seconds(stamps[0]));
            if (starts.Count == 0)
            {
                result.Add(new LyricLine(null, [new(line, null, null)]));
                continue;
            }

            foreach (double start in starts)
            {
                var words = new List<LyricWord>();
                double shift = start - starts[0] + offset;
                if (stamps.Count == 0)
                {
                    if (!string.IsNullOrWhiteSpace(line)) words.Add(new LyricWord(line, null, null));
                }
                else
                {
                    string padding = line[..stamps[0].Index];
                    if (!string.IsNullOrWhiteSpace(padding))
                    {
                        words.Add(new LyricWord(padding, null, null));
                        padding = "";
                    }
                    for (int i = 0; i < stamps.Count; i++)
                    {
                        var stamp = stamps[i];
                        int from = stamp.Index + stamp.Length;
                        int to = i + 1 < stamps.Count ? stamps[i + 1].Index : line.Length;
                        if (from == to) continue;
                        string word = line[from..to];
                        if (string.IsNullOrWhiteSpace(word))
                        {
                            if (words.Count == 0) padding += word;
                            else words[^1] = words[^1] with { Text = words[^1].Text + word };
                            continue;
                        }
                        words.Add(new LyricWord(padding + word, Seconds(stamp) + shift,
                            i + 1 < stamps.Count ? Seconds(stamps[i + 1]) + shift : null));
                        padding = "";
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
