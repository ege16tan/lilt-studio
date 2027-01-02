using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace Lilt.MotionPrototype;

public sealed class PlayerWindow : Window
{
    private sealed record RecentSong(string Path, string Title, string Artist);

    private readonly MediaPlayer player = new();
    private readonly Grid root = new()
    {
        Background = StudioTheme.Paper,
    };
    private readonly Grid homePanel = new();
    private readonly HomeVinyl vinyl = new();
    private bool windowActive;
    private readonly Grid playerPanel = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel recentList = new() { Spacing = 8 };
    private readonly List<RecentSong> recent = [];
    private readonly Button select = new();
    private readonly Button welcomeEditor = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button play = new() { Width = 64, Height = 64, CornerRadius = new CornerRadius(32) };
    private readonly SymbolIcon icon = new(Symbol.Play);
    private readonly TextBlock title = new() { FontSize = 30, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock artist = new() { FontSize = 17, Opacity = 0.72, TextAlignment = TextAlignment.Center };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7 };
    private readonly TextBlock elapsedText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock totalText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 };
    private readonly WaveformSeek waveform = new();
    private readonly Image cover = new() { Stretch = Stretch.UniformToFill };
    private readonly RecordArtwork record = new();
    private readonly Border art = new() { Width = 300, Height = 300, CornerRadius = new CornerRadius(24), Background = StudioTheme.Selected };
    private readonly StackPanel lyrics = new() { Spacing = 8 };
    private readonly ScrollViewer lyricScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Border lyricEdges = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock lyricFile = new()
    {
        Text = "Lyrics", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = StudioTheme.Ink, TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly TextBlock lyricFormat = new()
    {
        Text = "lrc / sync lrc / elrc / lilt", FontSize = 12, Foreground = StudioTheme.Muted,
    };
    private List<LyricLine> lyricLines = [];
    private bool HasCues => lyricLines.Count > 0 && lyricLines[^1].Start.HasValue;
    private readonly List<LyricRow> lyricRows = [];
    private FontFamily lyricFont = new("Segoe UI Variable");
    private readonly Grid host = new();
    private readonly Button studioButton = new() { Content = "Studio" };
    private readonly Button animateButton = new() { Content = "Animation" };
    private readonly Button changeSongButton = new() { Content = "Song wechseln …" };
    private TimingStudioView? timingView;
    private bool resumeAfterTiming;
    private bool mediaCommandsEnabled;
    private int activeLine = -1;
    private bool rendering;
    private double lastPosition = double.NaN;
    private bool wasPlaying;
    private readonly TextBlock lyricsStatus = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12 };
    private readonly Grid lyricsPane = new() { RowSpacing = 10 };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private MediaSource? source;
    private string? songPath;
    private string lyricText = "";
    private AnimationStudioWindow? animationStudio;
    private string? decoded;
    private bool closed;

    private static string RecentFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LILT", "recent.json");

    public PlayerWindow()
    {
        Title = "LILT Studio";
        StudioTheme.Apply(host);
        host.Background = StudioTheme.Paper;
        host.Children.Add(root);
        Content = host;
        try { AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820)); }
        catch (Exception) { }
        LoadRecent();
        BuildHome();
        BuildPlayer();
        root.Children.Add(homePanel);
        root.Children.Add(playerPanel);
        Activated += (_, e) =>
        {
            windowActive = e.WindowActivationState != WindowActivationState.Deactivated;
            UpdateVinyl();
        };
        ApplyStage();

        select.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, _) =>
        {
            studioButton.IsEnabled = welcomeEditor.IsEnabled = changeSongButton.IsEnabled = animateButton.IsEnabled =
                select.IsEnabled || animationStudio is not null;
        });
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed) status.Text = "Die Audiodatei konnte nicht abgespielt werden.";
        });
        timer.Tick += (_, _) => RefreshControls();
        Closed += (_, _) =>
        {
            closed = true;
            UpdateVinyl();
            SetRendering(false);
            animationStudio?.Close();
            DiscardTimingEditor();
            timer.Stop();
            player.Dispose();
            source?.Dispose();
            DeleteTemporary(decoded);
        };
        RefreshRecent();
    }

    private static void StyleHomeAction(Button button, string heading, string glyph, bool primary)
    {
        var symbol = new FontIcon { Glyph = glyph, FontSize = 21, CenterPoint = new(11, 11, 0) };
        var content = new Grid { ColumnSpacing = 16 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.Children.Add(symbol);
        var text = new TextBlock
        {
            Text = heading, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        button.Content = content;
        AutomationProperties.SetName(button, heading);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = 62;
        button.Padding = new Thickness(22, 12, 22, 12);
        if (primary)
        {
            StudioTheme.Primary(button);
            ToolTipService.SetToolTip(button, "Eine Audiodatei von deinem Gerät öffnen");
        }
        else
        {
            button.Background = StudioTheme.Paper;
            button.BorderBrush = StudioTheme.LineBrush;
            button.Foreground = StudioTheme.Ink;
            button.Resources["ButtonBackgroundPointerOver"] = StudioTheme.Surface;
            button.Resources["ButtonBackgroundPressed"] = StudioTheme.Selected;
            button.Resources["ButtonBorderBrushPointerOver"] = StudioTheme.Muted;
            ToolTipService.SetToolTip(button, "Zeilen und Timing im Studio bearbeiten");
        }
        button.CornerRadius = new CornerRadius(14);
        button.PointerEntered += (_, _) =>
        {
            if (!PlayerMotion.Enabled) return;
            symbol.RotationTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(165) };
            symbol.Rotation = primary ? -12 : 12;
        };
        button.PointerExited += (_, _) => symbol.Rotation = 0;
    }

    private void BuildHome()
    {
        var page = new Grid();
        page.ColumnDefinitions.Add(new ColumnDefinition());
        var historyColumn = new ColumnDefinition();
        page.ColumnDefinitions.Add(historyColumn);
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        homePanel.Children.Add(new ScrollViewer
        {
            Content = page, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        var main = new Grid();
        var artColumn = new ColumnDefinition();
        main.ColumnDefinitions.Add(artColumn);
        main.ColumnDefinitions.Add(new ColumnDefinition());
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition());
        var artwork = new Canvas { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        artwork.Children.Add(vinyl);
        main.Children.Add(artwork);
        page.Children.Add(main);

        var actions = new StackPanel
        {
            MaxWidth = 328, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var name = new TextBlock
        {
            Text = "LILT", FontFamily = new FontFamily("Segoe UI Variable Display"),
            FontSize = 180, FontWeight = Microsoft.UI.Text.FontWeights.Black, CharacterSpacing = -36,
            LineHeight = 192, Foreground = StudioTheme.Ink,
        };
        var logo = new Viewbox
        {
            Child = name, MaxHeight = 154, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        actions.Children.Add(logo);
        var studioName = new TextBlock
        {
            Text = "STUDIO", FontSize = 15, CharacterSpacing = 540, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = StudioTheme.Muted, HorizontalAlignment = HorizontalAlignment.Center,
        };
        actions.Children.Add(studioName);
        StyleHomeAction(select, "Song auswählen", "\uE8D6", true);
        select.Click += async (_, _) => await PickSong();
        actions.Children.Add(select);
        StyleHomeAction(welcomeEditor, "Lyrics bearbeiten", "\uE70F", false);
        welcomeEditor.Margin = new Thickness(0, 12, 0, 0);
        welcomeEditor.Click += (_, _) => ShowTimingEditor();
        actions.Children.Add(welcomeEditor);
        status.Margin = new Thickness(0, 12, 0, 0);
        status.MinHeight = 24;
        status.Foreground = StudioTheme.Ink;
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        actions.Children.Add(status);
        var controls = new Border { Child = actions };
        Grid.SetColumn(controls, 1);
        Grid.SetRow(controls, 1);
        main.Children.Add(controls);

        var history = new Grid { Background = StudioTheme.Surface, RowSpacing = 18 };
        history.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        history.RowDefinitions.Add(new RowDefinition());
        history.Children.Add(new TextBlock
        {
            Text = "Zuletzt geöffnet", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = StudioTheme.Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0),
        });
        var list = new ScrollViewer
        {
            Content = recentList, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Grid.SetRow(list, 1);
        history.Children.Add(list);
        page.Children.Add(history);

        homePanel.SizeChanged += (_, e) =>
        {
            var (sidebar, stacked, artWidth, diameter, left) = HomeLayout.For(e.NewSize.Width, e.NewSize.Height);
            bool wide = sidebar > 0;
            historyColumn.Width = new GridLength(sidebar);
            Grid.SetColumn(history, wide ? 1 : 0);
            Grid.SetRow(history, wide ? 0 : 1);
            history.Height = HomeLayout.HistoryHeight(sidebar, e.NewSize.Height);
            history.VerticalAlignment = VerticalAlignment.Top;
            history.Padding = wide ? new Thickness(18, 44, 18, 24) : new Thickness(20, 24, 20, 16);
            list.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            main.MinHeight = wide ? e.NewSize.Height : 0;
            artColumn.Width = new GridLength(stacked ? 0 : artWidth);
            Grid.SetColumn(artwork, stacked ? 1 : 0);
            Grid.SetRow(artwork, stacked ? 0 : 1);
            artwork.Height = diameter;
            artwork.Margin = stacked ? new Thickness(0, 28, 0, 0) : new Thickness(0, 24, 0, 24);
            vinyl.Width = vinyl.Height = diameter;
            Canvas.SetLeft(vinyl, left);
            controls.Padding = stacked ? new Thickness(24, 8, 24, 0) : new Thickness(28, 36, 28, 36);
            double scale = Math.Clamp((e.NewSize.Width - sidebar) / 1080, 1, 1.24);
            actions.MaxWidth = 328 * scale;
            logo.MaxHeight = stacked ? 96 : 154 * scale;
            studioName.Margin = new Thickness(8, stacked ? -16 : -26 * scale, 0, stacked ? 28 : 50);
        };
    }

    private void BuildPlayer()
    {
        playerPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        playerPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.08, GridUnitType.Star) });
        playerPanel.ColumnSpacing = 28;

        var left = new Grid { Padding = new Thickness(40, 32, 8, 28), RowSpacing = 12 };
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var stage = new StackPanel
        {
            MaxWidth = 440, Spacing = 12, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        art.HorizontalAlignment = HorizontalAlignment.Center;
        art.CenterPoint = new(150, 150, 0);
        var artLayer = new Grid();
        artLayer.Children.Add(record);
        artLayer.Children.Add(cover);
        art.Child = artLayer;
        stage.Children.Add(art);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        title.Foreground = StudioTheme.Ink;
        artist.Foreground = StudioTheme.Ink;
        title.Margin = new Thickness(0, 6, 0, 0);
        stage.Children.Add(title);
        stage.Children.Add(artist);

        var seekRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 0) };
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        seekRow.ColumnDefinitions.Add(new ColumnDefinition());
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        seekRow.Children.Add(elapsedText);
        Grid.SetColumn(waveform, 1);
        seekRow.Children.Add(waveform);
        Grid.SetColumn(totalText, 2);
        seekRow.Children.Add(totalText);
        stage.Children.Add(seekRow);
        waveform.SeekRequested += fraction =>
        {
            if (source is null || !player.PlaybackSession.CanSeek) return;
            SeekTo(fraction * player.PlaybackSession.NaturalDuration.TotalSeconds);
        };

        var controls = new StackPanel
        {
            Spacing = 28, Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0),
        };
        var back = new Button
        {
            Content = new SymbolIcon(Symbol.Previous), Width = 48, Height = 48, CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(back, "Zum Anfang");
        ToolTipService.SetToolTip(back, "Zum Anfang");
        back.Click += (_, _) =>
        {
            if (player.PlaybackSession.CanSeek) SeekTo(0);
        };
        controls.Children.Add(back);
        play.Content = icon;
        StudioTheme.Primary(play);
        play.CornerRadius = new CornerRadius(32);
        play.Click += (_, _) =>
        {
            PlayerMotion.Press(play);
            if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) player.Pause();
            else player.Play();
            RefreshControls();
        };
        controls.Children.Add(play);
        var next = new Button
        {
            Content = new SymbolIcon(Symbol.Next), Width = 48, Height = 48, CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(next, "Nächste Zeile");
        ToolTipService.SetToolTip(next, "Nächste Zeile");
        next.Click += (_, _) =>
        {
            if (lyricLines.Count == 0 || !player.PlaybackSession.CanSeek) return;
            double now = player.PlaybackSession.Position.TotalSeconds;
            var upcoming = lyricLines.FirstOrDefault(line => line.Start is double start && start > now + 0.05);
            if (upcoming?.Start is double target)
                SeekTo(target);
        };
        controls.Children.Add(next);
        stage.Children.Add(controls);
        Grid.SetRow(stage, 0);
        left.Children.Add(stage);

        var bottom = new Grid { ColumnSpacing = 10 };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        studioButton.CornerRadius = new CornerRadius(12);
        studioButton.MinHeight = 46;
        studioButton.Padding = new Thickness(26, 8, 26, 8);
        studioButton.FontSize = 16;
        studioButton.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        studioButton.Background = StudioTheme.Paper;
        studioButton.Foreground = StudioTheme.Ink;
        studioButton.BorderBrush = StudioTheme.Ink;
        studioButton.BorderThickness = new Thickness(2);
        studioButton.Resources["ButtonBackgroundPointerOver"] = StudioTheme.Selected;
        studioButton.Resources["ButtonBackgroundPressed"] = StudioTheme.Selected;
        studioButton.Resources["ButtonForegroundPointerOver"] = StudioTheme.Ink;
        studioButton.Resources["ButtonForegroundPressed"] = StudioTheme.Ink;
        studioButton.Click += (_, _) => ShowTimingEditor();
        bottom.Children.Add(studioButton);
        animateButton.CornerRadius = new CornerRadius(12);
        animateButton.MinHeight = 46;
        animateButton.Padding = new Thickness(20, 8, 20, 8);
        animateButton.Background = StudioTheme.Paper;
        animateButton.Foreground = StudioTheme.Ink;
        animateButton.BorderBrush = StudioTheme.LineBrush;
        animateButton.BorderThickness = new Thickness(1);
        animateButton.Click += (_, _) =>
        {
            if (animationStudio is not null) { animationStudio.Activate(); return; }
            if (!select.IsEnabled || songPath is null) return;
            if (!lyricLines.Exists(line => line.Start.HasValue))
            {
                lyricsStatus.Text = "Setze zuerst Zeilenzeiten im Studio.";
                return;
            }
            OpenAnimationStudio(new AnimationStudioWindow(lyricText, player));
        };
        Grid.SetColumn(animateButton, 1);
        bottom.Children.Add(animateButton);
        changeSongButton.CornerRadius = new CornerRadius(12);
        changeSongButton.MinHeight = 46;
        changeSongButton.Padding = new Thickness(14, 8, 14, 8);
        changeSongButton.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        changeSongButton.BorderThickness = new Thickness(0);
        changeSongButton.Foreground = StudioTheme.Muted;
        changeSongButton.Click += async (_, _) => await PickSong();
        Grid.SetColumn(changeSongButton, 3);
        bottom.Children.Add(changeSongButton);
        Grid.SetRow(bottom, 1);
        left.Children.Add(bottom);
        playerPanel.Children.Add(left);

        var lyricCard = new Border
        {
            Margin = new Thickness(0, 28, 36, 28), CornerRadius = new CornerRadius(20),
            Background = StudioTheme.Surface, BorderBrush = StudioTheme.LineBrush, BorderThickness = new Thickness(1),
            Padding = new Thickness(24, 22, 24, 20),
            Child = lyricsPane,
        };
        Grid.SetColumn(lyricCard, 1);
        playerPanel.Children.Add(lyricCard);
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var lyricHeader = new Grid { ColumnSpacing = 10 };
        lyricHeader.ColumnDefinitions.Add(new ColumnDefinition());
        lyricHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var headerText = new StackPanel { Spacing = 2 };
        headerText.Children.Add(lyricFile);
        headerText.Children.Add(lyricFormat);
        lyricHeader.Children.Add(headerText);
        var fontPicker = new ComboBox
        {
            ItemsSource = new[] { "Segoe UI Variable", "Bahnschrift", "Georgia", "Consolas", "Arial" },
            SelectedIndex = 0, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(fontPicker, "Schrift für Lyrics");
        ToolTipService.SetToolTip(fontPicker, "Schrift für Lyrics");
        fontPicker.SelectionChanged += (_, _) =>
        {
            if (fontPicker.SelectedItem is not string family) return;
            lyricFont = new FontFamily(family);
            foreach (var row in lyricRows) row.SetFont(lyricFont);
        };
        Grid.SetColumn(fontPicker, 1);
        lyricHeader.Children.Add(fontPicker);
        lyricsPane.Children.Add(lyricHeader);
        Grid.SetRow(lyricsStatus, 1);
        lyricsPane.Children.Add(lyricsStatus);
        Grid.SetRow(lyricScroll, 2);
        lyricScroll.Content = lyrics;
        lyricScroll.SizeChanged += (_, _) => PositionLyrics();
        lyrics.SizeChanged += (_, _) => ScrollToLine(activeLine, false);
        lyricScroll.Margin = new Thickness(0, 8, 0, 8);
        lyricsPane.Children.Add(lyricScroll);
        var surface = StudioTheme.Surface.Color;
        var transparent = Windows.UI.Color.FromArgb(0, surface.R, surface.G, surface.B);
        lyricEdges.Background = new LinearGradientBrush
        {
            StartPoint = new(0, 0), EndPoint = new(0, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = surface },
                new GradientStop { Offset = 0.085, Color = transparent },
                new GradientStop { Offset = 0.915, Color = transparent },
                new GradientStop { Offset = 1, Color = surface },
            },
        };
        lyricEdges.Margin = lyricScroll.Margin;
        Grid.SetRow(lyricEdges, 2);
        lyricsPane.Children.Add(lyricEdges);
        var lyricActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Grid.SetRow(lyricActions, 3);
        var openLyrics = new Button { Content = "Datei öffnen …", CornerRadius = new CornerRadius(14) };
        openLyrics.Click += async (_, _) => await AddLyrics(false);
        lyricActions.Children.Add(openLyrics);
        var pasteLyrics = new Button { Content = "Text einfügen", CornerRadius = new CornerRadius(14) };
        pasteLyrics.Click += async (_, _) => await AddLyrics(true);
        lyricActions.Children.Add(pasteLyrics);
        lyricsPane.Children.Add(lyricActions);
    }

    private void ApplyStage()
    {
        bool showPlayer = songPath is not null;
        homePanel.Visibility = showPlayer ? Visibility.Collapsed : Visibility.Visible;
        playerPanel.Visibility = showPlayer ? Visibility.Visible : Visibility.Collapsed;
        UpdateVinyl();
    }

    private void UpdateVinyl() => vinyl.SetPlayback(
        !closed && root.Visibility == Visibility.Visible && homePanel.Visibility == Visibility.Visible,
        windowActive);

    private void ShowTimingEditor()
    {
        if (closed || !select.IsEnabled || root.Visibility != Visibility.Visible) return;
        try
        {
            if (timingView is null)
            {
                timingView = new TimingStudioView(this);
                timingView.BackRequested += ShowPlayer;
                timingView.LyricsApplied += text => SetLyrics(text, "Aus dem Timing-Studio");
                host.Children.Add(timingView);
            }
            if (songPath is not null)
                timingView.AttachSong(songPath, decoded ?? songPath, title.Text, lyricText);
        }
        catch (Exception error)
        {
            (source is null ? status : lyricsStatus).Text = $"Editor konnte nicht geöffnet werden: {error.Message}";
            return;
        }
        resumeAfterTiming = player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
        if (source is not null)
        {
            mediaCommandsEnabled = player.CommandManager.IsEnabled;
            player.CommandManager.IsEnabled = false;
            player.Pause();
        }
        timer.Stop();
        SetRendering(false);
        root.Visibility = Visibility.Collapsed;
        UpdateVinyl();
        timingView.ShowEditor();
        PlayerMotion.Enter(timingView, 34);
    }

    private void ShowPlayer()
    {
        if (closed || timingView is null || root.Visibility == Visibility.Visible) return;
        timingView.HideEditor();
        root.Visibility = Visibility.Visible;
        UpdateVinyl();
        PlayerMotion.Enter(root, -28);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!closed && root.Visibility == Visibility.Visible)
                (source is null ? welcomeEditor : studioButton).Focus(FocusState.Programmatic);
        });
        if (source is null) return;
        player.CommandManager.IsEnabled = mediaCommandsEnabled;
        if (resumeAfterTiming) player.Play();
        RefreshControls();
        timer.Start();
        lyricScroll.UpdateLayout();
        ScrollToLine(activeLine, false);
    }

    private void DiscardTimingEditor()
    {
        if (timingView is null) return;
        timingView.Dispose();
        host.Children.Remove(timingView);
        timingView = null;
    }

    private void OpenAnimationStudio(AnimationStudioWindow window)
    {
        player.Pause();
        animationStudio = window;
        select.IsEnabled = false;
        window.Closed += (_, _) =>
        {
            animationStudio = null;
            if (!closed) select.IsEnabled = true;
        };
        window.Activate();
    }

    private async Task PickSong()
    {
        if (closed || !select.IsEnabled) return;
        select.IsEnabled = false;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            foreach (string extension in new[] { ".mp3", ".m4a", ".mp4", ".flac", ".wav", ".aac", ".ogg", ".opus", ".aiff", ".wma" })
                picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null || closed) return;
            await LoadSong(file.Path, file.Name);
        }
        catch (Exception error) { if (!closed) status.Text = error.Message; }
        finally
        {
            if (!closed)
            {
                select.IsEnabled = true;
                RefreshRecent();
            }
        }
    }

    private async Task LoadSong(string path, string name)
    {
        string? pending = null;
        try
        {
            status.Text = "Song wird geladen …";
            using var metadata = JsonDocument.Parse(await RunTool("ffprobe", "-v", "error", "-select_streams", "a:0",
                "-show_entries", "stream=codec_name,bits_per_raw_sample:format_tags", "-of", "json", "-i", path));
            var audio = metadata.RootElement.GetProperty("streams");
            if (audio.GetArrayLength() == 0) throw new InvalidDataException("Die Datei enthält keine Audiospur.");
            var codec = audio[0].GetProperty("codec_name").GetString();
            string mediaPath = path;
            // Seeking in native FLAC can move the Windows playback clock past
            // the end of the track. Use the same PCM clock in player and studio.
            if (codec is "opus" or "vorbis" or "flac")
            {
                string pcm = "pcm_s16le";
                if (codec == "flac" && audio[0].TryGetProperty("bits_per_raw_sample", out var depth)
                    && int.TryParse(depth.GetString(), out int bits))
                    pcm = bits > 24 ? "pcm_s32le" : bits > 16 ? "pcm_s24le" : pcm;
                pending = Temporary(".wav");
                await RunTool("ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                    "-i", path, "-map", "0:a:0", "-vn", "-c:a", pcm, pending);
                mediaPath = pending;
            }
            if (closed) return;
            var next = MediaSource.CreateFromUri(new Uri(mediaPath));
            // A draft started without audio belongs to the first song selected.
            if (source is not null) DiscardTimingEditor();
            player.Pause();
            player.Source = next;
            source?.Dispose();
            source = next;
            songPath = path;
            DeleteTemporary(decoded);
            decoded = pending;
            pending = null;
            title.Text = Path.GetFileNameWithoutExtension(name);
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
            record.Visibility = Visibility.Visible;
            record.Render(0);
            lyricFile.Text = "Lyrics";
            lyricsStatus.Text = "";
            ApplyStage();
            PlayerMotion.Enter(playerPanel, 28, 0, 380);
            lastPosition = double.NaN;
            RefreshControls();
            timer.Start();
            await Task.WhenAll(ReadCover(path), FindLyrics(path, embeddedLyrics));
            SaveRecent(new RecentSong(path, title.Text, artist.Text));
            RefreshRecent();
        }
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
            if (closed) return;
            if (!string.IsNullOrWhiteSpace(text) && SetLyrics(text, label)) DiscardTimingEditor();
            else lyricsStatus.Text = "Kein lesbarer Liedtext vorhanden.";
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
        lyricEdges.Visibility = HasCues ? Visibility.Visible : Visibility.Collapsed;
        lyricText = text;
        lyricFile.Text = label;
        lyrics.Children.Clear();
        lyricRows.Clear();
        activeLine = -1;
        for (int i = 0; i < parsed.Count; i++)
        {
            double? next = i + 1 < parsed.Count ? parsed[i + 1].Start : null;
            var row = new LyricRow(parsed[i], next, lyricFont);
            lyricRows.Add(row);
            lyrics.Children.Add(row.Element);
        }
        lyricScroll.ChangeView(null, 0, null, true);
        lyricsStatus.Text = parsed.Count > 0 && !parsed.Exists(line => line.Start.HasValue)
            ? "Ohne Zeitmarken" : "";
        PositionLyrics();
        lastPosition = double.NaN;
        UpdateLyrics(player.PlaybackSession.Position.TotalSeconds);
        return parsed.Count > 0;
    }

    private void SeekTo(double position)
    {
        lastPosition = double.NaN;
        player.PlaybackSession.Position = TimeSpan.FromSeconds(position);
        UpdateLyrics(position);
    }

    private void UpdateLyrics(double position)
    {
        if (!HasCues) return;
        int line = LyricMotion.FindLine(lyricLines, position);
        bool animate = PlayerMotion.Enabled;
        if (line != activeLine)
        {
            // Only follow adjacent cues smoothly. Seeking must go straight to the target.
            bool follow = animate && LyricMotion.ShouldFollow(activeLine, line, lastPosition, position, rendering);
            if (activeLine >= 0) lyricRows[activeLine].SetActive(false, follow);
            activeLine = line;
            if (line >= 0) lyricRows[line].SetActive(true, follow);
            if (line < 0) lyricScroll.ChangeView(null, 0, null, true);
            else ScrollToLine(line, follow);
        }
        if (line >= 0) lyricRows[line].Render(position, animate);
        lastPosition = position;
    }

    private void PositionLyrics()
    {
        double height = lyricScroll.ActualHeight;
        lyrics.Padding = HasCues ? new Thickness(0, height * 0.32, 0, height * 0.58) : new Thickness(0);
        ScrollToLine(activeLine, false);
    }

    private void ScrollToLine(int index, bool smooth)
    {
        if (index < 0 || root.Visibility != Visibility.Visible || lyricScroll.ViewportHeight <= 0) return;
        double top = lyricRows[index].Element.TransformToVisual(lyrics)
            .TransformPoint(new Windows.Foundation.Point()).Y;
        double target = Math.Clamp(top - lyricScroll.ViewportHeight * 0.32, 0, lyricScroll.ScrollableHeight);
        lyricScroll.ChangeView(null, target, null, !smooth);
    }

    private void SetRendering(bool enabled)
    {
        if (rendering == enabled) return;
        rendering = enabled;
        if (enabled) CompositionTarget.Rendering += RenderFrame;
        else CompositionTarget.Rendering -= RenderFrame;
    }

    private void RenderFrame(object? sender, object args)
    {
        if (!rendering || closed) return;
        double position = player.PlaybackSession.Position.TotalSeconds;
        if (record.Visibility == Visibility.Visible) record.Render(position);
        UpdateLyrics(position);
    }

    private void RefreshControls()
    {
        var session = player.PlaybackSession;
        bool playing = session.PlaybackState == MediaPlaybackState.Playing;
        if (playing != wasPlaying || elapsedText.Text.Length == 0)
        {
            art.ScaleTransition = PlayerMotion.Enabled
                ? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(340) } : null;
            art.Scale = playing && PlayerMotion.Enabled ? new(1.035f, 1.035f, 1) : System.Numerics.Vector3.One;
            icon.Symbol = playing ? Symbol.Pause : Symbol.Play;
            AutomationProperties.SetName(play, playing ? "Pause" : "Abspielen");
            wasPlaying = playing;
        }
        var position = session.Position;
        var duration = session.NaturalDuration;
        waveform.SetState(duration > TimeSpan.Zero ? position / duration : 0, session.CanSeek);
        elapsedText.Text = FormatTime(position);
        totalText.Text = FormatTime(duration);
        bool showRecord = record.Visibility == Visibility.Visible;
        bool animate = PlayerMotion.Enabled;
        SetRendering(playing && (HasCues || showRecord) && animate && root.Visibility == Visibility.Visible);
        if (!rendering)
        {
            if (showRecord) record.Render(animate ? position.TotalSeconds : 0);
            UpdateLyrics(position.TotalSeconds);
        }
    }

    private static string FormatTime(TimeSpan value) => $"{(int)value.TotalMinutes}:{value.Seconds:00}";
    private static string Temporary(string extension) => Path.Combine(Path.GetTempPath(), $"lilt-{Guid.NewGuid():N}{extension}");

    private async Task ReadCover(string song)
    {
        string path = Temporary(".jpg");
        try
        {
            await RunTool("ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                "-i", song, "-map", "0:v:0", "-frames:v", "1", "-vf", "scale=600:-1", path);
            if (closed) return;
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            if (!closed)
            {
                cover.Source = bitmap;
                record.Visibility = Visibility.Collapsed;
                PlayerMotion.Enter(cover, 0, 10, 360);
            }
        }
        catch (Exception) when (!closed) { cover.Source = null; }
        finally { DeleteTemporary(path); }
    }

    private void LoadRecent()
    {
        try
        {
            if (!File.Exists(RecentFile)) return;
            var items = JsonSerializer.Deserialize<List<RecentSong>>(File.ReadAllText(RecentFile));
            if (items is null) return;
            recent.Clear();
            recent.AddRange(items.Where(item => !string.IsNullOrWhiteSpace(item.Path)).Take(8));
        }
        catch (Exception) { recent.Clear(); }
    }

    private void SaveRecent(RecentSong song)
    {
        recent.RemoveAll(item => string.Equals(item.Path, song.Path, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, song);
        if (recent.Count > 8) recent.RemoveRange(8, recent.Count - 8);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFile)!);
            File.WriteAllText(RecentFile, JsonSerializer.Serialize(recent));
        }
        catch (Exception) { }
    }

    // Keep thumbnails in memory only. A missing or unreadable cover keeps the note icon.
    private static async Task ReadThumbnail(Border thumb, string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var image = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 112);
            if (image?.Type != ThumbnailType.Image) return;
            var bitmap = new BitmapImage { DecodePixelWidth = 112 };
            await bitmap.SetSourceAsync(image);
            thumb.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        }
        catch (Exception error) { Debug.WriteLine(error.Message); }
    }

    private void RefreshRecent()
    {
        if (homePanel.Visibility != Visibility.Visible) return;
        recentList.Children.Clear();
        var available = recent.Where(item => File.Exists(item.Path)).ToList();
        if (available.Count == 0)
        {
            recentList.Children.Add(new TextBlock
            {
                Text = "Hier findest du deine Songs, sobald du einen geöffnet hast.",
                Foreground = StudioTheme.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 0, 8, 0),
            });
            return;
        }
        foreach (var song in available)
        {
            var thumb = new Border
            {
                Width = 50, Height = 50, CornerRadius = new CornerRadius(8), Background = StudioTheme.Selected,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon { Glyph = "\uE8D6", FontSize = 18, Foreground = StudioTheme.Ink },
            };
            _ = ReadThumbnail(thumb, song.Path);
            var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = song.Title, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = StudioTheme.Ink, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            text.Children.Add(new TextBlock
            {
                Text = song.Artist, FontSize = 13, Foreground = StudioTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var layout = new Grid { ColumnSpacing = 12 };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.Children.Add(thumb);
            Grid.SetColumn(text, 1);
            layout.Children.Add(text);
            var item = new Button
            {
                Content = layout, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8),
                CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            item.Resources["ButtonBackgroundPointerOver"] = StudioTheme.Selected;
            item.Resources["ButtonBackgroundPressed"] = StudioTheme.Selected;
            string path = song.Path;
            AutomationProperties.SetName(item, $"{song.Title}, {song.Artist}");
            ToolTipService.SetToolTip(item, $"{song.Title}\n{song.Artist}".Trim());
            item.Click += async (_, _) =>
            {
                if (!select.IsEnabled) return;
                select.IsEnabled = false;
                try
                {
                    status.Text = "Song wird geladen …";
                    await LoadSong(path, Path.GetFileName(path));
                }
                catch (Exception error) { if (!closed) status.Text = error.Message; }
                finally
                {
                    if (!closed)
                    {
                        select.IsEnabled = true;
                        RefreshRecent();
                    }
                }
            };
            recentList.Children.Add(item);
        }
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
