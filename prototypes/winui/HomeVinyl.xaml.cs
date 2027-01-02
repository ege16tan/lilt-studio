using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI.ViewManagement;

namespace Lilt.MotionPrototype;

public sealed partial class HomeVinyl : UserControl
{
    private readonly UISettings settings = new();
    private AnimationController? rotation;
    private Task<WriteableBitmap>? fullSurface;
    private Task<WriteableBitmap>? smallSurface;
    private bool visible;
    private bool active;

    public HomeVinyl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, e) =>
        {
            if (IsLoaded && (e.PreviousSize.Width < 480) != (e.NewSize.Width < 480))
                UpdateSurface();
        };
        Unloaded += (_, _) =>
        {
            settings.AnimationsEnabledChanged -= MotionChanged;
            rotation?.Pause();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        settings.AnimationsEnabledChanged += MotionChanged;
        UpdateRotation();
        PlayerMotion.Enter(this, -55, 0, 590);
        UpdateSurface();
    }

    private async void UpdateSurface()
    {
        try
        {
            bool small = ActualWidth < 480;
            var image = await (small
                ? smallSurface ??= MakeSurface(512)
                : fullSurface ??= MakeSurface(1280));
            if (IsLoaded && small == (ActualWidth < 480)) SurfaceImage.ImageSource = image;
        }
        catch (Exception error)
        {
            // The solid disc underneath remains usable without the texture.
            System.Diagnostics.Debug.WriteLine(error.Message);
        }
    }

    private static async Task<WriteableBitmap> MakeSurface(int size)
    {
        var pixels = await Task.Run(() => DrawGrooves(size));
        var bitmap = new WriteableBitmap(size, size);
        using (var buffer = bitmap.PixelBuffer.AsStream())
            buffer.Write(pixels);
        bitmap.Invalidate();
        return bitmap;
    }

    internal void SetPlayback(bool homeVisible, bool windowActive)
    {
        visible = homeVisible;
        active = windowActive;
        UpdateRotation();
    }

    private void MotionChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) =>
        DispatcherQueue.TryEnqueue(UpdateRotation);

    private void UpdateRotation()
    {
        if (!IsLoaded || !HomeLayout.ShouldSpin(settings.AnimationsEnabled, visible, active))
        {
            rotation?.Pause();
            return;
        }
        if (rotation is not null)
        {
            rotation.Resume();
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(Print);
        visual.CenterPoint = new Vector3(320, 320, 0);
        var spin = visual.Compositor.CreateScalarKeyFrameAnimation();
        spin.Duration = TimeSpan.FromSeconds(24);
        spin.IterationBehavior = AnimationIterationBehavior.Forever;
        spin.InsertKeyFrame(0, 0);
        spin.InsertKeyFrame(1, MathF.Tau, visual.Compositor.CreateLinearEasingFunction());
        visual.StartAnimation(nameof(Visual.RotationAngle), spin);
        rotation = visual.TryGetAnimationController(nameof(Visual.RotationAngle));
    }

    // The compact version uses wider grooves to avoid moiré when downscaled.
    private static byte[] DrawGrooves(int size)
    {
        var data = new byte[size * size * 4];
        var grain = new Random(17);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            double dx = x + 0.5 - size / 2, dy = y + 0.5 - size / 2;
            double r = Math.Sqrt(dx * dx + dy * dy);
            if (r > size / 2 || r < size * 0.16) continue;

            double radius = r * 640 / size;
            double axis = (0.78 * dx + 0.626 * dy) / r;
            double beam = 1 / (1 + 34 * axis * axis);
            double opposite = 1 / (1 + 85 * (1 - axis * axis));
            double light = 52 * beam + 21 * opposite;
            double shade = 14 + light;
            if (radius is > 125 and < 312)
            {
                double phase = radius * (size < 640 ? 0.91 : 2.85) + 1.4 * Math.Sin(radius * 0.15);
                double groove = size < 640 ? 0.52 * Math.Sin(phase)
                    : Math.Sin(phase) + 0.26 * Math.Sin(phase * 2.1);
                shade += (4 + light * 0.26) * groove + grain.NextDouble() * 5;
                foreach (int band in TrackBreaks)
                {
                    if (Math.Abs(radius - band) < 1.8) shade *= 0.54;
                    if (Math.Abs(radius - band - 2) < 0.48) shade += 28;
                }
            }
            else if (radius is > 314 and < 316 or > 121 and < 122) shade += 37;
            else shade *= 0.68;
            int i = 4 * (y * size + x);
            data[i] = data[i + 1] = data[i + 2] = (byte)Math.Clamp(shade, 0, 255);
            data[i + 3] = 255;
        }
        return data;
    }

    private static readonly int[] TrackBreaks = [142, 183, 225, 258, 298];
}
