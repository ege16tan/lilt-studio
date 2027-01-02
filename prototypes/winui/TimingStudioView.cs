using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;
using Windows.System;
using static Lilt.MotionPrototype.StudioTheme;

namespace Lilt.MotionPrototype;

internal sealed class TimingStudioView : UserControl, IDisposable
{
    private enum Step { Lines, Check, Lyrics }

    private sealed record ChipView(Button Button, TextBlock Text, TextBlock Time, TextBlock Cue, int Index);
    private sealed record TableRowView(int LineIndex, int WordIndex, TextBox StartBox, TextBox EndBox, Border Badge, TextBlock BadgeText);

    private sealed class ChipPanel : Panel
    {
        private const double Gap = 8;

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var child in Children)
                child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            return Layout(availableSize.Width, arrange: false);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Layout(finalSize.Width, arrange: true);
            return finalSize;
        }

        private Size Layout(double width, bool arrange)
        {
            double x = 0, y = 0, rowHeight = 0, usedWidth = 0;
            foreach (var child in Children)
            {
                var size = child.DesiredSize;
                if (x > 0 && x + size.Width > width)
                {
                    x = 0;
                    y += rowHeight + Gap;
                    rowHeight = 0;
                }
                if (arrange) child.Arrange(new Rect(x, y, size.Width, size.Height));
                usedWidth = Math.Max(usedWidth, x + size.Width);
                x += size.Width + Gap;
                rowHeight = Math.Max(rowHeight, size.Height);
            }
            return new Size(usedWidth, y + rowHeight);
        }
    }

    private static readonly string[] RateLabels = ["1×", "0,75×", "0,5×", "0,25×"];
    private static readonly FontFamily Mono = new("Consolas");
    private readonly nint ownerHandle;
    private MediaSource? previewSource;
    private MediaPlayer? player;
    private string? songPath;
    private string currentLyrics = "";
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(20) };
    private readonly Grid root = new()
    {
        Padding = new Thickness(24, 16, 24, 8), RowSpacing = 16, Background = Paper,
    };
    private readonly Button backToPlayer = new() { CornerRadius = Radius };
    private readonly Button importFromPlayer = new()
    {
        Content = "Aus dem Player übernehmen", CornerRadius = Radius, Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock titleText = new()
    {
        FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold,
        Foreground = Ink, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Muted, MinHeight = 22 };
    private readonly ScrollViewer sourceScroll = new() { MaxWidth = 832 };
    private readonly StackPanel sourcePanel = new() { Spacing = 16, Margin = new Thickness(16, 16, 16, 24) };
    private readonly TextBox sourceText = new()
    {
        AcceptsReturn = true, Height = 340, FontSize = 19, FontFamily = Mono,
        Padding = new Thickness(20), Background = Paper, BorderBrush = Ink, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14), TextWrapping = TextWrapping.Wrap,
        PlaceholderText = "[00:01.00]Eins zwei drei vier\n[00:05.00]Der Zeiger wandert weiter",
    };
    private readonly ComboBox timingMode = new()
    {
        ItemsSource = new[] { "Wort-Timing", "Silben-Timing" },
        SelectedIndex = 0, MinWidth = 160, MinHeight = 40,
    };
    private readonly Button backToEditor = new()
    {
        Content = "Zurück zum Entwurf", Visibility = Visibility.Collapsed, CornerRadius = Radius, MinHeight = 40,
    };
    private readonly Grid editor = new() { Visibility = Visibility.Collapsed, RowSpacing = 12 };
    private readonly Grid stage = new();
    private readonly Dictionary<Step, Button> stepButtons = [];
    private readonly Grid linesPane = new() { Visibility = Visibility.Collapsed, ColumnSpacing = 16, RowSpacing = 12 };
    private readonly ScrollViewer editorScroll = new();
    private readonly List<Run> lyricRuns = [];
    private readonly ScrollViewer checkPane = new()
    {
        Visibility = Visibility.Collapsed, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly Grid lyricsPane = new() { Visibility = Visibility.Collapsed, RowSpacing = 12 };
    private readonly StackPanel lineList = new() { Spacing = 6 };
    private readonly TextBlock editorEmpty = new()
    {
        Text = "Wähle eine Songzeile, um den Ausschnitt zu hören und die Einsätze zu setzen.", Foreground = Muted, Margin = new Thickness(0, 8, 0, 0),
    };
    private readonly Border editorCard = new()
    {
        CornerRadius = Radius, Background = Surface,
        Padding = new Thickness(24), Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock editorStanza = new() { Foreground = Ink, FontSize = 18, FontWeight = FontWeights.Bold };
    private readonly TextBlock editorRange = new() { Foreground = Muted, FontSize = 14 };
    private readonly TextBlock editorText = new()
    {
        FontSize = 36, FontFamily = new FontFamily("Segoe UI Variable Display"), Foreground = Ink, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
    };
    private readonly Button editorPlay = new()
    {
        Content = "Ausschnitt abspielen", MinWidth = 178, Background = Paper, Foreground = Ink,
    };
    private readonly ToggleButton editorLoop = new() { Content = "Loop", IsChecked = false };
    private readonly ComboBox editorRate = new()
    {
        ItemsSource = RateLabels, SelectedIndex = 0, Width = 112, MinHeight = 44, CornerRadius = Radius,
        Background = Paper, BorderBrush = LineBrush, Foreground = Ink,
    };
    private readonly Slider spanSlider = new() { Minimum = 0, Maximum = 1000, StepFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock editorTime = new()
    {
        FontFamily = Mono, FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right, Text = "00:00.00",
    };
    private readonly ChipPanel wordChips = new() { Margin = new Thickness(0, 8, 0, 8) };
    private readonly Button tapButton = new()
    {
        Content = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
        MinHeight = 60,
        FontSize = 17, HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly Button resetLineButton = new() { Content = "Zeile zurücksetzen" };
    private readonly StackPanel nextActions = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly Button nextStanzaButton = new() { Content = "Nächste Strophe", CornerRadius = Radius };
    private readonly Button finishButton = new()
    {
        Content = "Übernehmen & exportieren",
    };
    private readonly TextBlock editorHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Muted, FontSize = 13 };
    private readonly Border warningsCard = new()
    {
        CornerRadius = Radius, Padding = new Thickness(16), Background = Surface,
        BorderBrush = LineBrush, BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed,
    };
    private readonly StackPanel warningItems = new() { Spacing = 4 };
    private readonly ComboBox checkLinePicker = new() { Header = "Zeile", MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button checkPlay = new()
    {
        Content = "Ausschnitt abspielen", CornerRadius = Radius,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4),
    };
    private readonly CheckBox checkLoop = new() { Content = "Loop", IsChecked = false, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) };
    private readonly ComboBox checkRate = new() { Header = "Tempo", ItemsSource = RateLabels, SelectedIndex = 0, MinWidth = 100 };
    private readonly TextBlock checkTime = new()
    {
        FontFamily = Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 8), Text = "00:00.00",
    };
    private readonly Grid tableHeader = new() { ColumnSpacing = 8, Padding = new Thickness(4, 4, 4, 6), Visibility = Visibility.Collapsed };
    private readonly StackPanel tableRows = new() { Spacing = 2 };
    private readonly TextBlock tableEmpty = new() { Text = "Noch keine Zeitstempel. Baue zuerst Lyrics auf.", Opacity = 0.7 };
    private readonly ChipPanel statsPanel = new();
    private readonly TextBox review = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = Mono,
        FontSize = 13, MinHeight = 200,
    };
    private readonly Button applyButton = new() { Content = "Im Player anwenden", Visibility = Visibility.Collapsed };
    private readonly Button copyButton = new() { Content = "Lyrics kopieren", CornerRadius = Radius };
    private readonly Button exportButton = new() { Content = "ELRC exportieren …", CornerRadius = Radius };

    private readonly List<Button> playButtons = [];
    private readonly List<ToggleButton> loopBoxes = [];
    private readonly List<ComboBox> rateBoxes = [];
    private readonly List<TextBlock> timeLabels = [];
    private readonly List<ChipView> chipViews = [];
    private readonly List<TableRowView> tableRowViews = [];

    private TimingResult? result;
    private StanzaPlan? stanzas;
    private TimingMode mode = TimingMode.Word;
    private Step currentStep = Step.Lines;
    private int activeLineIndex = -1;
    private int shownCurrentWord = -2;
    private int hoveredChip = -1;
    private double rate = 1.0;
    private bool loop;
    private bool playing;
    private bool waitingForSeek;
    private long seekIssuedAt;
    private bool updatingSlider;
    private bool updatingRate;
    private bool updatingLoop;
    private bool updatingCheckPicker;
    private bool updatingTable;
    private bool closed;
    private bool exporting;

    public event Action<string>? LyricsApplied;
    public event Action? BackRequested;

    public TimingStudioView(Window owner)
    {
        ownerHandle = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        Visibility = Visibility.Collapsed;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Foreground = Ink;
        Content = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        titleText.Text = "Lyrics-Editor";
        var header = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 0, 0, 16),
            BorderBrush = LineBrush, BorderThickness = new Thickness(0, 0, 0, 1) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        var backLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        backLabel.Children.Add(new FontIcon { Glyph = "\uE72B", FontSize = 14 });
        backLabel.Children.Add(new TextBlock { Text = "Zurück", FontSize = 15 });
        backToPlayer.Content = backLabel;
        AutomationProperties.SetName(backToPlayer, "Zurück");
        backToPlayer.Click += (_, _) => BackRequested?.Invoke();
        header.Children.Add(backToPlayer);
        Grid.SetColumn(titleText, 1);
        header.Children.Add(titleText);
        root.Children.Add(header);
        AutomationProperties.SetName(sourceText, "Songtext mit Zeitangaben");
        AutomationProperties.SetName(timingMode, "Timing-Modus");
        sourceScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        sourceScroll.Content = sourcePanel;
        Grid.SetRow(sourceScroll, 1);
        Grid.SetRow(editor, 1);
        root.Children.Add(sourceScroll);
        root.Children.Add(editor);
        Grid.SetRow(status, 2);
        root.Children.Add(status);
        BuildSourcePanel();
        BuildEditor();
        Primary(tapButton);
        Primary(finishButton);
        Primary(exportButton);
        root.KeyDown += OnRootKeyDown;
        timer.Tick += (_, _) => OnTick();
    }

    public void AttachSong(string path, string mediaPath, string title, string lyrics)
    {
        if (player is not null) return;
        var source = MediaSource.CreateFromUri(new Uri(mediaPath));
        MediaPlayer? preview = null;
        try
        {
            preview = new MediaPlayer();
            preview.CommandManager.IsEnabled = false;
            preview.Source = source;
        }
        catch
        {
            preview?.Dispose();
            source.Dispose();
            throw;
        }
        player = preview;
        previewSource = source;
        songPath = path;
        titleText.Text = title;
        currentLyrics = lyrics;
        if (string.IsNullOrWhiteSpace(sourceText.Text) && result is null) sourceText.Text = lyrics;
        importFromPlayer.Visibility = applyButton.Visibility = Visibility.Visible;
        importFromPlayer.IsEnabled = !string.IsNullOrWhiteSpace(lyrics);
    }

    public void ShowEditor()
    {
        Visibility = Visibility.Visible;
        if (player is not null) timer.Start();
        UpdateTransportUi();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!closed && Visibility == Visibility.Visible) backToPlayer.Focus(FocusState.Programmatic);
        });
    }

    public void HideEditor()
    {
        timer.Stop();
        StopPlayback();
        Visibility = Visibility.Collapsed;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        HideEditor();
        player?.Dispose();
        previewSource?.Dispose();
    }

    private void BuildSourcePanel()
    {
        sourcePanel.Children.Add(new TextBlock { Text = "Lyrics", FontSize = 48, FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI Variable Display"), TextWrapping = TextWrapping.Wrap, Foreground = Ink });
        sourcePanel.Children.Add(new TextBlock
        {
            Text = "Öffne eine LRC- oder ELRC-Datei oder füge Zeilen mit Startzeiten ein.",
            Foreground = Muted, TextWrapping = TextWrapping.Wrap,
        });
        var sources = new ChipPanel();
        importFromPlayer.Click += (_, _) =>
        {
            sourceText.Text = currentLyrics;
            status.Text = "Aktuelle Lyrics übernommen.";
        };
        var open = new Button { Content = "Datei öffnen …", CornerRadius = Radius };
        open.Click += async (_, _) => await OpenLyrics(open);
        sources.Children.Add(open);
        sources.Children.Add(importFromPlayer);
        sourcePanel.Children.Add(sources);
        sourcePanel.Children.Add(sourceText);
        var buildRow = new ChipPanel();
        buildRow.Children.Add(timingMode);
        var build = new Button
        {
            Content = "Timing", FontSize = 18, Padding = new Thickness(32, 10, 32, 10), FontWeight = FontWeights.SemiBold, MinHeight = 48, CornerRadius = Radius,
        };
        Primary(build);
        build.Click += (_, _) => BuildLines();
        buildRow.Children.Add(build);
        backToEditor.Click += (_, _) =>
        {
            sourceScroll.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            PlayerMotion.Enter(editor, 24);
        };
        buildRow.Children.Add(backToEditor);
        sourcePanel.Children.Add(buildRow);
    }

    private void BuildEditor()
    {
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editor.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var nav = new ChipPanel();
        foreach (var (step, label) in new[] { (Step.Lines, "Timing"), (Step.Check, "Zeiten prüfen"), (Step.Lyrics, "Übernehmen & exportieren") })
        {
            var button = new Button { Content = label, CornerRadius = Radius, Padding = new Thickness(16, 9, 16, 9), FontWeight = FontWeights.SemiBold };
            button.Click += (_, _) => SetStep(step);
            stepButtons[step] = button;
            nav.Children.Add(button);
        }
        var changeSource = new Button { Content = "Quelle ändern", CornerRadius = Radius, Padding = new Thickness(16, 9, 16, 9) };
        changeSource.Click += (_, _) => ShowSource();
        nav.Children.Add(changeSource);
        editor.Children.Add(nav);
        Grid.SetRow(stage, 1);
        editor.Children.Add(stage);
        stage.Children.Add(linesPane);
        stage.Children.Add(checkPane);
        stage.Children.Add(lyricsPane);
        BuildLinesPane();
        BuildCheckPane();
        BuildLyricsPane();
    }

    private async Task OpenLyrics(Button open)
    {
        open.IsEnabled = false;
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, ownerHandle);
            picker.FileTypeFilter.Add(".lrc");
            picker.FileTypeFilter.Add(".elrc");
            var file = await picker.PickSingleFileAsync();
            if (file is null || closed) return;
            var text = await File.ReadAllTextAsync(file.Path);
            if (closed) return;
            sourceText.Text = text;
            status.Text = $"{file.Name} geladen.";
        }
        catch (Exception error) { if (!closed) status.Text = error.Message; }
        finally { if (!closed) open.IsEnabled = true; }
    }

    private void BuildLines()
    {
        if (string.IsNullOrWhiteSpace(sourceText.Text))
        {
            status.Text = "Bitte füge zuerst eine LRC mit Zeilen-Timestamps ein.";
            return;
        }
        mode = timingMode.SelectedIndex == 1 ? TimingMode.Syllable : TimingMode.Word;
        TimingResult built;
        try { built = LyricTiming.Build(sourceText.Text, mode); }
        catch (Exception error)
        {
            status.Text = $"Zeilen konnten nicht aufgebaut werden: {error.Message}";
            return;
        }
        if (!built.Ok || built.Lines.Count == 0)
        {
            status.Text = built.Errors.FirstOrDefault() ?? "Keine Zeilen mit Zeitstempel gefunden.";
            return;
        }
        StopPlayback();
        result = built;
        stanzas = LyricTiming.BuildStanzas(result.Lines);
        activeLineIndex = result.Lines[0].Index;
        shownCurrentWord = -2;
        sourceScroll.Visibility = Visibility.Collapsed;
        editor.Visibility = Visibility.Visible;
        PlayerMotion.Enter(editor, 24);
        SetStep(Step.Lines);
        SyncCheckPicker();
        status.Text = $"{result.Lines.Count} {(result.Lines.Count == 1 ? "Zeile" : "Zeilen")} aufgebaut.";
    }

    private void ShowSource()
    {
        StopPlayback();
        editor.Visibility = Visibility.Collapsed;
        sourceScroll.Visibility = Visibility.Visible;
        PlayerMotion.Enter(sourceScroll, -24);
        backToEditor.Visibility = result is null ? Visibility.Collapsed : Visibility.Visible;
        status.Text = "";
    }

    private void SetStep(Step step)
    {
        StopPlayback();
        var previous = currentStep;
        currentStep = step;
        linesPane.Visibility = step == Step.Lines ? Visibility.Visible : Visibility.Collapsed;
        checkPane.Visibility = step == Step.Check ? Visibility.Visible : Visibility.Collapsed;
        lyricsPane.Visibility = step == Step.Lyrics ? Visibility.Visible : Visibility.Collapsed;
        if (previous != step)
            PlayerMotion.Enter(stage, (int)step > (int)previous ? 20 : -20, 0, 235);
        foreach (var (key, button) in stepButtons)
        {
            if (key == step)
            {
                button.Background = Selected;
                button.Foreground = Ink;
                button.BorderBrush = Ink;
            }
            else
            {
                button.ClearValue(Control.BorderBrushProperty);
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.ForegroundProperty);
            }
        }
        status.Text = "";
        if (step == Step.Lines)
        {
            RenderLineList();
            RenderLineEditor();
        }
        else if (step == Step.Check)
        {
            SyncCheckPicker();
            RenderWarnings();
            RenderTable();
        }
        else
        {
            RenderLyrics();
        }
        UpdateTransportUi();
    }

    private void BuildLinesPane()
    {
        var page = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 8, 0) };
        page.Children.Add(new TextBlock { Text = "Songzeilen", FontSize = 20, FontWeight = FontWeights.SemiBold });
        page.Children.Add(lineList);
        var danger = new Expander
        {
            Header = "Erweitert: alles zurücksetzen", HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var dangerPanel = new StackPanel { Spacing = 8 };
        dangerPanel.Children.Add(new TextBlock
        {
            Text = "Setzt alle Wort-Zeiten auf die Schätzung zurück. Der Song bleibt geladen.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12,
        });
        var resetAll = new Button
        {
            Content = "Alle Zeilen zurücksetzen", CornerRadius = Radius,
            Background = Paper, Foreground = Ink, BorderBrush = Ink, BorderThickness = new Thickness(1),
        };
        resetAll.Click += (_, _) => ResetAllLines();
        dangerPanel.Children.Add(resetAll);
        danger.Content = dangerPanel;
        page.Children.Add(danger);
        var browser = new ScrollViewer { Content = page };
        var workspace = new StackPanel { Spacing = 12 };
        workspace.Children.Add(editorEmpty);
        workspace.Children.Add(editorCard);
        editorScroll.Content = workspace;
        linesPane.Children.Add(browser);
        linesPane.Children.Add(editorScroll);
        var sidebar = new ColumnDefinition();
        var listRow = new RowDefinition();
        linesPane.ColumnDefinitions.Add(sidebar);
        linesPane.ColumnDefinitions.Add(new ColumnDefinition());
        linesPane.RowDefinitions.Add(new RowDefinition());
        linesPane.RowDefinitions.Add(listRow);
        linesPane.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 980;
            sidebar.Width = new GridLength(narrow ? 0 : Math.Clamp(e.NewSize.Width * 0.28, 310, 410));
            listRow.Height = new GridLength(narrow ? Math.Min(210, e.NewSize.Height * 0.34) : 0);
            Grid.SetRow(browser, narrow ? 1 : 0);
            Grid.SetColumn(browser, narrow ? 1 : 0);
        };
        Grid.SetColumn(editorScroll, 1);

        var editorContent = new StackPanel { Spacing = 16 };
        editorCard.Child = editorContent;
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var context = new StackPanel { Spacing = 4 };
        context.Children.Add(editorStanza);
        context.Children.Add(editorRange);
        header.Children.Add(context);
        var close = new Button { Content = "Zeile schließen", HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in new ButtonBase[] { close, editorLoop, resetLineButton, editorPlay, tapButton })
        {
            button.CornerRadius = Radius;
            button.BorderBrush = LineBrush;
            button.BorderThickness = new Thickness(1);
            button.MinHeight = button == tapButton ? 60 : 44;
            button.Padding = new Thickness(20, 6, 20, 6);
            button.FontWeight = FontWeights.Bold;
            button.VerticalAlignment = VerticalAlignment.Center;
        }
        close.Click += (_, _) => CloseLineEditor();
        Grid.SetColumn(close, 1);
        header.Children.Add(close);
        editorContent.Children.Add(header);
        editorContent.Children.Add(new Border
        {
            Padding = new Thickness(0, 20, 0, 24), Child = editorText, MinHeight = 118,
            BorderBrush = LineBrush, BorderThickness = new Thickness(0, 0, 0, 1),
        });

        var transport = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        transport.ColumnDefinitions.Add(new ColumnDefinition());
        transport.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        transport.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var playback = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        editorPlay.Click += (_, _) => TogglePlayback();
        playButtons.Add(editorPlay);
        playback.Children.Add(editorPlay);
        editorLoop.Checked += (_, _) => OnLoopChanged(true);
        editorLoop.Unchecked += (_, _) => OnLoopChanged(false);
        loopBoxes.Add(editorLoop);
        playback.Children.Add(editorLoop);
        playback.Children.Add(new TextBlock
        {
            Text = "Tempo", Foreground = Ink, FontSize = 12, FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        AutomationProperties.SetName(editorRate, "Tempo");
        editorRate.SelectionChanged += (_, _) => OnRateChanged(editorRate);
        rateBoxes.Add(editorRate);
        playback.Children.Add(editorRate);
        transport.Children.Add(playback);
        editorContent.Children.Add(transport);

        var progress = new Grid { ColumnSpacing = 10 };
        progress.ColumnDefinitions.Add(new ColumnDefinition());
        progress.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetName(spanSlider, "Position im Ausschnitt");
        spanSlider.ValueChanged += (_, e) => OnSliderChanged(e.NewValue);
        progress.Children.Add(spanSlider);
        Grid.SetColumn(editorTime, 1);
        timeLabels.Add(editorTime);
        progress.Children.Add(editorTime);
        transport.Children.Add(progress);
        Grid.SetColumn(progress, 1);

        editorContent.Children.Add(wordChips);

        var controls = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
        controls.ColumnDefinitions.Add(new ColumnDefinition());
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tapButton.Click += (_, _) => TapWord();
        controls.Children.Add(tapButton);
        resetLineButton.Click += (_, _) => ResetCurrentLine();
        Grid.SetColumn(resetLineButton, 1);
        controls.Children.Add(resetLineButton);
        editorContent.Children.Add(controls);
        editorContent.Children.Add(editorHint);

        editorContent.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            bool stackTransport = width < 720;
            Grid.SetRow(progress, stackTransport ? 1 : 0);
            Grid.SetColumn(progress, stackTransport ? 0 : 1);
            Grid.SetColumnSpan(progress, stackTransport ? 2 : 1);
            bool compact = width < 500;
            playback.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
            Grid.SetRow(resetLineButton, compact ? 1 : 0);
            Grid.SetColumn(resetLineButton, compact ? 0 : 1);
            Grid.SetColumnSpan(tapButton, compact ? 2 : 1);
            editorText.FontSize = compact ? 25 : width < 800 ? 32 : 40;
        };

        nextStanzaButton.Click += (_, _) => OpenNextStanza();
        finishButton.Click += (_, _) => { StopPlayback(); SetStep(Step.Lyrics); };
        nextActions.Children.Add(nextStanzaButton);
        nextActions.Children.Add(finishButton);
        editorContent.Children.Add(nextActions);
    }

    private void RenderLineList()
    {
        lineList.Children.Clear();
        if (result is null || stanzas is null) return;
        foreach (var stanza in stanzas.Stanzas)
        {
            var lines = LyricTiming.StanzaLines(stanzas, result, stanza.Number);
            int done = lines.Count(LyricTiming.IsLineDone);
            var head = new Grid { ColumnSpacing = 8, Margin = new Thickness(2, 10, 2, 0) };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock { Text = $"Strophe {stanza.Number}", FontWeight = FontWeights.SemiBold });
            var progress = new TextBlock
            {
                Text = $"{done} von {lines.Count} {(lines.Count == 1 ? "Zeile getimt" : "Zeilen getimt")}",
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = lines.Count > 0 && done == lines.Count ? Ink : Muted,
            };
            Grid.SetColumn(progress, 1);
            head.Children.Add(progress);
            lineList.Children.Add(head);
            foreach (var line in lines) lineList.Children.Add(CreateLineButton(line));
        }
    }

    private Button CreateLineButton(TimingLine line)
    {
        bool active = line.Index == activeLineIndex;
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var time = new TextBlock
        {
            Text = LyricTiming.FormatTime(line.TimeMs), FontFamily = Mono, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, Foreground = active ? Ink : Muted,
        };
        var text = new TextBlock
        {
            Text = line.Text, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Ink,
        };
        var state = new TextBlock
        {
            Text = LyricTiming.IsLineDone(line) ? "Fertig" : LyricTiming.IsLineAdjusted(line) ? "In Arbeit" : "", FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, Foreground = active ? Ink : Muted,
        };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(state, 2);
        grid.Children.Add(time);
        grid.Children.Add(text);
        grid.Children.Add(state);
        var button = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = Radius,
            Padding = new Thickness(10, 8, 10, 8), Background = active ? Selected : Paper,
            BorderBrush = active ? Ink : LineBrush, BorderThickness = new Thickness(active ? 4 : 1, 0, 0, 0),
        };
        AutomationProperties.SetName(button, $"Zeile {line.Index}: {line.Text}");
        button.Click += (_, _) => OpenLine(line.Index, autoPlay: true);
        return button;
    }

    private void OpenLine(int lineIndex, bool autoPlay)
    {
        if (result is null) return;
        var line = result.Lines.FirstOrDefault(item => item.Index == lineIndex);
        if (line is null) return;
        StopPlayback();
        activeLineIndex = lineIndex;
        shownCurrentWord = -2;
        RenderLineList();
        RenderLineEditor();
        editorScroll.ChangeView(null, 0, null, disableAnimation: true);
        SyncCheckPicker();
        if (autoPlay && player is not null && player.PlaybackSession.CanSeek && LineRange(line) is { } range)
            StartExcerpt(range);
        var target = tapButton.IsEnabled ? tapButton : (Control)editorPlay;
        target.Focus(FocusState.Programmatic);
    }

    private void CloseLineEditor()
    {
        StopPlayback();
        activeLineIndex = -1;
        shownCurrentWord = -2;
        status.Text = "";
        RenderLineList();
        RenderLineEditor();
        SyncCheckPicker();
        UpdateTransportUi();
    }

    private void RenderLineEditor()
    {
        var line = ActiveLine;
        editorEmpty.Visibility = line is null ? Visibility.Visible : Visibility.Collapsed;
        editorCard.Visibility = line is null ? Visibility.Collapsed : Visibility.Visible;
        if (line is null)
        {
            UpdatePlayButtons();
            UpdateTransportUi();
            return;
        }
        int stanzaNumber = CurrentStanzaNumber();
        editorStanza.Text = stanzaNumber > 0 && stanzas is not null
            ? $"Strophe {stanzaNumber}   /   Zeile {line.Index}"
            : "";
        var range = LineRange(line);
        editorRange.Text = range is { } value
            ? $"Ausschnitt {LyricTiming.FormatTime(value.Start)} – {LyricTiming.FormatTime(value.End)}"
            : "";
        RenderChips();
        UpdateStanzaActions();
        UpdatePlayButtons();
        UpdateTransportUi();
    }

    private void RenderChips()
    {
        editorText.Inlines.Clear();
        lyricRuns.Clear();
        wordChips.Children.Clear();
        chipViews.Clear();
        hoveredChip = -1;
        shownCurrentWord = -2;
        var line = ActiveLine;
        if (line is null) return;
        for (int i = 0; i < line.Words.Count; i++)
        {
            var word = line.Words[i];
            var run = new Run { Text = (i == 0 ? "" : " ") + word.Text };
            editorText.Inlines.Add(run);
            lyricRuns.Add(run);
            var text = new TextBlock
            {
                Text = word.Text, FontSize = 15, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            };
            var time = new TextBlock
            {
                Text = LyricTiming.FormatTime(word.StartMs), FontSize = 11, FontFamily = Mono,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var cue = new TextBlock
            {
                Text = "Als Nächstes", FontSize = 11, FontWeight = FontWeights.Bold, Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var stack = new StackPanel { Spacing = 1 };
            stack.Children.Add(text);
            stack.Children.Add(time);
            stack.Children.Add(cue);
            var button = new Button
            {
                Content = stack, MinHeight = 72, CornerRadius = Radius,
                Padding = new Thickness(12, 6, 12, 6), BorderThickness = new Thickness(1),
            };

            int index = i;
            button.PointerEntered += (_, _) => SetHoveredChip(index, true);
            button.PointerExited += (_, _) => SetHoveredChip(index, false);
            button.Click += (_, _) => OnChipClick(index);
            AutomationProperties.SetName(button, $"Wort {i + 1}: {word.Text}, Start {LyricTiming.FormatTime(word.StartMs)}");
            chipViews.Add(new ChipView(button, text, time, cue, i));
            wordChips.Children.Add(button);
        }
        int next = LyricTiming.NextUnsetWord(line);
        string unit = mode == TimingMode.Syllable ? "Silbe" : "Wort";
        ((TextBlock)tapButton.Content).Text = next < 0 ? "Alle Einsätze gesetzt" : $"{unit} setzen   „{line.Words[next].Text}“";
        ApplyChipStyles();
    }

    private void ApplyChipStyles()
    {
        var line = ActiveLine;
        if (line is null) return;
        int next = LyricTiming.NextUnsetWord(line);
        foreach (var view in chipViews)
        {
            if (view.Index >= line.Words.Count) continue;
            var run = lyricRuns[view.Index];
            run.Foreground = shownCurrentWord < 0 || view.Index == shownCurrentWord ? Ink : Muted;
            run.TextDecorations = view.Index == shownCurrentWord
                ? Windows.UI.Text.TextDecorations.Underline : Windows.UI.Text.TextDecorations.None;
            StyleChip(view, line.Words[view.Index], view.Index, view.Index == next, view.Index == shownCurrentWord, view.Index == hoveredChip);
        }
    }

    private void SetHoveredChip(int index, bool entered)
    {
        if (entered) hoveredChip = index;
        else if (hoveredChip == index) hoveredChip = -1;
        ApplyChipStyles();
    }

    private static void StyleChip(ChipView view, TimingWord word, int index, bool next, bool current, bool hovered)
    {
        bool confirmed = index == 0 || word.Source == TimingSource.Original;
        var background = current ? Ink : hovered || confirmed ? Selected : Paper;
        var border = current || next || hovered ? Ink : LineBrush;
        view.Button.Background = background;
        view.Button.BorderBrush = border;
        view.Button.BorderThickness = new Thickness(next ? 2 : 1);


        view.Text.Foreground = current ? Paper : Ink;
        view.Time.Foreground = current ? Paper : Muted;
        view.Cue.Foreground = current ? Paper : Ink;
        view.Cue.Visibility = next ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(view.Button, next ? "Als Nächstes tippen" : "");
    }

    private static int CurrentWordAt(TimingLine line, double positionMs)
    {
        for (int i = 0; i < line.Words.Count; i++)
            if (positionMs >= line.Words[i].StartMs && positionMs < line.Words[i].EndMs) return i;
        return -1;
    }

    private void UpdateStanzaActions()
    {
        var line = ActiveLine;
        int number = CurrentStanzaNumber();
        bool done = line is not null && number > 0 && stanzas is not null && result is not null &&
            LyricTiming.IsStanzaDone(stanzas, result, number);
        int next = done && stanzas is not null ? LyricTiming.NextStanzaNumber(stanzas, number) : 0;
        nextActions.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        nextStanzaButton.Visibility = done && next > 0 ? Visibility.Visible : Visibility.Collapsed;
        finishButton.Visibility = done && next <= 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenNextStanza()
    {
        if (stanzas is null || result is null) return;
        int next = LyricTiming.NextStanzaNumber(stanzas, CurrentStanzaNumber());
        if (next <= 0) return;
        var lines = LyricTiming.StanzaLines(stanzas, result, next);
        if (lines.Count == 0) return;
        OpenLine(lines[0].Index, autoPlay: true);
        status.Text = $"Strophe {next} geöffnet.";
    }

    private int CurrentStanzaNumber()
    {
        if (stanzas is null || activeLineIndex < 0) return 0;
        return stanzas.StanzaOfLine.TryGetValue(activeLineIndex, out var number) ? number : 0;
    }

    private TimingLine? ActiveLine => result?.Lines.FirstOrDefault(line => line.Index == activeLineIndex);

    private (long Start, long End)? LineRange(TimingLine line)
    {
        if (result is null) return null;
        long start = line.TimeMs;
        int position = result.Lines.FindIndex(item => item.Index == line.Index);
        long end = position >= 0 && position + 1 < result.Lines.Count
            ? result.Lines[position + 1].TimeMs
            : line.Words.Count > 0 ? line.Words[^1].EndMs : start;
        double durationMs = (player?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0) * 1000.0;
        if (durationMs > 0) end = Math.Min(end, (long)Math.Round(durationMs));
        if (end <= start) end = durationMs > start ? (long)Math.Round(durationMs) : start + 5000;
        return end > start ? (start, end) : null;
    }

    private static double RateForIndex(int index) => index switch { 1 => 0.75, 2 => 0.5, 3 => 0.25, _ => 1.0 };

    private bool ApplyRate()
    {
        if (player is null) return true;
        try
        {
            player.PlaybackSession.PlaybackRate = rate;
            return true;
        }
        catch (Exception) { return false; }
    }

    private void OnRateChanged(ComboBox box)
    {
        if (updatingRate) return;
        int index = box.SelectedIndex;
        if (index < 0) return;
        rate = RateForIndex(index);
        updatingRate = true;
        foreach (var other in rateBoxes) other.SelectedIndex = index;
        updatingRate = false;
        if (!ApplyRate()) status.Text = "Dieses Tempo wird von der Wiedergabe nicht unterstützt.";
    }

    private void OnLoopChanged(bool value)
    {
        if (updatingLoop) return;
        loop = value;
        updatingLoop = true;
        foreach (var box in loopBoxes) box.IsChecked = value;
        updatingLoop = false;
    }

    private void OnSliderChanged(double value)
    {
        if (updatingSlider || player is null) return;
        var line = ActiveLine;
        if (line is null || LineRange(line) is not { } range) return;
        var session = player.PlaybackSession;
        if (!session.CanSeek) return;
        double ms = range.Start + value / 1000.0 * (range.End - range.Start);
        session.Position = TimeSpan.FromSeconds(ms / 1000.0);
        UpdateTransportUi();
    }

    private void TogglePlayback()
    {
        var line = ActiveLine;
        if (line is null)
        {
            status.Text = "Wähle zuerst eine Zeile.";
            return;
        }
        if (playing)
        {
            StopPlayback();
            return;
        }
        if (player is null || !player.PlaybackSession.CanSeek || LineRange(line) is not { } range)
        {
            status.Text = "Für diese Zeile ist kein abspielbarer Ausschnitt verfügbar.";
            return;
        }
        double positionMs = player.PlaybackSession.Position.TotalSeconds * 1000.0;
        if (positionMs < range.Start - 20 || positionMs >= range.End - 20)
        {
            StartExcerpt(range);
        }
        else
        {
            ApplyRate();
            waitingForSeek = false;
            playing = true;
            player.Play();
            UpdatePlayButtons();
        }
        status.Text = "";
    }

    private void StartExcerpt((long Start, long End) range)
    {
        if (player is null) return;
        var session = player.PlaybackSession;
        waitingForSeek = true;
        playing = true;
        seekIssuedAt = Environment.TickCount64;
        ApplyRate();
        session.Position = TimeSpan.FromSeconds(range.Start / 1000.0);
        ApplyRate();
        player.Play();
        UpdatePlayButtons();
    }

    private void StopPlayback()
    {
        if (playing) player?.Pause();
        playing = false;
        waitingForSeek = false;
        UpdatePlayButtons();
    }

    private void CompleteExcerpt((long Start, long End) range)
    {
        if (loop)
        {
            StartExcerpt(range);
            return;
        }
        StopPlayback();
    }

    private void OnTick()
    {
        if (closed || player is null) return;
        var line = ActiveLine;
        if (playing && line is not null && LineRange(line) is { } range)
        {
            var session = player.PlaybackSession;
            double positionMs = session.Position.TotalSeconds * 1000.0;
            if (waitingForSeek)
            {
                // Until the seek has landed, the session still reports the position from before the seek.
                // Never treat that stale position as "excerpt finished", or a replay from the line end stops at once.
                if (positionMs >= range.Start - 50 && positionMs < range.End)
                {
                    waitingForSeek = false;
                }
                else if (Environment.TickCount64 - seekIssuedAt > 3000)
                {
                    StopPlayback();
                }
            }
            else if (positionMs >= range.End - 5)
            {
                CompleteExcerpt(range);
            }
            else if (positionMs < range.Start - 100)
            {
                if (loop) StartExcerpt(range);
                else StopPlayback();
            }
        }
        UpdateTransportUi();
    }

    private void UpdatePlayButtons()
    {
        string label = playing ? "Pause" : "Ausschnitt abspielen";
        foreach (var button in playButtons)
            if (!Equals(button.Content, label)) button.Content = label;
    }

    private void UpdateTransportUi()
    {
        var line = ActiveLine;
        var range = line is null ? null : LineRange(line);
        bool ready = range is not null && player?.PlaybackSession.CanSeek == true;
        if (editorPlay.IsEnabled != ready)
            editorPlay.IsEnabled = editorLoop.IsEnabled = spanSlider.IsEnabled = editorRate.IsEnabled = ready;
        if (checkPlay.IsEnabled != ready)
            checkPlay.IsEnabled = checkLoop.IsEnabled = checkRate.IsEnabled = ready;
        bool canTap = ready && line is not null && LyricTiming.NextUnsetWord(line) >= 0;
        if (tapButton.IsEnabled != canTap) tapButton.IsEnabled = canTap;
        string hint = ready
            ? "Klicke beim Einsatz auf „Wort setzen“. Zum Korrigieren klicke direkt auf ein Wort."
            : "Kein abspielbarer Song verfügbar. Unter „Zeiten prüfen“ kannst du die Zeiten von Hand eingeben.";
        if (editorHint.Text != hint) editorHint.Text = hint;
        double positionMs = ready ? player!.PlaybackSession.Position.TotalMilliseconds : range?.Start ?? 0;
        double shown = range is { } value ? Math.Clamp(positionMs, value.Start, value.End) : 0;
        string text = range is { } r
            ? $"{LyricTiming.FormatTime(shown)} / {LyricTiming.FormatTime(r.End)}"
            : "00:00.00";
        foreach (var label in timeLabels)
            if (label.Text != text) label.Text = text;
        if (range is not { } window || line is null) return;
        double ratio = Math.Clamp(1000.0 * (shown - window.Start) / Math.Max(1, window.End - window.Start), 0, 1000);
        if (!updatingSlider && Math.Abs(spanSlider.Value - ratio) > 0.5)
        {
            updatingSlider = true;
            spanSlider.Value = ratio;
            updatingSlider = false;
        }
        int current = ready ? CurrentWordAt(line, shown) : -1;
        if (current != shownCurrentWord)
        {
            shownCurrentWord = current;
            ApplyChipStyles();
        }
    }

    private void TapWord()
    {
        if (result is null || currentStep != Step.Lines) return;
        var line = ActiveLine;
        if (line is null) return;
        int index = LyricTiming.NextUnsetWord(line);
        if (index < 0)
        {
            status.Text = "Alle Wörter sind gesetzt. Tippe ein Wort direkt an, um es neu zu setzen.";
            return;
        }
        if (player is null)
        {
            status.Text = "Kein Song geladen.";
            return;
        }
        double positionMs = player.PlaybackSession.Position.TotalSeconds * 1000.0;
        long windowStart = line.TimeMs;
        long windowEnd = LineRange(line)?.End ?? line.TimeMs;
        var outcome = LyricTiming.SetWordStartAt(result, line.Index, index, positionMs, windowStart, windowEnd);
        if (!outcome.Ok)
        {
            status.Text = outcome.Error ?? "Zeit konnte nicht gesetzt werden.";
            return;
        }
        var updated = line.Words[index];
        status.Text = LyricTiming.NextUnsetWord(line) >= 0
            ? $"Wort bei {LyricTiming.FormatTime(updated.StartMs)} gesetzt."
            : "Alle Wörter der Zeile sind gesetzt.";
        RefreshAfterEdit(line.Index);
    }

    private void OnChipClick(int index)
    {
        if (result is null) return;
        var line = ActiveLine;
        if (line is null) return;
        if (index == 0)
        {
            status.Text = "Das erste Wort beginnt mit dem Zeilen-Timestamp.";
            return;
        }
        if (player is null || !player.PlaybackSession.CanSeek || LineRange(line) is not { } range)
        {
            status.Text = "Kein Song geladen.";
            return;
        }
        double positionMs = player.PlaybackSession.Position.TotalSeconds * 1000.0;
        var outcome = LyricTiming.SetWordStartAt(result, line.Index, index, positionMs, range.Start, range.End);
        if (!outcome.Ok)
        {
            status.Text = outcome.Error ?? "Zeit konnte nicht gesetzt werden.";
            return;
        }
        var updated = line.Words[index];
        status.Text = $"Wort „{updated.Text}“ bei {LyricTiming.FormatTime(updated.StartMs)} gesetzt.";
        RefreshAfterEdit(line.Index);
    }

    private void ResetCurrentLine()
    {
        if (result is null) return;
        var line = ActiveLine;
        if (line is null) return;
        LyricTiming.ResetLine(result, line.Index, mode);
        status.Text = "Zeile zurückgesetzt – du kannst neu tippen.";
        shownCurrentWord = -2;
        RenderLineList();
        RenderLineEditor();
        RenderWarnings();
        if (currentStep == Step.Lyrics) RenderLyrics();
    }

    private void ResetAllLines()
    {
        if (result is null) return;
        StopPlayback();
        LyricTiming.ResetAll(result, mode);
        stanzas = LyricTiming.BuildStanzas(result.Lines);
        status.Text = "Alle Zeiten zurückgesetzt – du kannst neu tippen.";
        shownCurrentWord = -2;
        RenderLineList();
        RenderLineEditor();
        RenderWarnings();
        SyncCheckPicker();
        if (currentStep == Step.Check) RenderTable();
        if (currentStep == Step.Lyrics) RenderLyrics();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (currentStep != Step.Lines || editor.Visibility != Visibility.Visible) return;
        var xamlRoot = root.XamlRoot;
        if (xamlRoot is null) return;
        var focused = FocusManager.GetFocusedElement(xamlRoot);
        bool textInput = focused is TextBox or NumberBox or ComboBox;
        if (e.Key == VirtualKey.Escape && !textInput)
        {
            if (ActiveLine is not null)
            {
                CloseLineEditor();
                e.Handled = true;
            }
            return;
        }
        if (e.Key != VirtualKey.Space || textInput || focused is Control) return;
        if (ActiveLine is null) return;
        e.Handled = true;
        TapWord();
    }

    private void BuildCheckPane()
    {
        var content = new StackPanel { Spacing = 12 };
        var warningHeader = new StackPanel { Spacing = 4 };
        warningHeader.Children.Add(new TextBlock
        {
            Text = "Bitte nachprüfen", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Ink,
        });
        warningHeader.Children.Add(warningItems);
        warningsCard.Child = warningHeader;
        content.Children.Add(warningsCard);
        content.Children.Add(new TextBlock { Text = "Zeitstempel prüfen", FontSize = 20, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "Start und Ende jedes Worts sind editierbar. Der Beginn des ersten Worts kommt fest aus dem Zeilen-Timestamp.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7,
        });

        var transport = new StackPanel { Spacing = 6 };
        checkLinePicker.SelectionChanged += (_, _) => OnCheckLineChanged();
        transport.Children.Add(checkLinePicker);
        var row = new ChipPanel();
        checkPlay.Click += (_, _) => TogglePlayback();
        playButtons.Add(checkPlay);
        row.Children.Add(checkPlay);
        checkLoop.Checked += (_, _) => OnLoopChanged(true);
        checkLoop.Unchecked += (_, _) => OnLoopChanged(false);
        loopBoxes.Add(checkLoop);
        row.Children.Add(checkLoop);
        checkRate.SelectionChanged += (_, _) => OnRateChanged(checkRate);
        rateBoxes.Add(checkRate);
        row.Children.Add(checkRate);
        timeLabels.Add(checkTime);
        row.Children.Add(checkTime);
        transport.Children.Add(row);
        content.Children.Add(transport);

        AddTableColumns(tableHeader);
        string[] headings = ["Zeile", "Wort", "Start", "Ende", "Quelle"];
        for (int i = 0; i < headings.Length; i++)
        {
            var label = new TextBlock { Text = headings[i], FontWeight = FontWeights.SemiBold, Foreground = Muted, FontSize = 12 };
            Grid.SetColumn(label, i);
            tableHeader.Children.Add(label);
        }
        content.Children.Add(tableHeader);
        content.Children.Add(tableEmpty);
        content.Children.Add(tableRows);
        checkPane.Content = content;
    }

    private static void AddTableColumns(Grid grid)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
    }

    private void OnCheckLineChanged()
    {
        if (updatingCheckPicker || result is null) return;
        int position = checkLinePicker.SelectedIndex;
        if ((uint)position >= result.Lines.Count) return;
        StopPlayback();
        activeLineIndex = result.Lines[position].Index;
        shownCurrentWord = -2;
        RenderLineList();
        RenderLineEditor();
        UpdateTransportUi();
        status.Text = "";
    }

    private void SyncCheckPicker()
    {
        updatingCheckPicker = true;
        if (result is null)
        {
            checkLinePicker.ItemsSource = null;
            checkLinePicker.SelectedIndex = -1;
        }
        else
        {
            checkLinePicker.ItemsSource = result.Lines
                .Select(line => $"{LyricTiming.FormatTime(line.TimeMs)}  {line.Text}").ToArray();
            checkLinePicker.SelectedIndex = result.Lines.FindIndex(line => line.Index == activeLineIndex);
        }
        updatingCheckPicker = false;
    }

    private void RenderWarnings()
    {
        warningItems.Children.Clear();
        var items = new List<(string Text, bool Error)>();
        if (result is not null)
        {
            items.AddRange(result.Errors.Select(error => (error, true)));
            items.AddRange(result.Notices.Where(notice => !string.IsNullOrWhiteSpace(notice)).Select(notice => (notice, false)));
            foreach (var warning in result.Warnings)
            {
                if (string.IsNullOrWhiteSpace(warning.Reason)) continue;
                string text = warning.LineIndex > 0 ? $"Zeile {warning.LineIndex}: {warning.Reason}" : warning.Reason;
                items.Add((text, false));
            }
        }
        foreach (var (text, error) in items)
        {
            warningItems.Children.Add(new TextBlock
            {
                Text = "• " + text, TextWrapping = TextWrapping.Wrap, Foreground = error ? Ink : Muted, FontSize = 13,
            });
        }
        warningsCard.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderTable()
    {
        tableRows.Children.Clear();
        tableRowViews.Clear();
        tableHeader.Visibility = Visibility.Collapsed;
        tableEmpty.Visibility = Visibility.Collapsed;
        if (result is null || result.Lines.Count == 0)
        {
            tableEmpty.Visibility = Visibility.Visible;
            return;
        }
        tableHeader.Visibility = Visibility.Visible;
        updatingTable = true;
        try
        {
            foreach (var line in result.Lines)
            {
                for (int wordIndex = 0; wordIndex < line.Words.Count; wordIndex++)
                {
                    var word = line.Words[wordIndex];
                    var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(4, 2, 4, 2) };
                    AddTableColumns(grid);
                    var lineNumber = new TextBlock
                    {
                        Text = wordIndex == 0 ? line.Index.ToString() : "", VerticalAlignment = VerticalAlignment.Center,
                        Foreground = Muted, FontFamily = Mono, FontSize = 12,
                    };
                    var wordText = new TextBlock
                    {
                        Text = word.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    };
                    var startBox = new TextBox
                    {
                        Text = LyricTiming.FormatTime(word.StartMs), Width = 92, FontFamily = Mono,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var endBox = new TextBox
                    {
                        Text = LyricTiming.FormatTime(word.EndMs), Width = 92, FontFamily = Mono,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var badgeText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
                    var badge = new Border
                    {
                        CornerRadius = Radius, Padding = new Thickness(8, 2, 8, 2),
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                        Child = badgeText,
                    };
                    SetBadge(badge, badgeText, word.Source);
                    var view = new TableRowView(line.Index, wordIndex, startBox, endBox, badge, badgeText);
                    if (wordIndex == 0)
                    {
                        startBox.IsReadOnly = true;
                        startBox.Opacity = 0.7;
                        ToolTipService.SetToolTip(startBox, "Kommt aus dem Zeilen-Timestamp");
                        AutomationProperties.SetName(startBox, $"Start, Zeile {line.Index}, {word.Text} (fest)");
                    }
                    else
                    {
                        AutomationProperties.SetName(startBox, $"Start, Zeile {line.Index}, {word.Text}");
                        startBox.LostFocus += (_, _) => CommitCell(view, startBox, false);
                        startBox.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; CommitCell(view, startBox, false); } };
                    }
                    AutomationProperties.SetName(endBox, $"Ende, Zeile {line.Index}, {word.Text}");
                    endBox.LostFocus += (_, _) => CommitCell(view, endBox, true);
                    endBox.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; CommitCell(view, endBox, true); } };
                    Grid.SetColumn(lineNumber, 0);
                    Grid.SetColumn(wordText, 1);
                    Grid.SetColumn(startBox, 2);
                    Grid.SetColumn(endBox, 3);
                    Grid.SetColumn(badge, 4);
                    grid.Children.Add(lineNumber);
                    grid.Children.Add(wordText);
                    grid.Children.Add(startBox);
                    grid.Children.Add(endBox);
                    grid.Children.Add(badge);
                    tableRowViews.Add(view);
                    tableRows.Children.Add(grid);
                }
            }
        }
        finally { updatingTable = false; }
    }

    private void CommitCell(TableRowView row, TextBox box, bool isEnd)
    {
        if (updatingTable || result is null) return;
        var outcome = LyricTiming.SetWordTime(result, row.LineIndex, row.WordIndex, isEnd, box.Text);
        if (!outcome.Ok)
        {
            status.Text = outcome.Error ?? "Ungültige Zeit. Format: mm:ss.xx";
            RefreshLineRows(row.LineIndex);
            return;
        }
        status.Text = "Wortzeit übernommen.";
        RefreshLineRows(row.LineIndex);
        RefreshAfterEdit(row.LineIndex);
    }

    private void RefreshLineRows(int lineIndex)
    {
        if (result is null) return;
        var line = result.Lines.FirstOrDefault(item => item.Index == lineIndex);
        if (line is null) return;
        bool previous = updatingTable;
        updatingTable = true;
        try
        {
            foreach (var row in tableRowViews)
            {
                if (row.LineIndex != lineIndex || row.WordIndex >= line.Words.Count) continue;
                var word = line.Words[row.WordIndex];
                string start = LyricTiming.FormatTime(word.StartMs);
                string end = LyricTiming.FormatTime(word.EndMs);
                if (row.StartBox.Text != start) row.StartBox.Text = start;
                if (row.EndBox.Text != end) row.EndBox.Text = end;
                SetBadge(row.Badge, row.BadgeText, word.Source);
            }
        }
        finally { updatingTable = previous; }
    }

    private void RefreshAfterEdit(int lineIndex)
    {
        if (result is null) return;
        RenderLineList();
        if (activeLineIndex == lineIndex)
        {
            RenderChips();
            UpdateTransportUi();
            UpdateStanzaActions();
        }
        if (lyricsPane.Visibility == Visibility.Visible) RenderLyrics();
    }

    private static void SetBadge(Border badge, TextBlock label, TimingSource source)
    {
        bool original = source == TimingSource.Original;
        label.Text = original ? "original" : "interpoliert";
        label.Foreground = original ? Paper : Ink;
        badge.Background = original ? Ink : Selected;
    }

    private void BuildLyricsPane()
    {
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        lyricsPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new StackPanel { Spacing = 2 };
        head.Children.Add(new TextBlock { Text = "Deine Lyrics", FontSize = 20, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = "Fertige ELRC mit einem Zeitstempel pro Wort. Prüfe sie und kopiere sie oder speichere sie als Datei.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7,
        });
        lyricsPane.Children.Add(head);
        Grid.SetRow(statsPanel, 1);
        lyricsPane.Children.Add(statsPanel);
        ScrollViewer.SetVerticalScrollBarVisibility(review, ScrollBarVisibility.Auto);
        Grid.SetRow(review, 2);
        lyricsPane.Children.Add(review);
        applyButton.Click += (_, _) =>
        {
            if (!TryElrc(out var text)) return;
            currentLyrics = text;
            importFromPlayer.IsEnabled = true;
            LyricsApplied?.Invoke(text);
            status.Text = "ELRC im Player angewendet.";
        };
        copyButton.Click += (_, _) =>
        {
            if (!TryElrc(out var text)) return;
            try
            {
                var data = new DataPackage();
                data.SetText(text);
                Clipboard.SetContent(data);
                status.Text = "ELRC kopiert.";
            }
            catch (Exception error) { status.Text = $"Kopieren fehlgeschlagen: {error.Message}"; }
        };
        exportButton.Click += async (_, _) => await ExportElrc();
        var actions = new ChipPanel();
        actions.Children.Add(applyButton);
        actions.Children.Add(copyButton);
        actions.Children.Add(exportButton);
        Grid.SetRow(actions, 3);
        lyricsPane.Children.Add(actions);
    }

    private void RenderLyrics()
    {
        statsPanel.Children.Clear();
        string text = result is { Ok: true } && result.Lines.Count > 0 ? LyricTiming.ToElrc(result) : "";
        string shown = string.IsNullOrWhiteSpace(text) ? "" : text;
        if (review.Text != shown) review.Text = shown;
        bool has = shown.Length > 0;
        applyButton.IsEnabled = copyButton.IsEnabled = exportButton.IsEnabled = has;
        if (!has || result is null) return;
        LyricTiming.RecomputeStats(result);
        var stats = result.Stats;
        AddStatChip($"{stats.Lines} {(stats.Lines == 1 ? "Zeile" : "Zeilen")}", false);
        string unit = mode == TimingMode.Syllable
            ? (stats.Words == 1 ? "Silbe" : "Silben")
            : (stats.Words == 1 ? "Wort" : "Wörter");
        AddStatChip($"{stats.Words} {unit}", false);
        AddStatChip($"{stats.Interpolated} interpoliert", true);
        AddStatChip($"{stats.Original} original", false);
    }

    private void AddStatChip(string label, bool highlight)
    {
        statsPanel.Children.Add(new Border
        {
            CornerRadius = Radius, Padding = new Thickness(10, 4, 10, 4),
            Background = highlight ? Selected : Surface, BorderBrush = highlight ? Ink : LineBrush,
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = label, FontSize = 12, Foreground = Ink },
        });
    }

    private bool TryElrc(out string text)
    {
        text = "";
        if (result is null || !result.Ok || result.Lines.Count == 0)
        {
            status.Text = "Noch keine Lyrics zum Exportieren.";
            return false;
        }
        text = LyricTiming.ToElrc(result);
        if (string.IsNullOrWhiteSpace(text))
        {
            status.Text = "Noch keine Lyrics zum Exportieren.";
            return false;
        }
        return true;
    }

    private async Task ExportElrc()
    {
        if (exporting || !TryElrc(out var text)) return;
        exporting = true;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = songPath is null ? "lyrics" : Path.GetFileNameWithoutExtension(songPath),
            };
            picker.FileTypeChoices.Add("Enhanced LRC", [".elrc"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, ownerHandle);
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
            status.Text = $"Gespeichert als {file.Name}.";
        }
        catch (Exception exception) { if (!closed) status.Text = $"Export fehlgeschlagen: {exception.Message}"; }
        finally { exporting = false; }
    }

}
