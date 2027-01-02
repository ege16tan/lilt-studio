using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Lilt.MotionPrototype;

internal sealed class LyricRow
{
    private sealed class WordView(LyricWord word, TextBlock block)
    {
        internal readonly LyricWord Word = word;
        internal readonly TextBlock Block = block;
        internal WordPose Pose;
    }

    private readonly List<WordView> words = [];
    private static readonly SolidColorBrush Pending = new(Windows.UI.Color.FromArgb(255, 112, 112, 112));
    private readonly double? nextLine;
    private readonly WordWrapPanel panel = new();
    private LinearGradientBrush? ink;
    internal Border Element { get; }

    internal LyricRow(LyricLine line, double? nextLine, FontFamily font)
    {
        bool timed = line.Start.HasValue;
        this.nextLine = nextLine;
        Element = new Border { Child = panel, Padding = new Thickness(6, 8, 6, 8) };
        var playbackWords = LyricMotion.PlaybackWords(line, nextLine);
        for (int i = 0; i < playbackWords.Count; i++)
        {
            var word = playbackWords[i];
            if (string.IsNullOrWhiteSpace(word.Text)) continue;
            // TextBlock excludes trailing spaces from DesiredSize. Preserve the
            // separator explicitly, without inserting gaps inside timed syllables.
            bool gap = i + 1 < playbackWords.Count && (char.IsWhiteSpace(word.Text[^1]) ||
                playbackWords[i + 1].Text is [var first, ..] && char.IsWhiteSpace(first));
            var block = new TextBlock
            {
                Text = word.Text.Trim(), FontFamily = font, FontSize = 27,
                Margin = new Thickness(0, 0, gap ? 7 : 0, 0),
                FontWeight = timed ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, Foreground = StudioTheme.Muted,
            };
            words.Add(new WordView(word, block));
            panel.Children.Add(block);
        }
        // A smaller resting scale leaves room for emphasis without reflowing lines.
        if (timed)
        {
            panel.SizeChanged += (_, e) => panel.CenterPoint = new Vector3(0, (float)e.NewSize.Height / 2, 0);
            SetActive(false, false);
        }
    }

    internal void SetFont(FontFamily font)
    {
        foreach (var view in words) view.Block.FontFamily = font;
    }

    internal void SetActive(bool active, bool animate)
    {
        panel.ScaleTransition = animate ? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(320) } : null;
        panel.OpacityTransition = animate ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(210) } : null;
        panel.Scale = active ? Vector3.One : new Vector3(0.84f, 0.84f, 1);
        panel.Opacity = active ? 1 : 0.84;
        foreach (var view in words)
        {
            view.Pose = default;
            view.Block.Translation = Vector3.Zero;
            view.Block.Foreground = active ? Pending : StudioTheme.Muted;
        }
    }

    internal void Render(double seconds, bool animate)
    {
        foreach (var view in words)
        {
            var pose = LyricMotion.Sample(view.Word, nextLine, seconds, animate);
            if (pose == view.Pose) continue;
            view.Block.Translation = new Vector3(0, -(float)pose.Lift, 0);
            if (pose.Fill is 0 or 1)
            {
                view.Block.Foreground = pose.Fill == 1 ? StudioTheme.Ink : Pending;
            }
            else
            {
                // ELRC intervals end at the next word. Only one brush per row is needed.
                ink ??= new LinearGradientBrush
                {
                    StartPoint = new(0, 0), EndPoint = new(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = StudioTheme.Ink.Color },
                        new GradientStop { Color = Pending.Color },
                    },
                };
                // Keep the soft leading edge roughly one stroke wide on long and short words.
                double feather = Math.Min(0.10, 3 / Math.Max(1, view.Block.ActualWidth));
                ink.GradientStops[0].Offset = Math.Max(0, pose.Fill - feather);
                ink.GradientStops[1].Offset = Math.Min(1, pose.Fill + feather);
                if (view.Pose.Fill is 0 or 1) view.Block.Foreground = ink;
            }
            view.Pose = pose;
        }
    }
}
