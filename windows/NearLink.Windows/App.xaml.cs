using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace NearLink_Windows;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private Window? _window;
    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _showWindowEvent;

    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(true, "Local\\NearLink_SingleInstance_Mutex", out bool createdNew);
        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\NearLink_ShowWindow_Event");

        if (!createdNew)
        {
            _showWindowEvent.Set();
            Exit();
            return;
        }

        bool startMinimized = Environment.GetCommandLineArgs().Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        var mainWin = new MainWindow(_showWindowEvent);
        _window = mainWin;
        if (startMinimized)
        {
            mainWin.AppWindow.Hide();
        }
        else
        {
            mainWin.Activate();
        }
    }
}
