using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace Lilt.MotionPrototype;

public sealed class PlayerWindow : Window
{
    private readonly MediaPlayer player = new();
    private readonly Grid root = new()
    {
        RequestedTheme = ElementTheme.Light,
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)),
    };
    private readonly Button select = new()
    {
        Content = "Song auswählen …", CornerRadius = new CornerRadius(20),
        Padding = new Thickness(18, 9, 18, 9),
    };
    private readonly Button play = new() { Width = 54, Height = 54, CornerRadius = new CornerRadius(27) };
    private readonly SymbolIcon icon = new(Symbol.Play);
    private readonly TextBlock title = new() { FontSize = 30, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock artist = new() { FontSize = 17, Opacity = 0.72, TextAlignment = TextAlignment.Center };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock time = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Image cover = new() { Stretch = Stretch.Uniform };
    private readonly Slider seek = new() { Minimum = 0, Maximum = 1, StepFrequency = 0.1, IsEnabled = false };
    private readonly StackPanel songView = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel lyrics = new() { Spacing = 8 };
    private readonly ScrollViewer lyricScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private List<LyricLine> lyricLines = [];
    private readonly List<TextBlock> lyricBlocks = [];
    private readonly List<Border> lyricRows = [];
    private FontFamily lyricFont = new("Segoe UI Variable");
    private readonly SolidColorBrush lyricHighlight = new(Windows.UI.Color.FromArgb(255, 28, 28, 28));
    private readonly SolidColorBrush lyricWhite = new(Windows.UI.Color.FromArgb(255, 255, 255, 255));
    private int activeLine = -1;
    private int activeWord = -1;
    private readonly TextBlock lyricsStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Grid lyricsPane = new() { Visibility = Visibility.Collapsed, RowSpacing = 12 };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private MediaSource? source;
    private string? songPath;
    private string lyricText = "";
    private Window? studio;
    private string? decoded;
    private bool updating;
    private bool closed;

    public PlayerWindow()
    {
        Title = "LILT Studio";
        Content = root;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var lyricsColumn = new ColumnDefinition { Width = new GridLength(0) };
        root.ColumnDefinitions.Add(lyricsColumn);
        var body = new StackPanel
        {
            MaxWidth = 400, Padding = new Thickness(28), Spacing = 16,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        root.Children.Add(new ScrollViewer
        {
            Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        });
        var welcome = new TextBlock
        {
            Text = "LILT Studio", FontSize = 42, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        body.Children.Add(welcome);
        select.HorizontalAlignment = HorizontalAlignment.Center;
        select.Click += async (_, _) => await PickSong();
        body.Children.Add(songView);
        body.Children.Add(select);
        body.Children.Add(status);

        var art = new Grid { Width = 216, Height = 216, CornerRadius = new CornerRadius(20), Margin = new Thickness(0, 0, 0, 8) };
        art.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 235, 235, 235));
        art.Children.Add(new SymbolIcon(Symbol.MusicInfo));
        art.Children.Add(cover);
        songView.Children.Add(art);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        title.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0));
        artist.Foreground = title.Foreground;
        songView.Children.Add(title);
        songView.Children.Add(artist);
        seek.Margin = new Thickness(0, 10, 0, 0);
        time.Opacity = 0.65;
        AutomationProperties.SetName(seek, "Wiedergabeposition");
        seek.ValueChanged += (_, e) =>
        {
            if (!updating && source is not null && player.PlaybackSession.CanSeek)
                player.PlaybackSession.Position = TimeSpan.FromSeconds(e.NewValue);
        };
        songView.Children.Add(seek);
        songView.Children.Add(time);
        var controls = new StackPanel
        {
            Spacing = 10, Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        songView.Children.Add(controls);
        var back = new Button { Content = new SymbolIcon(Symbol.Previous), CornerRadius = new CornerRadius(18) };
        AutomationProperties.SetName(back, "Zum Anfang");
        ToolTipService.SetToolTip(back, "Zum Anfang");
        back.Click += (_, _) =>
        {
            if (player.PlaybackSession.CanSeek) player.PlaybackSession.Position = TimeSpan.Zero;
        };
        controls.Children.Add(back);
        play.Content = icon;
        play.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 24, 24, 24));
        play.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
        play.Click += (_, _) =>
        {
            if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) player.Pause();
            else player.Play();
            RefreshControls();
        };
        controls.Children.Add(play);
        var stop = new Button { Content = new SymbolIcon(Symbol.Stop), CornerRadius = new CornerRadius(18) };
        AutomationProperties.SetName(stop, "Stopp");
        ToolTipService.SetToolTip(stop, "Stopp");
        stop.Click += (_, _) =>
        {
            player.Pause();
            if (player.PlaybackSession.CanSeek) player.PlaybackSession.Position = TimeSpan.Zero;
            RefreshControls();
        };
        controls.Children.Add(stop);
        var lyricCard = new Border
        {
            Margin = new Thickness(0, 20, 20, 20), CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 247, 247, 247)),
            Child = lyricsPane,
        };
        Grid.SetColumn(lyricCard, 1);
        root.Children.Add(lyricCard);
        lyricsPane.Padding = new Thickness(20, 24, 20, 24);
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var lyricHeader = new Grid { ColumnSpacing = 10 };
        lyricHeader.ColumnDefinitions.Add(new ColumnDefinition());
        lyricHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lyricHeader.Children.Add(new TextBlock
        {
            Text = "Lyrics", FontSize = 26, Foreground = title.Foreground,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var fontPicker = new ComboBox
        {
            ItemsSource = new[] { "Segoe UI Variable", "Bahnschrift", "Georgia", "Consolas", "Arial" },
            SelectedIndex = 0, CornerRadius = new CornerRadius(14),
        };
        AutomationProperties.SetName(fontPicker, "Schrift für Lyrics");
        ToolTipService.SetToolTip(fontPicker, "Schrift für Lyrics");
        fontPicker.SelectionChanged += (_, _) =>
        {
            if (fontPicker.SelectedItem is not string family) return;
            lyricFont = new FontFamily(family);
            foreach (var block in lyricBlocks) block.FontFamily = lyricFont;
        };
        Grid.SetColumn(fontPicker, 1);
        lyricHeader.Children.Add(fontPicker);
        lyricsPane.Children.Add(lyricHeader);
        Grid.SetRow(lyricsStatus, 2);
        lyricsStatus.Opacity = 0.65;
        Grid.SetRow(lyricScroll, 3);
        lyricScroll.Content = lyrics;
        var lyricActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Grid.SetRow(lyricActions, 4);
        var openLyrics = new Button { Content = "Datei öffnen …", CornerRadius = new CornerRadius(14) };
        openLyrics.Click += async (_, _) => await AddLyrics(false);
        lyricActions.Children.Add(openLyrics);
        var pasteLyrics = new Button { Content = "Text einfügen", CornerRadius = new CornerRadius(14) };
        pasteLyrics.Click += async (_, _) => await AddLyrics(true);
        lyricActions.Children.Add(pasteLyrics);
        var studioButton = new Button
        {
            Content = "Lyrics bearbeiten", CornerRadius = new CornerRadius(18),
            Background = lyricHighlight, Foreground = lyricWhite,
            Padding = new Thickness(14, 8, 14, 8),
        };
        studioButton.Click += (_, _) =>
        {
            if (studio is TimingStudioWindow timing) { timing.Activate(); return; }
            if (!select.IsEnabled || source is not { } currentSource || songPath is not { } currentSong) return;
            MediaSource? previewSource = null;
            MediaPlayer? preview = null;
            try
            {
                previewSource = MediaSource.CreateFromUri(new Uri(decoded ?? currentSong));
                preview = new MediaPlayer { Source = previewSource, CommandManager = { IsEnabled = false } };
                var window = new TimingStudioWindow(lyricText, currentSong, preview, title.Text);
                bool resume = player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
                window.LyricsApplied += text =>
                {
                    if (!closed && ReferenceEquals(source, currentSource)) SetLyrics(text, "Aus dem Timing-Studio");
                };
                window.Closed += (_, _) =>
                {
                    preview.Dispose();
                    previewSource.Dispose();
                    if (closed) return;
                    back.IsEnabled = play.IsEnabled = stop.IsEnabled = true;
                    if (resume && ReferenceEquals(source, currentSource)) player.Play();
                };
                OpenStudio(window);
                back.IsEnabled = play.IsEnabled = stop.IsEnabled = false;
                RefreshControls();
            }
            catch (Exception error)
            {
                preview?.Dispose();
                previewSource?.Dispose();
                lyricsStatus.Text = $"Das Timing-Studio konnte nicht geöffnet werden: {error.Message}";
            }
        };
        var animate = new Button { Content = "Animation", CornerRadius = new CornerRadius(14) };
        animate.Click += (_, _) =>
        {
            if (studio is AnimationStudioWindow animation) { animation.Activate(); return; }
            if (!select.IsEnabled || songPath is null) return;
            if (!lyricLines.Exists(line => line.Start.HasValue))
            {
                lyricsStatus.Text = "Setze zuerst Zeilenzeiten im Timing-Studio.";
                return;
            }
            OpenStudio(new AnimationStudioWindow(lyricText, player));
        };
        var studioActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        studioActions.Children.Add(studioButton);
        studioActions.Children.Add(animate);
        Grid.SetRow(studioActions, 1);
        lyricsPane.Children.Add(studioActions);
        lyricsPane.Children.Add(lyricsStatus);
        lyricsPane.Children.Add(lyricScroll);
        lyricsPane.Children.Add(lyricActions);
        select.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, _) =>
        {
            studioButton.IsEnabled = select.IsEnabled || studio is TimingStudioWindow;
            animate.IsEnabled = select.IsEnabled || studio is AnimationStudioWindow;
        });
        songView.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            bool visible = songView.Visibility == Visibility.Visible;
            lyricsPane.Visibility = songView.Visibility;
            welcome.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            lyricsColumn.Width = visible ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        });
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed) status.Text = "Die Audiodatei konnte nicht abgespielt werden.";
        });
        timer.Tick += (_, _) => RefreshControls();
        Closed += (_, _) =>
        {
            closed = true;
            studio?.Close();
            timer.Stop();
            player.Dispose();
            source?.Dispose();
            DeleteTemporary(decoded);
        };
    }

    private void OpenStudio(Window window)
    {
        player.Pause();
        studio = window;
        select.IsEnabled = false;
        window.Closed += (_, _) =>
        {
            studio = null;
            if (!closed) select.IsEnabled = true;
        };
        window.Activate();
    }

    private async Task PickSong()
    {
        select.IsEnabled = false;
        string? pending = null;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            foreach (string extension in new[] { ".mp3", ".m4a", ".mp4", ".flac", ".wav", ".aac", ".ogg", ".opus", ".aiff", ".wma" })
                picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null || closed) return;
            status.Text = "Song wird geladen …";
            using var metadata = JsonDocument.Parse(await RunTool("ffprobe", "-v", "error", "-select_streams", "a:0",
                "-show_entries", "stream=codec_name:format_tags", "-of", "json", "-i", file.Path));
            var audio = metadata.RootElement.GetProperty("streams");
            if (audio.GetArrayLength() == 0) throw new InvalidDataException("Die Datei enthält keine Audiospur.");
            var codec = audio[0].GetProperty("codec_name").GetString();
            string path = file.Path;
            if (codec is "opus" or "vorbis")
            {
                pending = Temporary(".wav");
                await RunTool("ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                    "-i", path, "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", pending);
                path = pending;
            }
            if (closed) return;
            var next = MediaSource.CreateFromUri(new Uri(path));
            player.Pause();
            player.Source = next;
            source?.Dispose();
            source = next;
            songPath = file.Path;
            DeleteTemporary(decoded);
            decoded = pending;
            pending = null;
            title.Text = Path.GetFileNameWithoutExtension(file.Name);
            artist.Text = "Unbekannter Künstler";
            string? embeddedLyrics = null;
            if (metadata.RootElement.GetProperty("format").TryGetProperty("tags", out var tags))
            {
                foreach (var tag in tags.EnumerateObject())
                {
                    if (tag.Name.Equals("title", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(tag.Value.GetString()))
                        title.Text = tag.Value.GetString()!;
                    if (tag.Name.Equals("artist", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(tag.Value.GetString()))
                        artist.Text = tag.Value.GetString()!;
                    var key = tag.Name.Replace(" ", "").Replace("_", "").ToLowerInvariant();
                    if ((key is "lyrics" or "unsyncedlyrics" or "syncedlyrics") &&
                        !string.IsNullOrWhiteSpace(tag.Value.GetString()) &&
                        (embeddedLyrics is null || key == "syncedlyrics"))
                        embeddedLyrics = tag.Value.GetString();
                }
            }
            cover.Source = null;
            songView.Visibility = Visibility.Visible;
            select.Content = "Song wechseln …";
            status.Text = "";
            RefreshControls();
            timer.Start();
            await Task.WhenAll(ReadCover(file.Path), FindLyrics(file.Path, embeddedLyrics));
        }
        catch (Exception error) { if (!closed) status.Text = error.Message; }
        finally
        {
            DeleteTemporary(pending);
            if (!closed) select.IsEnabled = true;
        }
    }

    private async Task FindLyrics(string song, string? embedded)
    {
        SetLyrics("", "Suche nach Lyrics …");
        if (!string.IsNullOrWhiteSpace(embedded) && SetLyrics(embedded, "Aus der Musikdatei"))
        {
            return;
        }
        try
        {
            foreach (var extension in new[] { ".elrc", ".lrc", ".txt" })
            {
                var path = Path.ChangeExtension(song, extension);
                if (!File.Exists(path)) continue;
                var text = await File.ReadAllTextAsync(path);
                if (closed) return;
                if (SetLyrics(text, Path.GetFileName(path))) return;
            }
            SetLyrics("", "Keine Lyrics gefunden. Öffne eine Datei oder füge Text ein.");
        }
        catch (Exception error) when (!closed)
        {
            SetLyrics("", $"Lyrics-Datei konnte nicht gelesen werden: {error.Message}");
        }
    }

    private async Task AddLyrics(bool paste)
    {
        if (!select.IsEnabled) return;
        select.IsEnabled = false;
        try
        {
            string text;
            string label;
            if (paste)
            {
                var clipboard = Clipboard.GetContent();
                text = clipboard.Contains(StandardDataFormats.Text) ? await clipboard.GetTextAsync() : "";
                label = "Aus der Zwischenablage";
            }
            else
            {
                var picker = new FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                foreach (var extension in new[] { ".elrc", ".lrc", ".txt" }) picker.FileTypeFilter.Add(extension);
                var file = await picker.PickSingleFileAsync();
                if (file is null || closed) return;
                text = await File.ReadAllTextAsync(file.Path);
                label = file.Name;
            }
            if (!closed && !SetLyrics(text, label)) lyricsStatus.Text = "Kein lesbarer Liedtext vorhanden.";
        }
        catch (Exception error) { if (!closed) lyricsStatus.Text = error.Message; }
        finally
        {
            if (!closed) select.IsEnabled = true;
        }
    }

    private bool SetLyrics(string text, string label)
    {
        var parsed = LyricTimeline.Parse(text);
        if (text.Length != 0 && !parsed.Exists(line => line.Words.Exists(word => !string.IsNullOrWhiteSpace(word.Text))))
            return false;
        lyricLines = parsed;
        lyricText = text;
        lyrics.Children.Clear();
        lyricBlocks.Clear();
        lyricRows.Clear();
        activeLine = activeWord = -1;
        foreach (var line in lyricLines)
        {
            var block = new TextBlock
            {
                FontFamily = lyricFont,
                FontSize = 23, TextWrapping = TextWrapping.Wrap, Foreground = title.Foreground,
            };
            foreach (var word in line.Words) block.Inlines.Add(new Run { Text = word.Text });
            lyricBlocks.Add(block);
            var row = new Border
            {
                Child = block, Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(14),
            };
            lyricRows.Add(row);
            lyrics.Children.Add(row);
        }
        lyricScroll.ChangeView(null, 0, null, true);
        lyricsStatus.Text = parsed.Exists(line => line.Start.HasValue)
            ? label
            : parsed.Count > 0 ? $"{label} · Ohne Zeitmarken" : label;
        UpdateLyrics(player.PlaybackSession.Position.TotalSeconds);
        return parsed.Count > 0;
    }

    private void UpdateLyrics(double position)
    {
        int line = -1;
        for (int i = 0; i < lyricLines.Count; i++)
        {
            if (lyricLines[i].Start is not double start) continue;
            if (start > position) break;
            line = i;
        }
        int word = -1;
        if (line >= 0)
        {
            var words = lyricLines[line].Words;
            for (int i = 0; i < words.Count; i++)
                if (words[i].Start is double start && start <= position &&
                    (words[i].End is null || position < words[i].End)) word = i;
        }
        if (line == activeLine && word == activeWord) return;
        if (activeLine >= 0 && activeWord >= 0)
            ((Run)lyricBlocks[activeLine].Inlines[activeWord]).TextDecorations = Windows.UI.Text.TextDecorations.None;
        if (line != activeLine)
        {
            if (activeLine >= 0)
            {
                lyricRows[activeLine].Background = null;
                lyricBlocks[activeLine].Foreground = title.Foreground;
                lyricBlocks[activeLine].FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            }
            if (line >= 0)
            {
                var block = lyricBlocks[line];
                var row = lyricRows[line];
                row.Background = lyricHighlight;
                block.Foreground = lyricWhite;
                block.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                double top = row.TransformToVisual(lyrics).TransformPoint(new Windows.Foundation.Point()).Y;
                lyricScroll.ChangeView(null, Math.Max(0, top - lyricScroll.ViewportHeight * 0.30), null, true);
            }
        }
        if (line >= 0 && word >= 0)
            ((Run)lyricBlocks[line].Inlines[word]).TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        activeLine = line;
        activeWord = word;
    }

    private void RefreshControls()
    {
        var session = player.PlaybackSession;
        bool playing = session.PlaybackState == MediaPlaybackState.Playing;
        icon.Symbol = playing ? Symbol.Pause : Symbol.Play;
        AutomationProperties.SetName(play, playing ? "Pause" : "Abspielen");
        updating = true;
        seek.Maximum = Math.Max(1, session.NaturalDuration.TotalSeconds);
        seek.IsEnabled = session.CanSeek && studio is not TimingStudioWindow;
        seek.Value = session.Position.TotalSeconds;
        updating = false;
        time.Text = $"{FormatTime(session.Position)} / {FormatTime(session.NaturalDuration)}";
        UpdateLyrics(session.Position.TotalSeconds);
    }

    private static string FormatTime(TimeSpan value) => $"{(int)value.TotalMinutes}:{value.Seconds:00}";
    private static string Temporary(string extension) => Path.Combine(AppContext.BaseDirectory, $"lilt-{Guid.NewGuid():N}{extension}");

    private async Task ReadCover(string song)
    {
        string path = Temporary(".jpg");
        try
        {
            await RunTool("ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                "-i", song, "-map", "0:v:0", "-frames:v", "1", "-vf", "scale=420:-1", path);
            if (closed) return;
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            if (!closed) cover.Source = bitmap;
        }
        catch (Exception) when (!closed) { cover.Source = null; }
        finally { DeleteTemporary(path); }
    }

    private static void DeleteTemporary(string? path)
    {
        if (path is null) return;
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
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{executable} konnte nicht starten.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException(await errors);
        return await output;
    }
}
