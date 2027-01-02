using System;
using Lilt.MotionPrototype;

int checks = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    checks++;
}

var lines = LyricTimeline.Parse("""
    Titel
    [00:01.00]<00:01.00>Eins <00:02.00>zwei<00:02.25>
    [00:03.00]
    [00:04.00]Eine ganze Zeile
    [00:06.00]<00:06.00>Schluss
    """);
Check(LyricMotion.FindLine(lines, 0) == -1, "The untimed title must not be highlighted");
Check(LyricMotion.FindLine(lines, 1) == 1, "The first line starts exactly on its cue");
Check(LyricMotion.FindLine(lines, 3.5) == 2, "A blank cue ends the previous highlight");
Check(LyricMotion.FindLine(lines, 12) == 4, "Stay on the last line");
Check(LyricMotion.FindLine(lines, 1.9) == 1, "Find the earlier line again after rewind");
Check(LyricMotion.FindLine([], 42) == -1, "Handle empty files");
Check(LyricMotion.FindLine(LyricTimeline.Parse("Text"), 12) == -1, "No simulated cues");

var first = lines[1].Words[0];
var second = lines[1].Words[1];
var half = LyricMotion.Sample(first, 3, 1.5, true);
Check(half.Fill == 0.5 && half.Lift > 0, "Ink tracks the timestamp interval and the word lifts");
Check(LyricMotion.Sample(first, 3, 1.5, true) == half, "Paused playback must hold the pose");
Check(LyricMotion.Sample(first, 3, 2, true) == new WordPose(1, 0), "Previous word settles");
Check(LyricMotion.Sample(second, 3, 2.125, true).Fill == 0.5, "Use the explicit end marker");
Check(LyricMotion.Sample(second, 3, 1.75, true) == new WordPose(0, 0), "Rewind clears ink");
Check(LyricMotion.Sample(first, 3, 1.01, false) == new WordPose(1, 0), "Static active word");
Check(LyricMotion.Sample(second, 3, 1.8, false) == new WordPose(0, 0), "Static upcoming word");
var lrc = LyricTimeline.Parse("[00:04.00]Rot Orange")[0];
var sweep = LyricMotion.PlaybackWords(lrc, 7);
Check(sweep.Count == 2 && sweep[0].Text + sweep[1].Text == "Rot Orange", "Wrap words in reading order with a space");
Check(sweep[0].Start == 4 && sweep[0].End == 5 && sweep[1].Start == 5 && sweep[1].End == 7,
    "Distribute a line by word length, ending at the next cue");
Check(LyricMotion.Sample(sweep[0], 7, 4.5, true).Fill == 0.5 &&
      LyricMotion.Sample(sweep[1], 7, 4.5, true).Fill == 0, "Start at the left edge of the first word");
Check(LyricMotion.Sample(sweep[0], 7, 6, true).Fill == 1 &&
      LyricMotion.Sample(sweep[1], 7, 6, true).Fill == 0.5, "Leave the sung part dark behind the sweep");
Check(lrc.Words.Count == 1 && lrc.Words[0].Start == null, "Estimated times must not leak into the editor");
Check(LyricMotion.PlaybackWords(lines[1], 3)[1] == second, "Keep enhanced LRC closing stamps");
Check(LyricMotion.PlaybackWords(lines[0], 1)[0].Start == null, "Leave untimed prose alone");
Check(LyricMotion.PlaybackWords(lines[2], 4).Count == 0, "Respect blank cues");
Check(LyricMotion.PlaybackWords(lrc, null)[^1].End is > 4 and < 10, "Finish the last line without another cue");
Check(LyricMotion.PlaybackWords(lrc, 32)[^1].End is > 4 and < 10, "Avoid drawing through a long instrumental");
Check(LyricMotion.PlaybackWords(lrc, 4)[^1].End == 4, "Duplicate timestamps have a zero-length window");
Check(LyricMotion.Sample(lines[4].Words[0], null, 7, true) == new WordPose(1, 0), "Last word settles without a closing marker");
Check(LyricMotion.Sample(first, 1.5, 1.25, true).Fill == 0.5, "A new line cuts off the prior word");
Check(LyricMotion.Sample(new LyricWord("x", 1, 1), 2, 1, true) == new WordPose(1, 0), "Coincident stamps never divide by zero");
Check(LyricMotion.ShouldFollow(1, 2, 2.98, 3.01, true), "Glide across an ordinary line change");
Check(!LyricMotion.ShouldFollow(1, 2, 2.98, 3.01, false), "Paused scrubbing does not glide");
Check(!LyricMotion.ShouldFollow(1, 2, double.NaN, 3, true), "Jump to an explicitly selected cue");
Check(!LyricMotion.ShouldFollow(2, 1, 3.05, 2.95, true), "Small backwards jumps must snap");
Check(!LyricMotion.ShouldFollow(1, 2, 1.25, 3.01, true), "Long forward jumps must snap");
Console.WriteLine($"{checks} lyric motion checks passed.");

int lyricChecks = checks;
var desktop = HomeLayout.For(1264, 780);
Check(desktop.Sidebar >= 300 && !desktop.Stacked, "Desktop shows recent tracks alongside both actions");
Check(desktop.Diameter > 500 && desktop.DiscLeft < 0, "A large sleeve crop anchors the desktop");
foreach (double width in new[] { 320, 480, 640, 760, 960, 980, 1024, 1264, 1920, 2560 })
{
    var layout = HomeLayout.For(width, 720);
    Check(layout.DiscLeft + layout.Diameter <= layout.ArtWidth + 0.1, "The vinyl stays outside the controls");
    Check(layout.DiscLeft + layout.Diameter * 0.32 >= 0, "Keep the printed label in view");
    Check(layout.Stacked || width - layout.Sidebar - layout.ArtWidth >= 360, "Allow space for German actions");
}
Check(HomeLayout.For(380, 660) is { Stacked: true, Sidebar: 0 }, "Stack artwork, actions and history on a phone-sized window");
Check(HomeLayout.For(890, 500).Sidebar == 0, "Do not squeeze recent tracks into a narrow column");
Check(HomeLayout.For(1024, 450).Diameter <= 450, "Avoid clipping the record vertically");
var ultrawide = HomeLayout.For(2400, 500);
Check(ultrawide.DiscLeft >= 180, "Keep the vinyl near the actions when a short window limits the diameter");
Check(HomeLayout.For(2560, 1360).DiscLeft < 0, "Keep the edge crop at full desktop size");
Check(HomeLayout.HistoryHeight(328, 108) >= 222, "Keep a row below the heading in very short windows");
Check(double.IsNaN(HomeLayout.HistoryHeight(0, 108)), "Let stacked history grow inside the page scroller");
Check(HomeLayout.ShouldSpin(true, true, true), "Animate the visible home screen");
Check(!HomeLayout.ShouldSpin(false, true, true), "Stop when Windows motion is off");
Check(!HomeLayout.ShouldSpin(true, false, true), "Pause while the studio or player is open");
Check(!HomeLayout.ShouldSpin(true, true, false), "Pause when the window is inactive");
Console.WriteLine($"{checks - lyricChecks} home screen checks passed.");
