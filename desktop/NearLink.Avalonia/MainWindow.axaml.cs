using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NearLink.Avalonia.Models;
using NearLink.Avalonia.Services;

namespace NearLink.Avalonia;

public partial class MainWindow : Window
{
    private readonly NearLinkServer _server = new();
    private readonly List<NotificationItem> _allNotifications = new();
    private readonly ObservableCollection<NotificationItem> _visibleNotifications = new();
    private readonly ObservableCollection<SmsMessageItem> _smsMessages = new();
    private readonly ObservableCollection<CallEventModel> _callHistory = new();
    private readonly ObservableCollection<PhotoItem> _photos = new();
    private readonly ObservableCollection<FileTransferItem> _files = new();
    private readonly List<AndroidAppItem> _allApps = new();
    private readonly ObservableCollection<AndroidAppItem> _visibleApps = new();
    private readonly Dictionary<string, Bitmap> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    private string _currentRingerMode = "normal";
    private bool _suppressDndEvent;
    private double _photoTileWidth = 165;
    private double _photoThumbHeight = 120;
    private int _photoLimit = 120;

    public MainWindow()
    {
        InitializeComponent();
        NotificationsList.ItemsSource = _visibleNotifications;
        SmsList.ItemsSource = _smsMessages;
        CallHistoryList.ItemsSource = _callHistory;
        PhotosGrid.ItemsSource = _photos;
        FilesList.ItemsSource = _files;
        AppsList.ItemsSource = _visibleApps;

        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        PinText.Text = _server.PairingPin;
        EndpointInfoText.Text = $"{NearLinkServer.GetLocalIpAddress()}:{NearLinkPorts.ControlTcpPort}";
        DownloadsPathText.Text = $"Saved to {_server.DownloadsFolder}";

        _server.StatusChanged += status => Dispatcher.UIThread.Post(() => ApplyStatus(status));
        _server.NotificationPosted += item => Dispatcher.UIThread.Post(() => AddOrUpdateNotification(item));
        _server.NotificationRemoved += id => Dispatcher.UIThread.Post(() => RemoveNotification(id));
        _server.ClipboardReceived += text => Dispatcher.UIThread.Post(() => SetDesktopClipboardAsync(text));
        _server.FileReceived += item => Dispatcher.UIThread.Post(() => _files.Insert(0, item));
        _server.PhotosReceived += items => Dispatcher.UIThread.Post(() => LoadPhotos(items));
        _server.PhotoSaved += (name, path) => Dispatcher.UIThread.Post(() => StatusLogText.Text = $"Saved photo {name} -> {path}");
        _server.SmsThreadsReceived += items => Dispatcher.UIThread.Post(() => LoadSms(items));
        _server.CallLogReceived += calls => Dispatcher.UIThread.Post(() => LoadCallLog(calls));
        _server.CallEventReceived += ev => Dispatcher.UIThread.Post(() => HandleCallEvent(ev));
        _server.AppsReceived += apps => Dispatcher.UIThread.Post(() => LoadApps(apps));
        _server.WallpaperReceived += b64 => Dispatcher.UIThread.Post(() => LoadWallpaper(b64));
        _server.TransferProgress += (name, dir, pct) => Dispatcher.UIThread.Post(() => UpdateTransferCard(name, dir, pct));
        _server.LogMessage += msg => Dispatcher.UIThread.Post(() => StatusLogText.Text = msg);

        _server.Start();
        UpdateRingerHighlight();
        RefreshNotificationFilter();
    }

    private void OnClosed(object? sender, EventArgs e) => _server.Dispose();

    private void ApplyStatus(DeviceStatusModel status)
    {
        DeviceNameText.Text = string.IsNullOrWhiteSpace(status.DeviceName)
            ? (status.IsConnected ? "Android Phone" : "Waiting for phone...")
            : status.DeviceName;
        ConnectionBadgeText.Text = status.IsConnected ? "Connected" : "Disconnected";
        StatusDot.Fill = new SolidColorBrush(
            status.IsConnected ? Color.FromRgb(34, 197, 94) : Color.FromRgb(245, 158, 11)
        );

        if (!status.IsConnected)
        {
            BatteryText.Text = "--";
            return;
        }

        string charge = status.IsCharging ? "+" : string.Empty;
        BatteryText.Text = $"{status.BatteryPercent}%{charge}";
        _currentRingerMode = status.RingerMode;
        UpdateRingerHighlight();

        _suppressDndEvent = true;
        BtnDnd.IsChecked = status.DndEnabled;
        _suppressDndEvent = false;
    }

    private void UpdateRingerHighlight()
    {
        var activeBg = new SolidColorBrush(Color.FromRgb(79, 140, 255));
        var normalBg = new SolidColorBrush(Color.FromRgb(35, 42, 56));
        BtnRingerNormal.Background = _currentRingerMode == "normal" ? activeBg : normalBg;
        BtnRingerVibrate.Background = _currentRingerMode == "vibrate" ? activeBg : normalBg;
        BtnRingerSilent.Background = _currentRingerMode == "silent" ? activeBg : normalBg;
    }

    private void AddOrUpdateNotification(NotificationItem item)
    {
        if (!string.IsNullOrEmpty(item.PackageName) && _iconCache.TryGetValue(item.PackageName, out var cached))
        {
            item.AppIconBitmap = cached;
        }
        else if (!string.IsNullOrEmpty(item.AppIconBase64))
        {
            var bmp = DecodeBitmap(item.AppIconBase64);
            if (bmp is not null)
            {
                item.AppIconBitmap = bmp;
                if (!string.IsNullOrEmpty(item.PackageName))
                {
                    _iconCache[item.PackageName] = bmp;
                }
            }
        }

        _allNotifications.RemoveAll(n => n.Id == item.Id);
        _allNotifications.Insert(0, item);
        if (_allNotifications.Count > 100)
        {
            _allNotifications.RemoveRange(100, _allNotifications.Count - 100);
        }
        RefreshNotificationFilter();

        if (!IsActive)
        {
            var popup = new NotificationPopupWindow(
                item,
                _server.SendNotificationReplyAsync,
                id =>
                {
                    RemoveNotification(id);
                    return _server.SendNotificationDismissAsync(id);
                });
            popup.Show();
        }
    }

    private void LoadWallpaper(string base64Data)
    {
        var bmp = DecodeBitmap(base64Data);
        if (bmp is not null)
        {
            PhoneWallpaperImage.Source = bmp;
        }
    }

    private static Bitmap? DecodeBitmap(string base64Data)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(base64Data);
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }

    private void RemoveNotification(string id)
    {
        _allNotifications.RemoveAll(n => n.Id == id);
        RefreshNotificationFilter();
    }

    private void RefreshNotificationFilter()
    {
        string query = SearchBox?.Text?.Trim() ?? string.Empty;
        _visibleNotifications.Clear();
        foreach (var n in _allNotifications)
        {
            if (string.IsNullOrEmpty(query) ||
                n.AppName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                n.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                n.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _visibleNotifications.Add(n);
            }
        }

        NotifCountText.Text = _allNotifications.Count.ToString();
        bool hasItems = _visibleNotifications.Count > 0;
        NotificationsList.IsVisible = hasItems;
        EmptyStatePanel.IsVisible = !hasItems;
    }

    private void OnSearchChanged(object? sender, TextChangedEventArgs e) => RefreshNotificationFilter();

    private async void OnNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (NotificationsView is null || MessagesView is null || CallsView is null ||
            PhotosView is null || FilesView is null || AppsView is null)
        {
            return;
        }
        if (NavList.SelectedItem is not ListBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        NotificationsView.IsVisible = tag == "notifications";
        MessagesView.IsVisible = tag == "messages";
        CallsView.IsVisible = tag == "calls";
        PhotosView.IsVisible = tag == "photos";
        FilesView.IsVisible = tag == "files";
        AppsView.IsVisible = tag == "apps";

        if (tag == "messages" && _smsMessages.Count == 0)
        {
            await _server.RequestSmsThreadsAsync();
        }
        else if (tag == "calls" && _callHistory.Count == 0)
        {
            await _server.RequestCallLogAsync();
        }
        else if (tag == "photos" && _photos.Count == 0)
        {
            await _server.RequestPhotosAsync(_photoLimit);
        }
        else if (tag == "apps" && _allApps.Count == 0)
        {
            await _server.RequestAppsAsync();
        }
    }

    private async void SetDesktopClipboardAsync(string text)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
            StatusLogText.Text = $"Clipboard synced from phone ({text.Length} chars)";
        }
    }

    private async void OnCopyPin(object? sender, RoutedEventArgs e)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(_server.PairingPin);
            StatusLogText.Text = $"Copied PIN {_server.PairingPin}";
        }
    }

    private async void OnSetRingerNormal(object? sender, RoutedEventArgs e)
    {
        _currentRingerMode = "normal";
        UpdateRingerHighlight();
        await _server.SendSetModeAsync("normal", BtnDnd.IsChecked == true);
    }

    private async void OnSetRingerVibrate(object? sender, RoutedEventArgs e)
    {
        _currentRingerMode = "vibrate";
        UpdateRingerHighlight();
        await _server.SendSetModeAsync("vibrate", BtnDnd.IsChecked == true);
    }

    private async void OnSetRingerSilent(object? sender, RoutedEventArgs e)
    {
        _currentRingerMode = "silent";
        UpdateRingerHighlight();
        await _server.SendSetModeAsync("silent", BtnDnd.IsChecked == true);
    }

    private async void OnDndClicked(object? sender, RoutedEventArgs e)
    {
        if (_suppressDndEvent) return;
        await _server.SendSetModeAsync(_currentRingerMode, BtnDnd.IsChecked == true);
    }

    private async void OnMediaPrev(object? sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("prev");
    private async void OnMediaPlayPause(object? sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("play_pause");
    private async void OnMediaNext(object? sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("next");
    private async void OnVolDown(object? sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("vol_down");
    private async void OnVolUp(object? sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("vol_up");

    private async void OnSendClipboard(object? sender, RoutedEventArgs e)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        string? text = await clipboard.GetTextAsync();
        if (!string.IsNullOrEmpty(text))
        {
            await _server.SendClipboardAsync(text);
            StatusLogText.Text = $"Sent clipboard to phone ({text.Length} chars)";
        }
    }

    private async void OnReplyNotification(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id) return;
        if (btn.Parent is Grid grid)
        {
            foreach (var child in grid.Children)
            {
                if (child is TextBox tb && !string.IsNullOrWhiteSpace(tb.Text))
                {
                    string reply = tb.Text.Trim();
                    tb.Text = string.Empty;
                    await _server.SendNotificationReplyAsync(id, reply);
                    StatusLogText.Text = $"Replied to notification ({reply.Length} chars)";
                    break;
                }
            }
        }
    }

    private async void OnDismissNotification(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            RemoveNotification(id);
            await _server.SendNotificationDismissAsync(id);
        }
    }

    private void OnClearAllNotifications(object? sender, RoutedEventArgs e)
    {
        _allNotifications.Clear();
        RefreshNotificationFilter();
    }

    private async void OnSendFile(object? sender, RoutedEventArgs e)
    {
        var topLevel = GetTopLevel(this);
        if (topLevel is null) return;
        var picked = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select file to send to phone",
            AllowMultiple = false,
        });
        if (picked.Count == 0) return;
        string? localPath = picked[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(localPath)) return;

        await _server.SendFileAsync(localPath);
        var info = new FileInfo(localPath);
        _files.Insert(0, new FileTransferItem
        {
            FileName = info.Name,
            Direction = "Sent",
            SizeLabel = NearLinkServer.FormatSize(info.Length),
            SavedPath = localPath,
        });
        StatusLogText.Text = $"Sent {info.Name} to phone";
    }

    private async void UpdateTransferCard(string name, string direction, int percent)
    {
        TransferProgressCard.IsVisible = true;
        TransferDirectionText.Text = direction;
        TransferFileNameText.Text = name;
        TransferProgressBar.Value = percent;
        TransferPercentText.Text = $"{percent}%";
        if (percent >= 100)
        {
            await Task.Delay(1200);
            if (TransferProgressBar.Value >= 100)
            {
                TransferProgressCard.IsVisible = false;
            }
        }
    }

    private void OnOpenDownloadsFolder(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_server.DownloadsFolder);
        Process.Start(new ProcessStartInfo { FileName = _server.DownloadsFolder, UseShellExecute = true });
    }

    private async void OnRefreshPhotos(object? sender, RoutedEventArgs e) => await _server.RequestPhotosAsync(_photoLimit);

    private void OnPhotoSizeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PhotoSizeCombo?.SelectedItem is ComboBoxItem item && item.Tag is string dims)
        {
            var parts = dims.Split(',');
            if (parts.Length == 2 && double.TryParse(parts[0], out var w) && double.TryParse(parts[1], out var h))
            {
                _photoTileWidth = w;
                _photoThumbHeight = h;
                foreach (var p in _photos)
                {
                    p.TileWidth = w;
                    p.ThumbHeight = h;
                }
            }
        }
    }

    private async void OnPhotoLimitChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PhotoLimitCombo?.SelectedItem is ComboBoxItem item && item.Tag is string lim && int.TryParse(lim, out int val))
        {
            _photoLimit = val;
            if (PhotosView?.IsVisible == true)
            {
                await _server.RequestPhotosAsync(_photoLimit);
            }
        }
    }

    private void LoadPhotos(List<PhotoItem> items)
    {
        _photos.Clear();
        foreach (var item in items)
        {
            item.TileWidth = _photoTileWidth;
            item.ThumbHeight = _photoThumbHeight;
            if (!string.IsNullOrEmpty(item.ThumbnailBase64))
            {
                item.ThumbnailBitmap = DecodeBitmap(item.ThumbnailBase64);
            }
            _photos.Add(item);
        }
        StatusLogText.Text = $"Loaded {_photos.Count} recent photos";
    }

    private async void OnSavePhoto(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            await _server.RequestFullPhotoAsync(id);
        }
    }

    private async void OnRefreshSms(object? sender, RoutedEventArgs e) => await _server.RequestSmsThreadsAsync();

    private void OnSmsSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (SmsList.SelectedItem is SmsMessageItem item && !string.IsNullOrWhiteSpace(item.Address))
        {
            SmsToBox.Text = item.Address;
        }
    }

    private void LoadSms(List<SmsMessageItem> items)
    {
        _smsMessages.Clear();
        foreach (var msg in items) _smsMessages.Add(msg);
        StatusLogText.Text = $"Loaded {_smsMessages.Count} SMS messages";
    }

    private async void OnSendSms(object? sender, RoutedEventArgs e)
    {
        string to = SmsToBox.Text?.Trim() ?? string.Empty;
        string body = SmsBodyBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(to) || string.IsNullOrEmpty(body)) return;
        await _server.SendSmsAsync(to, body);
        _smsMessages.Insert(0, new SmsMessageItem
        {
            Address = to,
            Body = body,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsIncoming = false,
        });
        SmsBodyBox.Text = string.Empty;
        StatusLogText.Text = $"Sent SMS to {to}";
    }

    private async void OnRefreshCallLog(object? sender, RoutedEventArgs e) => await _server.RequestCallLogAsync();

    private void LoadCallLog(List<CallEventModel> calls)
    {
        _callHistory.Clear();
        foreach (var c in calls) _callHistory.Add(c);
        StatusLogText.Text = $"Loaded {_callHistory.Count} recent calls";
    }

    private void OnDialPadDigit(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string digit)
        {
            DialNumberBox.Text = (DialNumberBox.Text ?? string.Empty) + digit;
        }
    }

    private async void OnQuickCallNumber(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string number && !string.IsNullOrWhiteSpace(number))
        {
            DialNumberBox.Text = number;
            await _server.SendCallActionAsync("dial", number);
            StatusLogText.Text = $"Dialing {number} on phone";
        }
    }

    private void HandleCallEvent(CallEventModel ev)
    {
        _callHistory.Insert(0, ev);
        if (ev.State is "ringing" or "offhook")
        {
            ActiveCallBanner.IsVisible = true;
            ActiveCallStateText.Text = ev.State == "ringing" ? "Incoming Call" : "In Call";
            ActiveCallCallerText.Text = ev.DisplayCaller;
        }
        else
        {
            ActiveCallBanner.IsVisible = false;
        }
    }

    private async void OnDialCall(object? sender, RoutedEventArgs e)
    {
        string number = DialNumberBox.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(number))
        {
            await _server.SendCallActionAsync("dial", number);
            StatusLogText.Text = $"Dialing {number} on phone";
        }
    }

    private async void OnAnswerCall(object? sender, RoutedEventArgs e) => await _server.SendCallActionAsync("answer");
    private async void OnEndCall(object? sender, RoutedEventArgs e) => await _server.SendCallActionAsync("end");

    private async void OnRefreshApps(object? sender, RoutedEventArgs e) => await _server.RequestAppsAsync();

    private void LoadApps(List<AndroidAppItem> apps)
    {
        _allApps.Clear();
        foreach (var app in apps)
        {
            if (!string.IsNullOrEmpty(app.PackageName) && _iconCache.TryGetValue(app.PackageName, out var cached))
            {
                app.IconBitmap = cached;
            }
            else if (!string.IsNullOrEmpty(app.IconBase64))
            {
                var bmp = DecodeBitmap(app.IconBase64);
                if (bmp is not null)
                {
                    app.IconBitmap = bmp;
                    if (!string.IsNullOrEmpty(app.PackageName))
                    {
                        _iconCache[app.PackageName] = bmp;
                    }
                }
            }
        }
        _allApps.AddRange(apps.OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase));
        RefreshAppFilter();
        StatusLogText.Text = $"Loaded {_allApps.Count} Android apps";
    }

    private void OnAppSearchChanged(object? sender, TextChangedEventArgs e) => RefreshAppFilter();

    private void RefreshAppFilter()
    {
        string q = AppSearchBox?.Text?.Trim() ?? string.Empty;
        _visibleApps.Clear();
        foreach (var app in _allApps)
        {
            if (string.IsNullOrEmpty(q) ||
                app.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                app.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _visibleApps.Add(app);
            }
        }
    }

    private async void OnEnableWirelessAdb(object? sender, RoutedEventArgs e)
    {
        await Task.Run(() =>
        {
            try
            {
                using var tcpip = Process.Start(new ProcessStartInfo
                {
                    FileName = "adb",
                    Arguments = "tcpip 5555",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                tcpip?.WaitForExit(4000);
                if (!string.IsNullOrEmpty(_server.PeerIpAddress))
                {
                    using var conn = Process.Start(new ProcessStartInfo
                    {
                        FileName = "adb",
                        Arguments = $"connect {_server.PeerIpAddress}:5555",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    conn?.WaitForExit(4000);
                }
            }
            catch
            {
            }
        });
        StatusLogText.Text = string.IsNullOrEmpty(_server.PeerIpAddress)
            ? "Enabled ADB TCP/IP (5555)"
            : $"Wireless ADB ready ({_server.PeerIpAddress}:5555)";
    }

    private async void OnLaunchAndroidApp(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string pkg) return;
        if (!string.IsNullOrEmpty(_server.PeerIpAddress))
        {
            await Task.Run(() =>
            {
                try
                {
                    using var conn = Process.Start(new ProcessStartInfo
                    {
                        FileName = "adb",
                        Arguments = $"connect {_server.PeerIpAddress}:5555",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    conn?.WaitForExit(2500);
                }
                catch
                {
                }
            });
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "scrcpy",
                Arguments = $"--new-display=720x1440/280 --no-vd-system-decorations --turn-screen-off --audio-source=output --audio-codec=raw --window-width=410 --window-height=820 --start-app={pkg}",
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            StatusLogText.Text = $"Streaming {pkg} (screen curtain on)";
        }
        catch
        {
            StatusLogText.Text = "scrcpy not found — install with: sudo pacman -S scrcpy (Arch) or winget install Genymobile.scrcpy";
        }
    }
}
