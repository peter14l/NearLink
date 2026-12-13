using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using NearLink.Avalonia.Services;

namespace NearLink.Avalonia;

public partial class App : Application
{
    private SingleInstanceGuard? _instanceGuard;
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _instanceGuard = new SingleInstanceGuard();
            if (!_instanceGuard.TryAcquire())
            {
                desktop.Shutdown(0);
                return;
            }

            _mainWindow = new MainWindow();
            desktop.MainWindow = _mainWindow;

            _instanceGuard.ActivateRequested += () =>
                Dispatcher.UIThread.Post(ShowMainWindow);

            SetupTrayIcon(desktop);

            desktop.Exit += (_, _) =>
            {
                _trayIcon?.Dispose();
                _instanceGuard?.Dispose();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var openItem = new NativeMenuItem("Open NearLink");
            openItem.Click += (_, _) => ShowMainWindow();

            var quitItem = new NativeMenuItem("Quit NearLink");
            quitItem.Click += (_, _) =>
            {
                _mainWindow?.AllowClose();
                desktop.Shutdown(0);
            };

            var menu = new NativeMenu();
            menu.Items.Add(openItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(quitItem);

            using var iconStream = AssetLoader.Open(new Uri("avares://NearLink/app_icon.png"));
            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "NearLink",
                Menu = menu,
                IsVisible = true,
            };
            _trayIcon.Clicked += (_, _) => ShowMainWindow();
        }
        catch
        {
            // Some minimal Linux sessions lack a StatusNotifierItem host.
        }
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
    }
}
