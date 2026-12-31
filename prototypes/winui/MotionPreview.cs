using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Lilt.MotionPrototype;

public enum WordEffect { Zip, Shake, Pop }

public sealed class MotionPreview : ContentControl
{
    private readonly Canvas _stage = new()
    {
        Background = new SolidColorBrush(ColorHelper.FromArgb(255, 18, 19, 23)),
    };
    private readonly TextBlock[] _words = new TextBlock[3];
    private readonly CompositeTransform[] _transforms = new CompositeTransform[3];
    private double _seconds;

    public double Strength { get; set; } = 1;
    public double[] StartTimes { get; } = [0.35, 1.35, 2.35];
    public WordEffect[] Effects { get; } = [WordEffect.Zip, WordEffect.Shake, WordEffect.Pop];

    public MotionPreview()
    {
        Content = _stage;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        for (var index = 0; index < _words.Length; index++)
        {
            var transform = new CompositeTransform();
            var word = new TextBlock
            {
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(Colors.White),
                IsHitTestVisible = false,
                RenderTransform = transform,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _transforms[index] = transform;
            _words[index] = word;
            _stage.Children.Add(word);
        }

        _stage.SizeChanged += (_, args) =>
        {
            var size = args.NewSize;
            _stage.Clip = new RectangleGeometry
            {
                Rect = new Windows.Foundation.Rect(0, 0, size.Width, size.Height),
            };
            for (var index = 0; index < _words.Length; index++)
            {
                var word = _words[index];
                var x = index == 1 ? 0.40 : 0.16;
                var y = 0.09 + 0.29 * index;
                Canvas.SetLeft(word, size.Width * x);
                Canvas.SetTop(word, size.Height * y);
                word.MaxWidth = Math.Max(0, size.Width * (0.95 - x));
                word.FontSize = Math.Clamp(Math.Min(size.Width * 0.10, size.Height * 0.25), 16, 86);
            }
            Render(_seconds);
        };
        SetWords(["MOVE", "SHAKE", "BOOM"]);
    }

    public void SetWords(string[] words)
    {
        ArgumentNullException.ThrowIfNull(words);
        for (var index = 0; index < _words.Length; index++)
        {
            _words[index].Text = index < words.Length ? words[index] : string.Empty;
        }
    }

    public void Render(double seconds)
    {
        _seconds = seconds;
        var width = _stage.ActualWidth;
        var strength = Math.Clamp(Strength, 0, 2);

        for (var index = 0; index < _words.Length; index++)
        {
            var word = _words[index];
            var transform = _transforms[index];
            var elapsed = seconds - StartTimes[index];
            var progress = Math.Clamp(elapsed / 0.55, 0, 1);
            var tail = 1 - progress;
            var effect = Effects[index];
            word.Opacity = Math.Clamp(elapsed / 0.10, 0, 1);

            transform.TranslateX = effect switch
            {
                WordEffect.Zip => -width * 0.28 * tail * tail * strength,
                WordEffect.Shake => Math.Sin(progress * 35) * tail * 26 * strength,
                _ => 0,
            };
            transform.TranslateY = effect == WordEffect.Zip ? 50 * tail * tail * strength : 0;
            transform.Rotation = effect switch
            {
                WordEffect.Zip => (-10 - 26 * tail) * strength,
                WordEffect.Shake => (5 + Math.Cos(progress * 32) * tail * 12) * strength,
                _ => -3 * strength,
            };
            var pop = effect == WordEffect.Pop ? Math.Sin(progress * Math.PI) * tail * 0.9 * strength : 0;
            transform.ScaleX = transform.ScaleY = 1 + pop;
        }
    }
}
