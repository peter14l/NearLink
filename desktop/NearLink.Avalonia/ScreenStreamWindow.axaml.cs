using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NearLink.Avalonia.Services;

namespace NearLink.Avalonia;

public partial class ScreenStreamWindow : Window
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
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                byte[] bytes = Convert.FromBase64String(base64);
                using var ms = new MemoryStream(bytes);
                var old = ScreenImage.Source as IDisposable;
                ScreenImage.Source = new Bitmap(ms);
                old?.Dispose();
                WaitingText.IsVisible = false;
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

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _downPoint = e.GetPosition(ScreenImage);
        _downMs = Environment.TickCount64;
    }

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        double w = ScreenImage.Bounds.Width;
        double h = ScreenImage.Bounds.Height;
        if (w <= 0 || h <= 0) return;

        var up = e.GetPosition(ScreenImage);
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

    private async void OnBack(object? sender, RoutedEventArgs e) => await _server.SendScreenTouchAsync("back");
    private async void OnHome(object? sender, RoutedEventArgs e) => await _server.SendScreenTouchAsync("home");
    private async void OnRecents(object? sender, RoutedEventArgs e) => await _server.SendScreenTouchAsync("recents");
}
