using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using NearLink_Windows.Services;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace NearLink_Windows;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    public static nint Hwnd { get; private set; }
    public static bool IsWindowVisible { get; private set; } = true;

    private readonly TrayIconService _tray;
    private bool _allowExit;

    public MainWindow(EventWaitHandle? showWindowEvent = null)
    {
        InitializeComponent();
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        if (showWindowEvent is not null)
        {
            _ = Task.Run(() =>
            {
                while (showWindowEvent.WaitOne())
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        IsWindowVisible = true;
                        AppWindow.Show();
                        Activate();
                    });
                }
            });
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        _tray = new TrayIconService(iconPath, "NearLink");
        _tray.OpenRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            IsWindowVisible = true;
            AppWindow.Show();
            Activate();
        });
        _tray.ExitRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            _allowExit = true;
            try { AppNotificationManager.Default.Unregister(); } catch { }
            _tray.Dispose();
            Application.Current.Exit();
        });

        AppWindow.Closing += (_, e) =>
        {
            if (!_allowExit)
            {
                e.Cancel = true;
                IsWindowVisible = false;
                AppWindow.Hide();
            }
        };

        Activated += (_, args) =>
        {
            IsWindowVisible = args.WindowActivationState != WindowActivationState.Deactivated && AppWindow.IsVisible;
        };

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));
    }
}
