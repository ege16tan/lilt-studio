using Microsoft.UI.Xaml;

namespace Lilt.MotionPrototype;

public partial class App : Application
{
    private Window? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new PlayerWindow();
        window.Activate();
    }
}
