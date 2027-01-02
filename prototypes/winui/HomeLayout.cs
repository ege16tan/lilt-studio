using System;

namespace Lilt.MotionPrototype;

internal readonly record struct HomeLayout(
    double Sidebar, bool Stacked, double ArtWidth, double Diameter, double DiscLeft)
{
    internal static HomeLayout For(double width, double height)
    {
        double sidebar = width >= 980 ? Math.Clamp(Math.Round(width * 0.26), 292, 390) : 0;
        double main = width - sidebar;
        if (main < 680)
        {
            double size = Math.Min(main * 0.58, Math.Clamp(height * 0.29, 128, 246));
            return new(0, true, main, size, (main - size) / 2);
        }

        double slot = Math.Min(main * 0.45, main - 360);
        // Crop only the left edge. The white label takes up the middle third.
        double diameter = Math.Min(slot * 1.42, Math.Clamp(height * 0.88, 300, 1280));
        double extra = slot - diameter;
        return new(sidebar, false, slot, diameter, extra < 0 ? extra : extra / 2);
    }

    // At very small heights the whole page scrolls. Leave room inside the
    // sidebar for its heading and at least one selectable row.
    internal static double HistoryHeight(double sidebar, double height) =>
        sidebar > 0 ? Math.Max(360, height) : double.NaN;

    internal static bool ShouldSpin(bool animationsEnabled, bool homeVisible, bool windowActive) =>
        animationsEnabled && homeVisible && windowActive;
}
