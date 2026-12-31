using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;
using Windows.Storage.Pickers;

namespace Lilt.MotionPrototype;

public sealed class TimingStudioWindow : Window
{
    private sealed class Line
    {
        public double? Start;
        public List<LyricWord> Words = [];
        public string Text => string.Concat(Words.Select(word => word.Text));
    }

    private readonly MediaPlayer? player;
    private readonly string? songPath;
    private readonly List<Line> lines = [];
    private readonly List<string> metadata = [];
    private readonly ListView linePicker = new();
    private readonly ListView wordPicker = new();
    private readonly NumberBox lineStart = TimeBox("Zeilenstart (Sekunden)");
    private readonly NumberBox wordStart = TimeBox("Wortstart (Sekunden)");
    private readonly NumberBox wordEnd = TimeBox("Wortende (optional, Sekunden)");
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock clock = new() { Text = "0:00.000" };
    private readonly TextBox review = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool closed;
    private bool exporting;

    public event Action<string>? LyricsApplied;

    public TimingStudioWindow(string? lyricsText, string? songPath, MediaPlayer? player = null)
    {
        this.player = player;
        this.songPath = songPath;
        Title = "LILT Timing-Studio";
        var root = new Grid { Padding = new Thickness(18), RowSpacing = 10, RequestedTheme = ElementTheme.Light };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = root;

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new TextBlock { Text = "Timing-Studio", FontSize = 24 });
        header.Children.Add(Button("Lyrics eingeben …", () => EditText(root.XamlRoot)));
        if (player is not null)
        {
            header.Children.Add(Button("Play / Pause", () =>
            {
                if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) player.Pause();
                else player.Play();
            }));
            header.Children.Add(Button("Zur Zeile springen", () =>
            {
                if (SelectedLine?.Start is double start && player.PlaybackSession.CanSeek)
                    player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, start));
            }));
            header.Children.Add(clock);
            timer.Tick += (_, _) => clock.Text = Stamp(player.PlaybackSession.Position.TotalSeconds);
            timer.Start();
        }
        root.Children.Add(header);
        Grid.SetRow(status, 2);
        root.Children.Add(status);

        var steps = new Pivot();
        Grid.SetRow(steps, 1);
        root.Children.Add(steps);
        var split = new Grid { ColumnSpacing = 16 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        split.Children.Add(linePicker);
        linePicker.SelectionChanged += (_, _) => ShowLine();
        var edits = new Grid { RowSpacing = 8 };
        edits.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        edits.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        edits.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(edits, 1);
        split.Children.Add(edits);
        var lineFields = new StackPanel { Spacing = 5 };
        lineFields.Children.Add(lineStart);
        lineFields.Children.Add(TimeButtons("Zeilenstart speichern", "Zeilenstart jetzt setzen", SaveLine, value => lineStart.Value = value));
        edits.Children.Add(lineFields);
        Grid.SetRow(wordPicker, 1);
        wordPicker.SelectionChanged += (_, _) => ShowWord();
        edits.Children.Add(wordPicker);
        var wordFields = new StackPanel { Spacing = 5 };
        var wordTimes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        wordTimes.Children.Add(wordStart);
        wordTimes.Children.Add(wordEnd);
        wordFields.Children.Add(wordTimes);
        wordFields.Children.Add(TimeButtons("Wortzeit speichern", "Wortstart jetzt setzen", SaveWord, value => wordStart.Value = value));
        if (player is not null)
            wordFields.Children.Add(Button("Wortende jetzt setzen", () => wordEnd.Value = player.PlaybackSession.Position.TotalSeconds));
        Grid.SetRow(wordFields, 2);
        edits.Children.Add(wordFields);
        steps.Items.Add(new PivotItem { Header = "Zeiten setzen", Content = split });

        var reviewPane = new Grid { RowSpacing = 10 };
        reviewPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        reviewPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        reviewPane.Children.Add(review);
        var reviewActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        reviewActions.Children.Add(Button("Im Player anwenden", () =>
        {
            if (TrySerialize(out var text)) LyricsApplied?.Invoke(text);
        }));
        var export = new Button { Content = "ELRC exportieren …" };
        export.Click += async (_, _) => await ExportElrc();
        reviewActions.Children.Add(export);
        Grid.SetRow(reviewActions, 1);
        reviewPane.Children.Add(reviewActions);
        steps.Items.Add(new PivotItem { Header = "Prüfen und exportieren", Content = reviewPane });
        steps.SelectionChanged += (_, _) => { if (steps.SelectedIndex == 1) RefreshReview(); };
        Closed += (_, _) => { closed = true; timer.Stop(); };
        LoadText(lyricsText ?? "");
    }

    private static NumberBox TimeBox(string header) => new()
    {
        Header = header, Minimum = -TimeSpan.MaxValue.TotalSeconds,
        Maximum = TimeSpan.MaxValue.TotalSeconds, SmallChange = 0.1, MinWidth = 105,
    };

    private static Button Button(string label, Action click)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => click();
        return button;
    }

    private StackPanel TimeButtons(string label, string stampLabel, Action save, Action<double> stamp)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Button(label, save));
        if (player is not null)
            buttons.Children.Add(Button(stampLabel, () =>
            {
                stamp(player.PlaybackSession.Position.TotalSeconds);
                save();
            }));
        return buttons;
    }

    private Line? SelectedLine => (uint)linePicker.SelectedIndex < lines.Count ? lines[linePicker.SelectedIndex] : null;

    private void LoadText(string text)
    {
        lines.Clear();
        metadata.Clear();
        foreach (var tag in Regex.Matches(text, @"(?im)^\[(?!offset:)[a-z]+:[^\r\n\]]*\]").Cast<Match>())
            metadata.Add(tag.Value);
        foreach (var entry in LyricTimeline.Parse(text))
        {
            var line = new Line { Start = entry.Start };
            foreach (var word in entry.Words)
            {
                if (word.Start.HasValue) line.Words.Add(word);
                else
                    foreach (Match token in Regex.Matches(word.Text, @"\s*\S+\s*|\s+"))
                        line.Words.Add(new LyricWord(token.Value, null, null));
            }
            if (line.Words.Count > 0) lines.Add(line);
        }
        linePicker.ItemsSource = lines.Select(LineLabel).ToArray();
        linePicker.SelectedIndex = lines.Count > 0 ? 0 : -1;
        ShowLine();
        status.Text = lines.Count == 0 ? "Gib zuerst Lyrics ein." : "";
    }

    private async void EditText(XamlRoot root)
    {
        var input = new TextBox
        {
            Text = string.Join(Environment.NewLine, lines.Select(line => line.Text)),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 240,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Auto);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Lyrics als Text ersetzen",
            Content = input, PrimaryButtonText = "Text übernehmen", CloseButtonText = "Abbrechen",
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            LoadText(input.Text);
    }

    private void ShowLine()
    {
        var line = SelectedLine;
        lineStart.Value = line?.Start ?? double.NaN;
        wordPicker.ItemsSource = line?.Words.Select(WordLabel).ToArray();
        wordPicker.SelectedIndex = line?.Words.Count > 0 ? 0 : -1;
        ShowWord();
    }

    private void ShowWord()
    {
        var line = SelectedLine;
        var word = line is not null && (uint)wordPicker.SelectedIndex < line.Words.Count
            ? line.Words[wordPicker.SelectedIndex] : null;
        wordStart.Value = word?.Start ?? double.NaN;
        wordEnd.Value = word?.End ?? double.NaN;
    }

    private static string LineLabel(Line line) => $"{(line.Start is double start ? Stamp(start) : "—")}  {line.Text}";
    private static string WordLabel(LyricWord word) => $"{(word.Start is double start ? Stamp(start) : "—")}  {word.Text.Trim()}";

    private void SaveLine()
    {
        if (SelectedLine is not { } line) return;
        if (!ValidTime(lineStart.Value)) { status.Text = "Gib einen gültigen Zeilenstart ab 0 Sekunden ein."; return; }
        line.Start = lineStart.Value;
        int index = linePicker.SelectedIndex;
        int word = wordPicker.SelectedIndex;
        linePicker.ItemsSource = lines.Select(LineLabel).ToArray();
        linePicker.SelectedIndex = index;
        wordPicker.SelectedIndex = word;
        status.Text = "Zeilenstart übernommen.";
    }

    private void SaveWord()
    {
        if (SelectedLine is not { } line || (uint)wordPicker.SelectedIndex >= line.Words.Count) return;
        double start = wordStart.Value;
        double end = wordEnd.Value;
        if (!ValidTime(start) || (!double.IsNaN(end) && (!ValidTime(end) || end < start)))
        {
            status.Text = "Gib einen gültigen Wortstart und gegebenenfalls ein Ende ab Wortstart ein.";
            return;
        }
        int index = wordPicker.SelectedIndex;
        line.Words[index] = line.Words[index] with { Start = start, End = double.IsNaN(end) ? null : end };
        wordPicker.ItemsSource = line.Words.Select(WordLabel).ToArray();
        wordPicker.SelectedIndex = index;
        status.Text = "Wortzeit übernommen.";
    }

    private static bool ValidTime(double value) => double.IsFinite(value) && value >= 0 && value <= uint.MaxValue / 1000.0;

    private static string Stamp(double seconds)
    {
        var ms = (long)Math.Round(Math.Abs(seconds) * 1000);
        return (seconds < 0 ? "−" : "") +
            FormattableString.Invariant($"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
    }

    private bool TrySerialize(out string text)
    {
        text = "";
        var builder = new StringBuilder();
        foreach (var tag in metadata) builder.AppendLine(tag);
        if (lines.Count == 0) return Invalid("Es gibt keine Lyrics zum Exportieren.");
        double priorLine = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Start is not double start || !ValidTime(start) || start < priorLine)
                return Invalid($"Zeile {i + 1} braucht einen gültigen, chronologischen Start.");
            priorLine = start;
            builder.Append('[').Append(Stamp(start)).Append(']');
            bool timed = line.Words.Any(word => word.Start.HasValue);
            double previous = start;
            for (int j = 0; j < line.Words.Count; j++)
            {
                var word = line.Words[j];
                if (timed)
                {
                    if (word.Start is not double wordTime || !ValidTime(wordTime) || wordTime < previous ||
                        (word.End is double end && (!ValidTime(end) || end < wordTime)))
                        return Invalid($"Prüfe die Wortzeiten von Zeile {i + 1}, Wort {j + 1}.");
                    if (i + 1 < lines.Count && lines[i + 1].Start is double next && (word.End ?? wordTime) > next)
                        return Invalid($"Ein Wort aus Zeile {i + 1} reicht über den Start der nächsten Zeile hinaus.");
                    builder.Append('<').Append(Stamp(wordTime)).Append('>');
                    previous = word.End ?? wordTime;
                }
                builder.Append(word.Text);
                if (timed && word.End is double explicitEnd &&
                    (j + 1 == line.Words.Count || line.Words[j + 1].Start != explicitEnd))
                    builder.Append('<').Append(Stamp(explicitEnd)).Append('>');
            }
            builder.AppendLine();
        }
        text = builder.ToString();
#if DEBUG
        var roundTrip = LyricTimeline.Parse(text);
        System.Diagnostics.Debug.Assert(roundTrip.Count == lines.Count &&
            roundTrip.Zip(lines).All(pair => Math.Abs(pair.First.Start!.Value - pair.Second.Start!.Value) <= 0.00051 &&
                string.Concat(pair.First.Words.Select(word => word.Text)).TrimEnd() == pair.Second.Text.TrimEnd()),
            "ELRC export must preserve line times and text.");
#endif
        status.Text = "Zeitmarken geprüft.";
        return true;
    }

    private bool Invalid(string message) { status.Text = message; return false; }

    private void RefreshReview()
    {
        review.Text = TrySerialize(out var text) ? text : "";
    }

    private async System.Threading.Tasks.Task ExportElrc()
    {
        if (exporting || !TrySerialize(out var text)) return;
        exporting = true;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = songPath is null ? "lyrics" : System.IO.Path.GetFileNameWithoutExtension(songPath),
            };
            picker.FileTypeChoices.Add("Enhanced LRC", [".elrc"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file is null || closed) return;
            var staging = Path.Combine(Path.GetDirectoryName(file.Path)!, $".lilt-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(staging, text, Encoding.UTF8);
                File.Move(staging, file.Path, overwrite: true);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
            if (closed) return;
            LyricsApplied?.Invoke(text);
            status.Text = $"Gespeichert als {file.Name}.";
        }
        catch (Exception exception) { if (!closed) status.Text = $"Export fehlgeschlagen: {exception.Message}"; }
        finally { exporting = false; }
    }
}
