using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Lilt.MotionPrototype;

internal static class StudioTheme
{
    private static SolidColorBrush Gray(byte value) =>
        new(Windows.UI.Color.FromArgb(255, value, value, value));

    internal static readonly SolidColorBrush Paper = Gray(255);
    internal static readonly SolidColorBrush Surface = Gray(247);
    internal static readonly SolidColorBrush Selected = Gray(233);
    internal static readonly SolidColorBrush LineBrush = Gray(213);
    internal static readonly SolidColorBrush Muted = Gray(88);
    internal static readonly SolidColorBrush Ink = Gray(24);
    private static readonly SolidColorBrush Hover = Gray(48);
    internal static readonly CornerRadius Radius = new(8);

    internal static void Apply(FrameworkElement view)
    {
        view.RequestedTheme = ElementTheme.Light;
        var resources = view.Resources;
        resources["ControlCornerRadius"] = Radius;
        resources["ButtonForegroundDisabled"] = Muted;
        resources["ButtonBackgroundDisabled"] = Selected;
        resources["ToggleButtonForegroundDisabled"] = Muted;
        resources["TextControlForegroundDisabled"] = Muted;
        resources["ComboBoxForegroundDisabled"] = Muted;
        resources["TextControlBorderBrushFocused"] = Ink;
        resources["TextControlSelectionHighlightColor"] = Ink;
        resources["ComboBoxItemPillFillBrush"] = Ink;
        resources["AccentFillColorDefaultBrush"] = Ink;
        resources["AccentFillColorSecondaryBrush"] = Hover;
        resources["AccentFillColorTertiaryBrush"] = Muted;
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            resources["ToggleButtonBackgroundChecked" + state] = Ink;
            resources["ToggleButtonBorderBrushChecked" + state] = Ink;
            resources["ToggleButtonForegroundChecked" + state] = Paper;
            resources["CheckBoxCheckBackgroundFillChecked" + state] = Ink;
            resources["CheckBoxCheckBackgroundStrokeChecked" + state] = Ink;
            resources["CheckBoxCheckGlyphForegroundChecked" + state] = Paper;
            resources["SliderTrackValueFill" + state] = Ink;
            resources["SliderThumbBackground" + state] = Ink;
        }
    }

    internal static void Primary(ButtonBase button)
    {
        button.Background = Ink;
        button.Foreground = Paper;
        button.BorderBrush = Ink;
        button.CornerRadius = Radius;
        button.Resources["ButtonBackgroundPointerOver"] = Hover;
        button.Resources["ButtonForegroundPointerOver"] = Paper;
        button.Resources["ButtonBackgroundPressed"] = Muted;
        button.Resources["ButtonForegroundPressed"] = Paper;
    }
}
