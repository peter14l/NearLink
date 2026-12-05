using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using NearLink_Windows.Models;
using Windows.Graphics;

namespace NearLink_Windows;

public sealed partial class NotificationPopupWindow : Window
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
        if (item.AppIconImage is not null)
        {
            AppIconImg.Source = item.AppIconImage;
        }
        ReplyRow.Visibility = item.CanReply ? Visibility.Visible : Visibility.Collapsed;

        ConfigurePopupWindow(item.CanReply ? 175 : 128);
        Closed += (_, _) => _autoCloseCts.Cancel();
        _ = StartAutoCloseAsync(_autoCloseCts.Token);
    }

    private void ConfigurePopupWindow(int height)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }
        AppWindow.IsShownInSwitchers = false;

        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        int darkMode = 1;
        int cornerPref = 2; // DWMWCP_ROUND
        uint noBorder = 0xFFFFFFFE; // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(hwnd, 20, ref darkMode, sizeof(int));
        DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));
        DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(uint));

        int width = 370;
        var workArea = DisplayArea.Primary.WorkArea;
        int x = workArea.X + workArea.Width - width - 16;
        int y = workArea.Y + workArea.Height - height - 16;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref uint attrValue, int attrSize);

    private async Task StartAutoCloseAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(7000, ct);
            if (!_userInteracting)
            {
                DispatcherQueue.TryEnqueue(Close);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnReplyFocused(object sender, RoutedEventArgs e)
    {
        _userInteracting = true;
    }

    private async void OnSendReplyClicked(object sender, RoutedEventArgs e)
    {
        string text = ReplyBox.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(text))
        {
            await _onReply(_notificationId, text);
        }
        Close();
    }

    private async void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        await _onDismiss(_notificationId);
        Close();
    }
}
