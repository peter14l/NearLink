using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NearLink.Avalonia.Models;

namespace NearLink.Avalonia;

public partial class NotificationPopupWindow : Window
{
    private readonly string _notificationId;
    private readonly Func<string, string, Task> _onReply;
    private readonly Func<string, Task> _onDismiss;
    private readonly CancellationTokenSource _autoCloseCts = new();
    private bool _userInteracting;

    public NotificationPopupWindow(
        NotificationItem item,
        Func<string, string, Task> onReply,
        Func<string, Task> onDismiss)
    {
        InitializeComponent();
        _notificationId = item.Id;
        _onReply = onReply;
        _onDismiss = onDismiss;

        AppInitialText.Text = item.AppInitial;
        AppNameText.Text = item.AppName;
        TitleText.Text = item.Title;
        BodyText.Text = item.Text;
        if (item.AppIconBitmap is not null)
        {
            AppIconImg.Source = item.AppIconBitmap;
            AppInitialBadge.IsVisible = false;
        }
        ReplyRow.IsVisible = item.CanReply;

        Opened += (_, _) => PositionBottomRight();
        Closed += (_, _) => _autoCloseCts.Cancel();
        _ = StartAutoCloseAsync(_autoCloseCts.Token);
    }

    private void PositionBottomRight()
    {
        var screen = Screens.Primary;
        if (screen is null) return;
        var wa = screen.WorkingArea;
        int w = (int)(Width * screen.Scaling);
        int h = (int)(Bounds.Height * screen.Scaling);
        if (h <= 0) h = 150;
        Position = new PixelPoint(wa.Right - w - 16, wa.Bottom - h - 16);
    }

    private async Task StartAutoCloseAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(7000, ct);
            if (!_userInteracting)
            {
                Dispatcher.UIThread.Post(Close);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnReplyFocused(object? sender, GotFocusEventArgs e) => _userInteracting = true;

    private async void OnSendReplyClicked(object? sender, RoutedEventArgs e)
    {
        string text = ReplyBox.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(text))
        {
            await _onReply(_notificationId, text);
        }
        Close();
    }

    private async void OnCloseClicked(object? sender, RoutedEventArgs e)
    {
        await _onDismiss(_notificationId);
        Close();
    }
}
