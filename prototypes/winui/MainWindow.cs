using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Lilt.MotionPrototype;

public sealed class MainWindow : Window
{
    private readonly MotionPreview preview = new() { Height = 300 };
    private readonly MediaPlayer player = new();
    private readonly Stopwatch clock = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock trackTitle = new() { Text = "Kein Song geladen", FontSize = 32 };
    private readonly TextBlock trackArtist = new() { FontSize = 16, Opacity = 0.72 };
    private readonly TextBlock elapsed = new();
    private readonly Image cover = new() { Stretch = Stretch.UniformToFill };
    private readonly SymbolIcon playIcon = new(Symbol.Play);
    private readonly Button play = new() { Width = 56, Height = 48, CornerRadius = new CornerRadius(24) };
    private readonly Slider timeline = new() { Maximum = 4, StepFrequency = 0.01 };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private string? audioFile;
    private double position;
    private bool updating;
    private bool playing;
    private bool closed;

    public MainWindow()
    {
        Title = "LILT Studio · Animationsprototyp";
        preview.SetWords(["Eins", "Zwei", "Drei"]);
        var root = new StackPanel
        {
            Padding = new Thickness(28), Spacing = 14, MaxWidth = 740,
            RequestedTheme = ElementTheme.Light,
        };
        Content = new ScrollViewer
        {
            Content = root,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)),
        };
        var track = new Grid { ColumnSpacing = 20 };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        track.ColumnDefinitions.Add(new ColumnDefinition());
        var artwork = new Grid { Width = 128, Height = 128, CornerRadius = new CornerRadius(8) };
        artwork.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 232, 232, 232));
        artwork.Children.Add(new SymbolIcon(Symbol.MusicInfo));
        artwork.Children.Add(cover);
        track.Children.Add(artwork);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 5 };
        Grid.SetColumn(details, 1);
        track.Children.Add(details);
        details.Children.Add(trackTitle);
        details.Children.Add(trackArtist);
        var load = new Button { Content = "Gang laden" };
        details.Children.Add(load);
        root.Children.Add(track);
        load.Click += async (_, _) =>
        {
            load.IsEnabled = false;
            try { await LoadGang(); }
            catch (Exception error) { if (!closed) status.Text = error.Message; }
            finally { if (!closed) load.IsEnabled = true; }
        };
        var timelinePanel = new Grid();
        timelinePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timelinePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AutomationProperties.SetName(timeline, "Wiedergabeposition im Ausschnitt");
        timelinePanel.Children.Add(timeline);
        Grid.SetRow(elapsed, 1);
        timelinePanel.Children.Add(elapsed);
        var duration = new TextBlock { Text = "0:04", HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRow(duration, 1);
        timelinePanel.Children.Add(duration);
        root.Children.Add(timelinePanel);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var reset = new Button { Content = new SymbolIcon(Symbol.Previous) };
        AutomationProperties.SetName(reset, "Zum Anfang");
        ToolTipService.SetToolTip(reset, "Zum Anfang");
        reset.Click += (_, _) => Seek(0);
        actions.Children.Add(reset);
        play.Content = playIcon;
        UpdatePlayButton();
        play.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 24, 24, 24));
        play.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
        play.Click += (_, _) => { if (playing) Pause(); else Play(); };
        actions.Children.Add(play);
        var stop = new Button { Content = new SymbolIcon(Symbol.Stop) };
        AutomationProperties.SetName(stop, "Stopp");
        ToolTipService.SetToolTip(stop, "Stopp");
        stop.Click += (_, _) => { Pause(); Seek(0); };
        actions.Children.Add(stop);
        root.Children.Add(actions);
        root.Children.Add(new TextBlock { Text = "Lyrics-Vorschau", FontSize = 20 });
        preview.Height = 230;
        root.Children.Add(preview);

        var editor = new StackPanel { Spacing = 10 };
        root.Children.Add(new Expander
        {
            Header = "Animation bearbeiten", Content = editor,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });
        var strength = new Slider { Header = "Stärke", Maximum = 2, Value = 1, StepFrequency = 0.05 };
        strength.ValueChanged += (_, e) => { preview.Strength = e.NewValue; preview.Render(position); };
        editor.Children.Add(strength);
        var effects = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        editor.Children.Add(effects);
        for (int i = 0; i < 3; i++)
        {
            int word = i;
            var effect = new ComboBox
            {
                Header = $"Wort {i + 1}",
                ItemsSource = new[] { "Seitlich einspringen", "Wackeln", "Aufpoppen" },
                SelectedIndex = i,
            };
            effect.SelectionChanged += (_, _) =>
            {
                if (effect.SelectedIndex < 0) return;
                preview.Effects[word] = (WordEffect)effect.SelectedIndex;
                preview.Render(position);
            };
            effects.Children.Add(effect);
        }
        root.Children.Add(status);
        status.Text = "Stumme Vorschau. „Gang laden“ öffnet den Ausschnitt aus deiner lokalen Musikbibliothek.";
        timer.Tick += (_, _) =>
        {
            if (!playing) return;
            position = audioFile is null ? position + clock.Elapsed.TotalSeconds
                : player.PlaybackSession.Position.TotalSeconds;
            clock.Restart();
            if (position >= 4) { Pause(); Seek(4); }
            else Draw();
        };
        timeline.ValueChanged += (_, e) => { if (!updating) Seek(e.NewValue); };
        Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
            player.Dispose();
            DeleteAudio(audioFile);
        };
        Draw();
    }

    private void Play()
    {
        if (position >= 4) Seek(0);
        if (audioFile is not null) player.Play();
        playing = true;
        UpdatePlayButton();
        clock.Restart();
        timer.Start();
    }

    private void Pause()
    {
        player.Pause();
        timer.Stop();
        playing = false;
        UpdatePlayButton();
    }

    private void Seek(double seconds)
    {
        position = Math.Clamp(seconds, 0, 4);
        if (audioFile is not null)
            player.PlaybackSession.Position = TimeSpan.FromSeconds(position);
        clock.Restart();
        Draw();
    }

    private void Draw()
    {
        preview.Render(position);
        updating = true;
        timeline.Value = position;
        elapsed.Text = TimeSpan.FromSeconds(position).ToString(@"m\:ss");
        updating = false;
    }

    private void UpdatePlayButton()
    {
        playIcon.Symbol = playing ? Symbol.Pause : Symbol.Play;
        AutomationProperties.SetName(play, playing ? "Pause" : "Abspielen");
    }

    private async Task LoadGang()
    {
        Pause();
        string song = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "Zwei Welten", "99 - Gang.m4a");
        if (!File.Exists(song)) throw new FileNotFoundException("Gang wurde im Musikordner nicht gefunden.");
        status.Text = "Lade den Ausschnitt …";
        using var metadata = JsonDocument.Parse(await RunTool("ffprobe",
            "-v", "error", "-show_entries", "format_tags=lyrics,title,artist", "-of", "json", song));
        if (!metadata.RootElement.GetProperty("format").TryGetProperty("tags", out var tags) ||
            !tags.TryGetProperty("lyrics", out var lyrics))
            throw new InvalidDataException("Gang enthält keine lesbaren Lyrics.");
        var words = new List<string>();
        var times = new List<double>();
        foreach (Match match in Regex.Matches(lyrics.GetString() ?? "",
            @"<(\d+):(\d+(?:\.\d+)?)>([^<\[\r\n]+)"))
        {
            var word = match.Groups[3].Value.Trim();
            if (word.Length == 0) continue;
            words.Add(word);
            times.Add(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 60 +
                double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
            if (words.Count == 3) break;
        }
        if (words.Count < 3) throw new InvalidDataException("Es wurden weniger als drei Wortzeiten gefunden.");
        var start = Math.Max(0, times[0] - 0.35);
        string temporary = Path.Combine(AppContext.BaseDirectory, $"lilt-motion-{Guid.NewGuid():N}.wav");
        try
        {
            await RunTool("ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file", "-ss",
                start.ToString(CultureInfo.InvariantCulture), "-i", song, "-t", "4.1",
                "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", temporary);
            if (closed) return;
            player.Source = MediaSource.CreateFromUri(new Uri(temporary));
            DeleteAudio(audioFile);
            audioFile = temporary;
            temporary = "";
            trackTitle.Text = tags.TryGetProperty("title", out var title) ? title.GetString() ?? "Gang" : "Gang";
            trackArtist.Text = tags.TryGetProperty("artist", out var artist) ? artist.GetString() ?? "" : "";
            preview.SetWords(words.ToArray());
            for (int i = 0; i < times.Count; i++) preview.StartTimes[i] = times[i] - start;
            Seek(0);
            status.Text = "Gang · Drei Wörter aus den eingebetteten Wortzeiten";
            await LoadCover(song);
        }
        finally { DeleteAudio(temporary); }
    }

    private async Task LoadCover(string song)
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"lilt-cover-{Guid.NewGuid():N}.jpg");
        try
        {
            await RunTool("ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                "-i", song, "-map", "0:v:0", "-frames:v", "1", "-vf", "scale=256:-1", path);
            if (closed) return;
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            await image.SetSourceAsync(stream.AsRandomAccessStream());
            if (!closed) cover.Source = image;
        }
        catch (InvalidOperationException)
        {
            if (!closed) cover.Source = null;
        }
        finally { DeleteAudio(path); }
    }

    private static void DeleteAudio(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task<string> RunTool(string executable, params string[] arguments)
    {
        ProcessStartInfo info = new(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{executable} konnte nicht starten.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"{executable}: {await errors}");
        return await output;
    }
}
