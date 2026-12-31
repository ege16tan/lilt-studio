using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;

namespace Lilt.MotionPrototype;

internal sealed class AnimationStudioWindow : Window
{
    private readonly MediaPlayer player;
    private readonly List<LyricLine> lines;
    private readonly MotionTemplateEditor editor;
    private readonly TextBlock stage = new()
    {
        FontSize = 36, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center,
        RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
    };
    private readonly StackPanel wordStage = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Spacing = 6,
    };
    private readonly List<TextBlock> words = [];
    private readonly CompositeTransform lineTransform = new();
    private readonly Dictionary<(int Line, int Word), (int Effect, MotionTemplate? Template)> effects = new();
    private readonly ComboBox linePicker = new() { Header = "Zeile" };
    private readonly ComboBox wordPicker = new() { Header = "Ziel" };
    private readonly ComboBox effectPicker = new()
    {
        Header = "Effekt", ItemsSource = new[] { "Seitlich einspringen", "Wackeln", "Aufpoppen", "Eigene Vorlage", "Keiner" },
        SelectedIndex = 0,
    };
    private readonly Slider seek = new() { StepFrequency = 0.01 };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private int renderedLine = -2;
    private bool updating;

    public AnimationStudioWindow(string lyrics, MediaPlayer player)
    {
        this.player = player;
        lines = LyricTimeline.Parse(lyrics).Where(line => line.Start.HasValue && line.Words.Count > 0).ToList();
        editor = new MotionTemplateEditor(this);
        Title = "LILT · Animation";
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 12 };
        Content = new ScrollViewer { Content = root };
        var canvas = new Grid { Height = 210, Background = new SolidColorBrush(Colors.Black) };
        stage.RenderTransform = lineTransform;
        canvas.Children.Add(stage);
        canvas.Children.Add(new ScrollViewer
        {
            Content = wordStage, VerticalScrollMode = ScrollMode.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        root.Children.Add(canvas);
        root.Children.Add(seek);
        seek.ValueChanged += (_, e) =>
        {
            if (!updating && player.PlaybackSession.CanSeek)
            {
                player.PlaybackSession.Position = TimeSpan.FromSeconds(e.NewValue);
                Render(e.NewValue);
            }
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        root.Children.Add(actions);
        var play = new Button { Content = "Abspielen / Pause" };
        play.Click += (_, _) =>
        {
            if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) player.Pause();
            else player.Play();
        };
        actions.Children.Add(play);
        actions.Children.Add(linePicker);
        actions.Children.Add(wordPicker);
        actions.Children.Add(effectPicker);
        var apply = new Button { Content = "Effekt anwenden" };
        actions.Children.Add(apply);
        apply.Click += (_, _) =>
        {
            if (linePicker.SelectedIndex < 0 || wordPicker.SelectedIndex < 0 || effectPicker.SelectedIndex < 0) return;
            effects[(linePicker.SelectedIndex, wordPicker.SelectedIndex - 1)] =
                (effectPicker.SelectedIndex, effectPicker.SelectedIndex == 3 ? editor.CurrentTemplate : null);
            Render(player.PlaybackSession.Position.TotalSeconds);
        };
        linePicker.ItemsSource = lines.Select((line, i) => $"Zeile {i + 1}").ToArray();
        linePicker.SelectionChanged += (_, _) =>
        {
            if (linePicker.SelectedIndex < 0) return;
            var line = lines[linePicker.SelectedIndex];
            wordPicker.ItemsSource = new[] { "Ganze Zeile" }.Concat(line.Words.Select(word => word.Text.Trim())).ToArray();
            wordPicker.SelectedIndex = 0;
            if (player.PlaybackSession.CanSeek && line.Start is double start)
                player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, start));
        };
        root.Children.Add(new Expander { Header = "Eigene Vorlage", Content = editor, IsExpanded = false });
        timer.Tick += (_, _) =>
        {
            updating = true;
            seek.Maximum = Math.Max(1, player.PlaybackSession.NaturalDuration.TotalSeconds);
            seek.Value = player.PlaybackSession.Position.TotalSeconds;
            updating = false;
            Render(seek.Value);
        };
        if (lines.Count > 0) linePicker.SelectedIndex = 0;
        Closed += (_, _) => { timer.Stop(); player.Pause(); };
        timer.Start();
    }

    private void Render(double seconds)
    {
        int lineIndex = lines.FindLastIndex(line => line.Start <= seconds);
        if (renderedLine != lineIndex)
        {
            renderedLine = lineIndex;
            stage.Text = lineIndex < 0 ? "" : string.Concat(lines[lineIndex].Words.Select(word => word.Text));
            wordStage.Children.Clear();
            words.Clear();
            if (lineIndex >= 0)
                foreach (var word in lines[lineIndex].Words)
                {
                    var block = new TextBlock
                    {
                        Text = word.Text, FontSize = 30, Foreground = stage.Foreground,
                        RenderTransform = new CompositeTransform(),
                        RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                    };
                    words.Add(block);
                    wordStage.Children.Add(block);
                }
        }
        if (lineIndex < 0) return;
        var line = lines[lineIndex];
        var hasWordEffects = Enumerable.Range(0, words.Count).Any(index => effects.ContainsKey((lineIndex, index)));
        stage.Visibility = hasWordEffects ? Visibility.Collapsed : Visibility.Visible;
        wordStage.Visibility = hasWordEffects ? Visibility.Visible : Visibility.Collapsed;
        double lineTime = seconds - line.Start!.Value;
        var lineEffect = effects.GetValueOrDefault((lineIndex, -1), (0, null));
        ApplyPose(lineTransform, lineEffect, lineTime);
        for (int i = 0; i < words.Count; i++)
        {
            double elapsed = seconds - (line.Words[i].Start ?? line.Start.Value);
            words[i].Opacity = elapsed >= 0 ? 1 : 0;
            ApplyPose((CompositeTransform)words[i].RenderTransform,
                effects.GetValueOrDefault((lineIndex, i), lineEffect), elapsed);
        }
    }

    private static void ApplyPose(CompositeTransform transform, (int Effect, MotionTemplate? Template) assignment, double seconds)
    {
        int effect = assignment.Effect;
        double progress = Math.Clamp(seconds / 0.55, 0, 1);
        double tail = 1 - progress;
        var custom = assignment.Template?.Sample(Math.Max(0, seconds)) ?? new MotionPose(0, 0, 0, 1);
        transform.TranslateX = effect switch { 0 => -105 * tail * tail, 1 => Math.Sin(progress * 35) * tail * 20, 3 => custom.X, _ => 0 };
        transform.TranslateY = effect switch { 0 => 26 * tail, 3 => custom.Y, _ => 0 };
        transform.Rotation = effect switch { 0 => -25 * tail, 1 => Math.Cos(progress * 32) * tail * 10, 3 => custom.Angle, _ => 0 };
        transform.ScaleX = transform.ScaleY = effect switch { 2 => 1 + Math.Sin(progress * Math.PI) * tail, 3 => custom.Scale, _ => 1 };
    }
}
