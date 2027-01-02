using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Lilt.MotionPrototype;

// Reine Timing-Logik für das Studio: LRC/ELRC lesen, Wortzeiten interpolieren,
// Warnungen, manuelles Setzen, ELRC-Ausgabe, Strophen. Portiert aus test.html (ELRC Studio).

internal enum TimingSource
{
    Original,
    Interpolated,
}

internal enum TimingMode
{
    Word,
    Syllable,
}

internal sealed class TimingWord
{
    public string Text { get; set; } = "";
    public long StartMs { get; set; }
    public long EndMs { get; set; }
    public TimingSource Source { get; set; }

    public TimingWord Clone() => new() { Text = Text, StartMs = StartMs, EndMs = EndMs, Source = Source };
}

internal sealed class TimingLine
{
    public int Index { get; set; }
    public long TimeMs { get; set; }
    public string Text { get; set; } = "";
    // Unzerlegter Zeilentext (Wortlaut) für Reset/Interpolation, unabhängig vom Timing-Modus.
    public string RawText { get; set; } = "";
    public List<TimingWord> Words { get; set; } = [];

    public TimingLine Clone() => new()
    {
        Index = Index,
        TimeMs = TimeMs,
        Text = Text,
        RawText = RawText,
        Words = Words.Select(word => word.Clone()).ToList(),
    };
}

internal sealed class TimingWarning
{
    public int LineIndex { get; set; }
    public string Reason { get; set; } = "";
}

internal sealed class TimingStats
{
    public int Lines { get; set; }
    public int Words { get; set; }
    public int Original { get; set; }
    public int Interpolated { get; set; }
}

internal sealed class TimingResult
{
    public bool Ok { get; set; }
    public List<string> Metadata { get; set; } = [];
    public List<string> Notices { get; set; } = [];
    public List<string> Errors { get; set; } = [];
    public List<TimingLine> Lines { get; set; } = [];
    public List<TimingWarning> Warnings { get; set; } = [];
    public TimingStats Stats { get; set; } = new();
}

internal readonly record struct SetTimeResult(bool Ok, string? Error)
{
    public static SetTimeResult Success() => new(true, null);
    public static SetTimeResult Fail(string error) => new(false, error);
}

internal sealed class TimingStanza
{
    public int Number { get; set; }
    public List<int> LineIndexes { get; set; } = [];
}

internal sealed class StanzaPlan
{
    public List<TimingStanza> Stanzas { get; set; } = [];
    public Dictionary<int, int> StanzaOfLine { get; set; } = [];
}

internal static class LyricTiming
{
    private const string Vowels = "aeiouäöüy";

    private static readonly HashSet<string> FunctionWords = new(StringComparer.Ordinal)
    {
        "der", "die", "das", "ein", "eine", "einen", "einem", "einer", "und", "oder", "aber", "ich", "du", "er",
        "sie", "es", "wir", "ihr", "uns", "mich", "dich", "sich", "ist", "bin", "bist", "sind", "war", "hat",
        "habe", "haben", "mit", "von", "zu", "zum", "zur", "auf", "aus", "bei", "am", "im", "in", "an", "den",
        "dem", "des", "nicht", "kein", "keine", "so", "wie", "da", "ja", "nein", "to", "the", "a", "an", "and",
        "or", "but", "i", "you", "he", "she", "it", "we", "they", "me", "my", "your", "of", "in", "on", "at",
        "for", "do", "be", "is", "are", "was", "were",
    };

    private static readonly HashSet<string> Elongated = new(StringComparer.Ordinal)
    {
        "yeah", "oh", "ooh", "ah", "hey", "love", "baby", "du", "ich", "wir", "you", "me", "free", "stay",
        "away", "tonight", "now", "more", "no", "so", "doch", "schön", "oder",
    };

    private static readonly HashSet<string> Digraphs = new(StringComparer.Ordinal)
    {
        "ch", "ck", "st", "sp", "tz", "pf", "ng", "th", "sh", "ph",
    };

    private static readonly Regex TimeRegex = new(
        @"^(?:([0-9]+):)?([0-9]{1,2}):([0-9]{1,2})(?:[.,]([0-9]{1,3}))?$", RegexOptions.Compiled);

    private static readonly Regex SpaceRuns = new(@"[ \t\u00a0]+", RegexOptions.Compiled);
    private static readonly Regex MetadataRegex = new(@"^\[([A-Za-z#][A-Za-z0-9#_-]*):(.*)\]\s*$", RegexOptions.Compiled);
    private static readonly Regex LineStampRegex = new(
        @"^((?:\s*\[[0-9]+:[0-9]{1,2}(?:[.,][0-9]{1,3})?\])+)(.*)$", RegexOptions.Compiled);
    private static readonly Regex BracketStampRegex = new(@"\[([^\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex WordStampRegex = new(@"<([^<>]*)>", RegexOptions.Compiled);
    private static readonly Regex LineSplitRegex = new(@"\r\n|\r|\n", RegexOptions.Compiled);

    private sealed class TimedEntry
    {
        public long TimeMs;
        public string Body = "";
    }

    private sealed class ElrcItem
    {
        public string Text = "";
        public long StartMs;
        public bool HasEnd;
        public long EndMs;
    }

    // ---- Zeitformat: Anzeige/Export mm:ss.xx (10-ms-Raster), ParseTime akzeptiert mm:ss(.xxx) und hh:mm:ss(.xxx) ----

    public static string FormatTime(long ms)
    {
        if (ms < 0) ms = 0;
        long cs = (long)Math.Floor(ms / 10.0 + 0.5);
        long totalSec = cs / 100;
        long frac = cs % 100;
        long min = totalSec / 60;
        long sec = totalSec % 60;
        return $"{min:00}:{sec:00}.{frac:00}";
    }

    public static string FormatTime(double ms)
    {
        if (!double.IsFinite(ms) || ms <= 0) return FormatTime(0L);
        return FormatTime(ms >= long.MaxValue ? long.MaxValue : (long)Math.Round(ms));
    }

    public static long? ParseTime(string? text)
    {
        if (text is null) return null;
        string s = text.Trim();
        if (s.Length == 0) return null;
        var match = TimeRegex.Match(s);
        if (!match.Success) return null;
        long h = match.Groups[1].Success ? long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        long min = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        long sec = long.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        if (sec > 59) return null;
        long frac = match.Groups[4].Success
            ? long.Parse((match.Groups[4].Value + "000")[..3], CultureInfo.InvariantCulture)
            : 0;
        try
        {
            checked
            {
                return ((h * 60 + min) * 60 + sec) * 1000 + frac;
            }
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    public static long Round10(double ms) => (long)(Math.Floor(ms / 10.0 + 0.5) * 10);

    // ---- LRC/ELRC einlesen und Wortzeiten bestimmen ----

    public static TimingResult Build(string? text, TimingMode mode)
    {
        var result = new TimingResult();
        string normalized = (text ?? "").TrimStart('\uFEFF');
        string[] rawLines = LineSplitRegex.Split(normalized);
        var timed = new List<TimedEntry>();
        bool sawAnything = false;

        for (int li = 0; li < rawLines.Length; li++)
        {
            string line = rawLines[li].Trim();
            if (line.Length == 0) continue;

            if (MetadataRegex.IsMatch(line))
            {
                result.Metadata.Add(line);
                sawAnything = true;
                continue;
            }

            bool timedLine = false;
            var tm = LineStampRegex.Match(line);
            if (tm.Success)
            {
                var stamps = new List<long>();
                bool ok = true;
                foreach (Match one in BracketStampRegex.Matches(tm.Groups[1].Value))
                {
                    long? t = ParseTime(one.Groups[1].Value);
                    if (t is null)
                    {
                        ok = false;
                        break;
                    }
                    stamps.Add(t.Value);
                }
                if (ok && stamps.Count > 0)
                {
                    string body = tm.Groups[2].Value;
                    foreach (long stamp in stamps)
                    {
                        timed.Add(new TimedEntry { TimeMs = stamp, Body = body });
                        sawAnything = true;
                        if (Collapse(body).Length == 0)
                            result.Notices.Add($"Zeile {li + 1}: Zeitstempel ohne Text ({FormatTime(stamp)}).");
                    }
                    timedLine = true;
                }
            }

            if (!timedLine)
            {
                sawAnything = true;
                result.Notices.Add($"Zeile {li + 1}: Zeile ohne Zeitstempel – sie wird im ELRC nicht ausgegeben.");
            }
        }

        if (timed.Count == 0)
        {
            result.Ok = false;
            result.Errors.Add("Keine Zeilen mit Zeitstempel gefunden.");
            if (!sawAnything)
                result.Errors.Add("Keine verwertbaren Zeilen gefunden. Bitte eine LRC-Datei einfügen.");
            RecomputeStats(result);
            return result;
        }

        var seenWarnings = new HashSet<string>();
        var seenEmpty = false;
        int outIndex = 0;
        for (int i = 0; i < timed.Count; i++)
        {
            TimedEntry entry = timed[i];
            long start = entry.TimeMs;
            bool isLast = i == timed.Count - 1;
            long nextStart = isLast ? 0 : timed[i + 1].TimeMs;
            bool windowBad = !isLast && nextStart <= start;

            List<ElrcItem>? elrcItems = ParseElrcItems(entry.Body, start);
            List<string>? tokens = elrcItems is null ? SplitWords(entry.Body, mode) : null;
            string lineText = elrcItems is not null
                ? string.Join(" ", elrcItems.Select(item => item.Text))
                : string.Join(" ", tokens!);
            string rawText = elrcItems is not null ? lineText : Collapse(entry.Body);

            if (lineText.Length == 0)
            {
                if (!seenEmpty && result.Warnings.Count < 40)
                {
                    seenEmpty = true;
                    result.Warnings.Add(new TimingWarning { LineIndex = 0, Reason = "Leere Zeile ohne Text wird übersprungen." });
                }
                continue;
            }

            long end;
            if (isLast)
                end = EstimateEnd(start, rawText.Length);
            else if (windowBad)
                end = start + 2000;
            else
                end = nextStart;

            List<TimingWord> words;
            bool explicitLastEnd = false;
            if (elrcItems is not null)
            {
                words = new List<TimingWord>(elrcItems.Count);
                foreach (ElrcItem item in elrcItems)
                {
                    long wordEnd = item.HasEnd ? item.EndMs : end;
                    if (wordEnd < item.StartMs) wordEnd = item.StartMs;
                    words.Add(new TimingWord
                    {
                        Text = item.Text,
                        StartMs = item.StartMs,
                        EndMs = wordEnd,
                        Source = TimingSource.Original,
                    });
                }
                explicitLastEnd = elrcItems.Count > 0 && elrcItems[^1].HasEnd;
            }
            else
            {
                words = InterpolateWords(tokens!, start, end, mode);
            }

            if (words.Count == 0)
            {
                if (!seenEmpty && result.Warnings.Count < 40)
                {
                    seenEmpty = true;
                    result.Warnings.Add(new TimingWarning { LineIndex = 0, Reason = "Leere Zeile ohne Text wird übersprungen." });
                }
                continue;
            }

            outIndex++;
            var line = new TimingLine
            {
                Index = outIndex,
                TimeMs = start,
                Text = lineText,
                RawText = rawText,
                Words = words,
            };
            result.Lines.Add(line);
            long span = Math.Max(0, words[^1].EndMs - start);
            AddLineWarnings(result, line, mode, span, windowBad, isLast && !explicitLastEnd, seenWarnings);
        }

        if (result.Lines.Count == 0)
        {
            result.Ok = false;
            result.Errors.Add("Keine Zeilen mit Zeitstempel gefunden.");
        }
        else
        {
            result.Ok = true;
        }
        RecomputeStats(result);
        return result;
    }

    private static long EstimateEnd(long start, int textLength) =>
        Round10(start + Math.Min(12000, Math.Max(2500, textLength * 75.0)));

    private static List<ElrcItem>? ParseElrcItems(string body, long lineStart)
    {
        var matches = new List<(int Index, int Length, long Time)>();
        foreach (Match m in WordStampRegex.Matches(body))
        {
            long? time = ParseTime(m.Groups[1].Value);
            if (time is not null)
                matches.Add((m.Index, m.Length, time.Value));
        }
        if (matches.Count == 0) return null;

        var items = new List<ElrcItem>();
        string prefix = Collapse(body[..matches[0].Index]);
        if (prefix.Length > 0)
        {
            items.Add(new ElrcItem
            {
                Text = prefix,
                StartMs = lineStart,
                HasEnd = true,
                EndMs = Math.Max(lineStart, matches[0].Time),
            });
        }
        for (int k = 0; k < matches.Count; k++)
        {
            int from = matches[k].Index + matches[k].Length;
            int to = k + 1 < matches.Count ? matches[k + 1].Index : body.Length;
            string word = Collapse(body[from..to]);
            if (word.Length == 0) continue;
            bool hasEnd = k + 1 < matches.Count;
            items.Add(new ElrcItem
            {
                Text = word,
                StartMs = matches[k].Time,
                HasEnd = hasEnd,
                EndMs = hasEnd ? matches[k + 1].Time : 0,
            });
        }
        return items;
    }

    internal static List<TimingWord> InterpolateWords(IReadOnlyList<string> tokens, long lineStart, long lineEnd, TimingMode mode)
    {
        var words = new List<TimingWord>();
        if (tokens.Count == 0) return words;
        if (lineEnd < lineStart) lineEnd = lineStart;

        double[] weights = tokens.Select(token => TokenWeight(token, mode)).ToArray();
        double total = weights.Sum();
        long span = lineEnd - lineStart;
        long[] starts = new long[tokens.Count];
        double cum = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            starts[i] = i == 0 ? lineStart : Round10(lineStart + span * cum / total);
            cum += weights[i];
        }
        starts[0] = lineStart;
        for (int j = 1; j < starts.Length; j++)
        {
            if (starts[j] < starts[j - 1]) starts[j] = starts[j - 1];
            if (starts[j] > lineEnd) starts[j] = lineEnd;
        }
        for (int k = 0; k < tokens.Count; k++)
        {
            long s = starts[k];
            long e = k < tokens.Count - 1 ? starts[k + 1] : lineEnd;
            if (e < s) e = s;
            words.Add(new TimingWord
            {
                Text = tokens[k],
                StartMs = s,
                EndMs = e,
                Source = k == 0 ? TimingSource.Original : TimingSource.Interpolated,
            });
        }
        return words;
    }

    // ---- Zeile(n) auf Schätzung zurücksetzen ----

    public static void ResetLine(TimingResult result, int lineIndex, TimingMode mode)
    {
        int pos = result.Lines.FindIndex(line => line.Index == lineIndex);
        if (pos < 0) return;
        InterpolateLineInPlace(result, pos, mode);
        RecomputeWarnings(result, mode);
        RecomputeStats(result);
    }

    public static void ResetAll(TimingResult result, TimingMode mode)
    {
        for (int pos = 0; pos < result.Lines.Count; pos++)
            InterpolateLineInPlace(result, pos, mode);
        RecomputeWarnings(result, mode);
        RecomputeStats(result);
    }

    private static void InterpolateLineInPlace(TimingResult result, int pos, TimingMode mode)
    {
        TimingLine line = result.Lines[pos];
        long start = line.TimeMs;
        long end;
        if (pos + 1 < result.Lines.Count)
        {
            long nextStart = result.Lines[pos + 1].TimeMs;
            end = nextStart > start ? nextStart : start + 2000;
        }
        else
        {
            string raw = line.RawText.Length > 0 ? line.RawText : Collapse(line.Text);
            end = EstimateEnd(start, raw.Length);
        }
        string source = line.RawText.Length > 0 ? line.RawText : line.Text;
        List<string> tokens = SplitWords(source, mode);
        line.Words = InterpolateWords(tokens, start, end, mode);
        line.Text = string.Join(" ", tokens);
        if (line.RawText.Length == 0) line.RawText = Collapse(source);
    }

    // ---- Manuelles Setzen und Tippen ----

    public static SetTimeResult SetWordTime(TimingResult result, int lineIndex, int wordIndex, bool isEnd, string value)
    {
        long? parsed = ParseTime(value);
        if (parsed is null) return SetTimeResult.Fail("Ungültiges Zeitformat (mm:ss.xx)");
        return SetWordTime(result, lineIndex, wordIndex, isEnd, parsed.Value);
    }

    public static SetTimeResult SetWordTime(TimingResult result, int lineIndex, int wordIndex, bool isEnd, long ms)
    {
        ms = Round10(ms);
        if (ms < 0) return SetTimeResult.Fail("Zeit darf nicht negativ sein.");
        TimingLine? line = FindLine(result, lineIndex);
        if (line is null) return SetTimeResult.Fail("Zeile nicht gefunden.");
        if (wordIndex < 0 || wordIndex >= line.Words.Count) return SetTimeResult.Fail("Wort nicht gefunden.");

        var words = line.Words;
        TimingWord word = words[wordIndex];
        long lineEnd = words[^1].EndMs;

        if (!isEnd)
        {
            if (wordIndex == 0)
                return SetTimeResult.Fail("Der Start des ersten Wortes ist der Zeilen-Timestamp und nicht editierbar.");
            TimingWord prev = words[wordIndex - 1];
            if (ms <= prev.StartMs)
                return SetTimeResult.Fail("Start muss nach dem Start des vorherigen Wortes liegen.");
            if (ms >= lineEnd)
                return SetTimeResult.Fail("Start muss vor dem Ende der Zeile liegen.");
            word.StartMs = ms;
            prev.EndMs = ms;
            if (word.EndMs < ms)
            {
                word.EndMs = ms;
                if (wordIndex < words.Count - 1)
                {
                    TimingWord nx = words[wordIndex + 1];
                    nx.StartMs = ms;
                    if (nx.EndMs < ms) nx.EndMs = ms;
                    for (int j = wordIndex + 1; j < words.Count; j++)
                    {
                        if (words[j].StartMs < words[j - 1].StartMs) words[j].StartMs = words[j - 1].StartMs;
                        if (words[j].StartMs > lineEnd) words[j].StartMs = lineEnd;
                        if (words[j].EndMs < words[j].StartMs) words[j].EndMs = words[j].StartMs;
                    }
                }
            }
            word.Source = TimingSource.Original;
        }
        else
        {
            if (ms <= word.StartMs)
                return SetTimeResult.Fail("Ende muss nach dem Start liegen.");
            if (wordIndex == words.Count - 1)
            {
                int pos = result.Lines.IndexOf(line);
                TimingLine? nextLine = pos >= 0 && pos + 1 < result.Lines.Count ? result.Lines[pos + 1] : null;
                if (nextLine is not null && ms > nextLine.TimeMs)
                    return SetTimeResult.Fail($"Ende muss vor dem Start der nächsten Zeile liegen (max. {FormatTime(nextLine.TimeMs)}).");
                word.EndMs = ms;
            }
            else
            {
                TimingWord nx = words[wordIndex + 1];
                if (ms > nx.EndMs)
                    return SetTimeResult.Fail("Ende muss vor dem Ende des nächsten Wortes liegen.");
                word.EndMs = ms;
                nx.StartMs = ms;
            }
            word.Source = TimingSource.Original;
        }

        RecomputeStats(result);
        return SetTimeResult.Success();
    }

    public static SetTimeResult SetWordStartAt(TimingResult result, int lineIndex, int wordIndex, double positionMs, long windowStartMs, long windowEndMs)
    {
        TimingLine? line = FindLine(result, lineIndex);
        if (line is null) return SetTimeResult.Fail("Zeile nicht gefunden.");
        if (wordIndex < 0 || wordIndex >= line.Words.Count) return SetTimeResult.Fail("Wort nicht gefunden.");
        if (wordIndex == 0)
            return SetTimeResult.Fail("Das erste Wort beginnt mit dem Zeilen-Timestamp.");

        long max = windowEndMs - 10;
        if (max < windowStartMs) max = windowStartMs;
        double clamped = double.IsNaN(positionMs)
            ? windowStartMs
            : Math.Min(Math.Max(positionMs, windowStartMs), max);
        return SetWordTime(result, lineIndex, wordIndex, false, Round10(clamped));
    }

    private static TimingLine? FindLine(TimingResult result, int lineIndex)
    {
        foreach (TimingLine line in result.Lines)
            if (line.Index == lineIndex) return line;
        if (lineIndex >= 1 && lineIndex <= result.Lines.Count) return result.Lines[lineIndex - 1];
        return null;
    }

    // ---- Ausgabe ----

    public static string ToElrc(TimingResult result)
    {
        var lines = new List<string>();
        foreach (string meta in result.Metadata)
        {
            string trimmed = meta.Trim();
            if (trimmed.Length > 0) lines.Add(trimmed);
        }
        foreach (TimingLine line in result.Lines)
        {
            if (line.Words.Count == 0) continue;
            var builder = new StringBuilder();
            builder.Append('[').Append(FormatTime(line.TimeMs)).Append(']');
            for (int i = 0; i < line.Words.Count; i++)
            {
                TimingWord word = line.Words[i];
                if (i > 0) builder.Append(' ');
                builder.Append('<').Append(FormatTime(word.StartMs)).Append('>').Append(word.Text);
                bool last = i == line.Words.Count - 1;
                if (last || word.EndMs != line.Words[i + 1].StartMs)
                    builder.Append('<').Append(FormatTime(word.EndMs)).Append('>');
            }
            lines.Add(builder.ToString());
        }
        return string.Join("\n", lines);
    }

    // ---- Zeilen-Zustand ----

    public static int NextUnsetWord(TimingLine line)
    {
        for (int i = 1; i < line.Words.Count; i++)
            if (line.Words[i].Source != TimingSource.Original) return i;
        return -1;
    }

    public static bool IsLineAdjusted(TimingLine line) =>
        line.Words.Skip(1).Any(word => word.Source == TimingSource.Original);

    public static bool IsLineDone(TimingLine line) =>
        line.Words.Count <= 1 || line.Words.Skip(1).All(word => word.Source == TimingSource.Original);

    // ---- Strophen ----

    public static StanzaPlan BuildStanzas(IReadOnlyList<TimingLine> lines, long minGapMs = 6000)
    {
        var plan = new StanzaPlan();
        if (lines is null || lines.Count == 0) return plan;

        var gaps = new List<double>();
        for (int i = 1; i < lines.Count; i++)
            gaps.Add(lines[i].TimeMs - lines[i - 1].TimeMs);
        double threshold = Math.Max(minGapMs, 2 * Median(gaps));

        var groups = new List<List<int>>();
        var current = new List<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0 && gaps[i - 1] >= threshold && current.Count > 0)
            {
                groups.Add(current);
                current = new List<int>();
            }
            current.Add(lines[i].Index);
        }
        if (current.Count > 0) groups.Add(current);

        for (int g = 0; g < groups.Count; g++)
        {
            int number = g + 1;
            plan.Stanzas.Add(new TimingStanza { Number = number, LineIndexes = groups[g] });
            foreach (int index in groups[g])
                plan.StanzaOfLine[index] = number;
        }
        return plan;
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(value => value).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    public static int NextStanzaNumber(StanzaPlan plan, int stanzaNumber)
    {
        for (int i = 0; i < plan.Stanzas.Count; i++)
        {
            if (plan.Stanzas[i].Number == stanzaNumber)
                return i + 1 < plan.Stanzas.Count ? plan.Stanzas[i + 1].Number : 0;
        }
        return 0;
    }

    public static List<TimingLine> StanzaLines(StanzaPlan plan, TimingResult result, int stanzaNumber)
    {
        var lines = new List<TimingLine>();
        TimingStanza? stanza = plan.Stanzas.FirstOrDefault(item => item.Number == stanzaNumber);
        if (stanza is null) return lines;
        var byIndex = new Dictionary<int, TimingLine>();
        foreach (TimingLine line in result.Lines)
            byIndex[line.Index] = line;
        foreach (int index in stanza.LineIndexes)
            if (byIndex.TryGetValue(index, out TimingLine? line))
                lines.Add(line);
        return lines;
    }

    public static bool IsStanzaDone(StanzaPlan plan, TimingResult result, int stanzaNumber)
    {
        List<TimingLine> lines = StanzaLines(plan, result, stanzaNumber);
        return lines.Count > 0 && lines.All(IsLineDone);
    }

    // ---- Statistik ----

    public static void RecomputeStats(TimingResult result)
    {
        var stats = new TimingStats { Lines = result.Lines.Count };
        foreach (TimingLine line in result.Lines)
        {
            foreach (TimingWord word in line.Words)
            {
                stats.Words++;
                if (word.Source == TimingSource.Original) stats.Original++;
                else stats.Interpolated++;
            }
        }
        result.Stats = stats;
    }

    // ---- Warnungen ----

    private static void AddLineWarnings(
        TimingResult result,
        TimingLine line,
        TimingMode mode,
        long span,
        bool windowBad,
        bool lastEstimated,
        HashSet<string> seen)
    {
        void Add(string reason)
        {
            if (result.Warnings.Count >= 40) return;
            string key = line.Index + "|" + reason;
            if (!seen.Add(key)) return;
            result.Warnings.Add(new TimingWarning { LineIndex = line.Index, Reason = reason });
        }

        if (windowBad)
            Add("Zeitfenster ungültig (nächste Zeile startet nicht später) – 2 s angenommen.");
        if (lastEstimated)
            Add("Letzte Zeile: Ende geschätzt (kein Folgestart vorhanden).");

        string text = line.Text;
        if (span / (double)Math.Max(1, text.Length) > 250)
            Add("Mögliche Pause oder Dehnung in der Zeile (Zeitfenster sehr lang für den Text).");

        bool fastShort = line.Words.Any(word => word.EndMs - word.StartMs < 120);
        int syllables = CountVowelGroups(text);
        double rate = span > 0 ? syllables / (span / 1000.0) : 0;
        if (fastShort || rate > 7)
        {
            string suffix = rate > 7
                ? " (ca. " + rate.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " Silben/Sek.)"
                : "";
            Add("Schneller Lauf / Rap: Wort-Timing hier besonders unsicher" + suffix + ".");
        }

        var seenElong = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < line.Words.Count; i++)
        {
            TimingWord word = line.Words[i];
            bool lastWord = i == line.Words.Count - 1;
            bool hold = IsElongated(word.Text) || HasRepeatedVowel(word.Text) ||
                        (lastWord && EndsWithVowelOrRepeat(word.Text));
            if (hold && seenElong.Add(StripEdges(word.Text)))
                Add("Mögliche Dehnung bei „" + word.Text + "“ – Ende ggf. verlängern.");
        }

        if (mode == TimingMode.Word)
        {
            bool hasLong = line.Words.Any(word => word.Text.Length > 9);
            if (hasLong) Add("Lange Wörter (> 9 Zeichen): Wort-Timing nur geschätzt.");
        }
    }

    private static void RecomputeWarnings(TimingResult result, TimingMode mode)
    {
        result.Warnings.RemoveAll(warning => warning.LineIndex > 0);
        var seen = new HashSet<string>();
        foreach (TimingWarning existing in result.Warnings)
            seen.Add(existing.LineIndex + "|" + existing.Reason);

        for (int i = 0; i < result.Lines.Count; i++)
        {
            TimingLine line = result.Lines[i];
            if (line.Words.Count == 0) continue;
            bool isLast = i == result.Lines.Count - 1;
            bool windowBad = !isLast && result.Lines[i + 1].TimeMs <= line.TimeMs;
            long span = Math.Max(0, line.Words[^1].EndMs - line.TimeMs);
            string raw = line.RawText.Length > 0 ? line.RawText : line.Text;
            bool lastEstimated = isLast && line.Words[^1].EndMs == EstimateEnd(line.TimeMs, raw.Length);
            AddLineWarnings(result, line, mode, span, windowBad, lastEstimated, seen);
        }
    }

    // ---- Text-/Silben-Helfer ----

    private static string Collapse(string? text) => SpaceRuns.Replace(text ?? "", " ").Trim();

    private static bool IsVowel(char c) => Vowels.IndexOf(char.ToLowerInvariant(c)) >= 0;

    private static string StripEdges(string s)
    {
        int a = 0;
        int b = s.Length;
        while (a < b && !char.IsLetter(s[a])) a++;
        while (b > a && !char.IsLetter(s[b - 1])) b--;
        return s[a..b].ToLowerInvariant();
    }

    private static double TokenWeight(string text, TimingMode mode)
    {
        double weight = Math.Max(1.5, text.Length);
        if (mode != TimingMode.Syllable && FunctionWords.Contains(StripEdges(text)))
            weight *= 0.75;
        return weight;
    }

    private static List<string> SplitWords(string text, TimingMode mode)
    {
        string collapsed = Collapse(text);
        var tokens = new List<string>();
        if (collapsed.Length == 0) return tokens;
        foreach (string word in collapsed.Split(' '))
        {
            if (word.Length == 0) continue;
            if (mode != TimingMode.Syllable)
            {
                tokens.Add(word);
                continue;
            }
            List<string> parts = SplitSyllables(word);
            if (parts.Count <= 1) tokens.Add(word);
            else tokens.AddRange(parts);
        }
        return tokens;
    }

    private static List<string> SplitSyllables(string word)
    {
        var chars = word.ToCharArray();
        int a = 0;
        while (a < chars.Length && !char.IsLetter(chars[a])) a++;
        int b = chars.Length;
        while (b > a && !char.IsLetter(chars[b - 1])) b--;
        if (b - a < 2) return [word];
        string prefix = new(chars, 0, a);
        string core = new(chars, a, b - a);
        string suffix = new(chars, b, chars.Length - b);
        List<string> parts = SyllabifyWord(core);
        parts[0] = prefix + parts[0];
        parts[^1] += suffix;
        return parts;
    }

    private static List<string> SyllabifyWord(string core)
    {
        char[] chars = core.ToCharArray();
        char[] lower = new char[chars.Length];
        for (int i = 0; i < chars.Length; i++) lower[i] = char.ToLowerInvariant(chars[i]);

        var groups = new List<(int Start, int End)>();
        int pos = 0;
        while (pos < lower.Length)
        {
            if (IsVowel(lower[pos]))
            {
                int st = pos;
                while (pos < lower.Length && IsVowel(lower[pos])) pos++;
                groups.Add((st, pos));
            }
            else pos++;
        }
        if (groups.Count <= 1) return [core];

        string lowerStr = new(lower);
        var bounds = new List<int>();
        for (int g = 0; g < groups.Count - 1; g++)
        {
            int cStart = groups[g].End;
            int cEnd = groups[g + 1].Start;
            int k = cEnd - cStart;
            int boundary;
            if (k <= 1) boundary = cStart;
            else
            {
                string cluster = lowerStr.Substring(cStart, k);
                if (k >= 3 && cluster.EndsWith("sch", StringComparison.Ordinal)) boundary = cStart + k - 3;
                else if (Digraphs.Contains(cluster[^2..])) boundary = cStart + k - 2;
                else boundary = cStart + k - 1;
            }
            if (boundary > 0 && boundary < chars.Length && (bounds.Count == 0 || boundary > bounds[^1]))
                bounds.Add(boundary);
        }
        while (bounds.Count > 3) bounds.RemoveAt(bounds.Count - 1);
        if (bounds.Count == 0) return [core];

        var parts = new List<string>();
        int prev = 0;
        foreach (int boundary in bounds)
        {
            parts.Add(new string(chars, prev, boundary - prev));
            prev = boundary;
        }
        parts.Add(new string(chars, prev, chars.Length - prev));
        parts.RemoveAll(part => part.Length == 0);
        return parts;
    }

    private static int CountVowelGroups(string text)
    {
        string lower = text.ToLowerInvariant();
        int groups = 0;
        bool inVowel = false;
        foreach (char c in lower)
        {
            bool vowel = IsVowel(c);
            if (vowel && !inVowel) groups++;
            inVowel = vowel;
        }
        return Math.Max(1, groups);
    }

    private static bool EndsWithVowelOrRepeat(string word)
    {
        string stripped = StripEdges(word);
        if (stripped.Length == 0) return false;
        char last = stripped[^1];
        char prev = stripped.Length > 1 ? stripped[^2] : '\0';
        if (last == prev && IsVowel(last)) return true;
        return IsVowel(last);
    }

    private static bool HasRepeatedVowel(string word)
    {
        string stripped = StripEdges(word);
        for (int i = 1; i < stripped.Length; i++)
        {
            if (stripped[i] == stripped[i - 1] && IsVowel(stripped[i])) return true;
        }
        return false;
    }

    private static bool IsElongated(string word) => Elongated.Contains(StripEdges(word));
}
