using System.Numerics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace Lilt.MotionPrototype;

// Draw a record for files with no artwork. The reflection stays under the
// light while the printed label turns with the playback clock.
internal sealed class RecordArtwork : Grid
{
    private readonly Grid label = new() { Width = 96, Height = 96, CenterPoint = new Vector3(48, 48, 0) };

    internal RecordArtwork()
    {
        Width = Height = 266;
        IsHitTestVisible = false;
        var vinyl = new LinearGradientBrush { StartPoint = new(0.1, 0.8), EndPoint = new(0.9, 0.2) };
        foreach (var (offset, shade) in new (double, byte)[]
        {
            (0, 15), (0.32, 27), (0.43, 62), (0.53, 32), (0.62, 18), (0.9, 12), (1, 20),
        })
            vinyl.GradientStops.Add(new GradientStop { Offset = offset, Color = Color.FromArgb(255, shade, shade, shade) });
        Children.Add(new Ellipse { Fill = vinyl, Stroke = StudioTheme.Ink, StrokeThickness = 2 });
        for (int diameter = 256; diameter > 104; diameter -= 5)
        {
            Children.Add(new Ellipse
            {
                Width = diameter, Height = diameter, StrokeThickness = 1,
                Stroke = StudioTheme.Paper, Opacity = diameter % 35 == 11 ? 0.17 : 0.055,
            });
        }
        label.Children.Add(new Ellipse { Fill = StudioTheme.Paper });
        label.Children.Add(new TextBlock
        {
            Text = "LILT", CharacterSpacing = 70, FontSize = 17, FontWeight = FontWeights.Bold,
            Foreground = StudioTheme.Ink, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 13, 0, 0),
        });
        label.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = StudioTheme.Ink });
        label.Children.Add(new Ellipse
        {
            Width = 30, Height = 17, Stroke = StudioTheme.Ink, StrokeThickness = 2,
            Margin = new Thickness(-5, 47, 0, 0), Rotation = -18, CenterPoint = new Vector3(15, 8.5f, 0),
        });
        label.Children.Add(new Ellipse
        {
            Width = 12, Height = 12, Stroke = StudioTheme.Ink, StrokeThickness = 2,
            Margin = new Thickness(23, 55, 0, 0),
        });
        Children.Add(label);
    }

    internal void Render(double seconds) => label.Rotation = (float)(seconds % 12 * 30);
}
