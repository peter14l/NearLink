using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using NearLink_Windows.Services;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage.Streams;

namespace NearLink_Windows;

public sealed partial class ScreenStreamWindow : Window
{
    private readonly NearLinkServer _server;
    private Point _downPoint;
    private long _downMs;
    private bool _decoding;

    public ScreenStreamWindow(NearLinkServer server, string title)
    {
        InitializeComponent();
        _server = server;
        Title = title;
        AppWindow.Resize(new SizeInt32(410, 840));
        AppWindow.SetIcon("Assets/AppIcon.ico");

        _server.ScreenFrameReceived += OnFrameReceived;
        Closed += async (_, _) =>
        {
            _server.ScreenFrameReceived -= OnFrameReceived;
            await _server.StopScreenStreamAsync();
        };
    }

    private void OnFrameReceived(string base64)
    {
        if (_decoding) return;
        _decoding = true;
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                byte[] bytes = Convert.FromBase64String(base64);
                var bmp = new BitmapImage();
                using var ras = new InMemoryRandomAccessStream();
                await ras.WriteAsync(bytes.AsBuffer());
                ras.Seek(0);
                await bmp.SetSourceAsync(ras);
                ScreenImage.Source = bmp;
                WaitingText.Visibility = Visibility.Collapsed;
            }
            catch
            {
            }
            finally
            {
                _decoding = false;
            }
        });
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _downPoint = e.GetCurrentPoint(ScreenImage).Position;
        _downMs = Environment.TickCount64;
    }

    private async void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        double w = ScreenImage.ActualWidth;
        double h = ScreenImage.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var up = e.GetCurrentPoint(ScreenImage).Position;
        double x1 = Math.Clamp(_downPoint.X / w, 0, 1);
        double y1 = Math.Clamp(_downPoint.Y / h, 0, 1);
        double x2 = Math.Clamp(up.X / w, 0, 1);
        double y2 = Math.Clamp(up.Y / h, 0, 1);

        double dx = up.X - _downPoint.X;
        double dy = up.Y - _downPoint.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 14)
        {
            await _server.SendScreenTouchAsync("tap", x1, y1);
        }
        else
        {
            long dur = Math.Clamp(Environment.TickCount64 - _downMs, 80, 1000);
            await _server.SendScreenTouchAsync("swipe", x1, y1, x2, y2, dur);
        }
    }

    private async void OnBack(object sender, RoutedEventArgs e) => await _server.SendScreenTouchAsync("back");
    private async void OnHome(object sender, RoutedEventArgs e) => await _server.SendScreenTouchAsync("home");
    private async void OnRecents(object sender, RoutedEventArgs e) => await _server.SendScreenTouchAsync("recents");
}
