using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using NearLink_Windows.Models;
using NearLink_Windows.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI;

namespace NearLink_Windows;

public sealed partial class MainPage : Page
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
    private readonly Dictionary<string, BitmapImage> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    private string _currentRingerMode = "normal";
    private bool _suppressDndEvent;
    private double _photoTileWidth = 168;
    private double _photoThumbHeight = 120;
    private int _photoLimit = 120;

    private bool _started;

    public MainPage()
    {
        InitializeComponent();
        NotificationsList.ItemsSource = _visibleNotifications;
        SmsList.ItemsSource = _smsMessages;
        CallHistoryList.ItemsSource = _callHistory;
        PhotosGrid.ItemsSource = _photos;
        FilesList.ItemsSource = _files;
        AppsList.ItemsSource = _visibleApps;

        EnsureStarted();
        Loaded += OnLoaded;
    }

    private void EnsureStarted()
    {
        if (_started)
        {
            return;
        }
        _started = true;

        PinText.Text = _server.PairingPin;
        EndpointInfoText.Text = $"{NearLinkServer.GetLocalIpAddress()}:{NearLinkPorts.ControlTcpPort}";
        DownloadsPathText.Text = $"Saved to {_server.DownloadsFolder}";

        _server.StatusChanged += status => DispatcherQueue.TryEnqueue(() => ApplyStatus(status));
        _server.NotificationPosted += item => DispatcherQueue.TryEnqueue(() => AddOrUpdateNotification(item));
        _server.NotificationRemoved += id => DispatcherQueue.TryEnqueue(() => RemoveNotification(id));
        _server.ClipboardReceived += text => DispatcherQueue.TryEnqueue(() => SetWindowsClipboard(text));
        _server.FileReceived += item => DispatcherQueue.TryEnqueue(() => _files.Insert(0, item));
        _server.PhotosReceived += items => DispatcherQueue.TryEnqueue(() => LoadPhotosAsync(items));
        _server.PhotoSaved += (name, path) => DispatcherQueue.TryEnqueue(() => StatusLogText.Text = $"Saved photo {name} -> {path}");
        _server.SmsThreadsReceived += items => DispatcherQueue.TryEnqueue(() => LoadSms(items));
        _server.CallLogReceived += calls => DispatcherQueue.TryEnqueue(() => LoadCallLog(calls));
        _server.CallEventReceived += ev => DispatcherQueue.TryEnqueue(() => HandleCallEvent(ev));
        _server.AppsReceived += apps => DispatcherQueue.TryEnqueue(() => LoadAppsAsync(apps));
        _server.WallpaperReceived += b64 => DispatcherQueue.TryEnqueue(() => LoadWallpaperAsync(b64));
        _server.TransferProgress += (name, dir, pct) => DispatcherQueue.TryEnqueue(() => UpdateTransferCard(name, dir, pct));
        _server.LogMessage += msg => DispatcherQueue.TryEnqueue(() => StatusLogText.Text = msg);

        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnNativeNotificationInvoked;
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            AppNotificationManager.Default.Register("NearLink", new Uri(iconPath));
        }
        catch (Exception ex)
        {
            StatusLogText.Text = $"Toast register error: {ex.Message}";
        }

        _server.Start();
    }

    private async void OnNativeNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (!args.Arguments.TryGetValue("id", out string? id) || string.IsNullOrEmpty(id))
        {
            return;
        }
        args.Arguments.TryGetValue("action", out string? action);
        if (action == "reply" && args.UserInput.TryGetValue("reply", out string? replyText) && !string.IsNullOrWhiteSpace(replyText))
        {
            await _server.SendNotificationReplyAsync(id, replyText.Trim());
        }
        else if (action == "dismiss")
        {
            DispatcherQueue.TryEnqueue(() => RemoveNotification(id));
            await _server.SendNotificationDismissAsync(id);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        EnsureStarted();
        UpdateRingerHighlight();
        RefreshNotificationFilter();
    }

    private void ApplyStatus(DeviceStatusModel status)
    {
        DeviceNameText.Text = string.IsNullOrWhiteSpace(status.DeviceName)
            ? (status.IsConnected ? "Android Phone" : "Waiting for phone...")
            : status.DeviceName;
        ConnectionBadgeText.Text = status.IsConnected ? "Connected" : "Disconnected";
        PinRow.Visibility = status.IsConnected ? Visibility.Collapsed : Visibility.Visible;
        StatusDot.Fill = new SolidColorBrush(
            status.IsConnected ? Color.FromArgb(255, 34, 197, 94) : Color.FromArgb(255, 245, 158, 11)
        );

        if (!status.IsConnected)
        {
            BatteryText.Text = "--";
            BatteryIcon.Glyph = "\uEBAA";
            return;
        }

        BatteryText.Text = $"{status.BatteryPercent}%";
        BatteryIcon.Glyph = status.IsCharging ? "\uE945" : "\uEBAA";
        _currentRingerMode = status.RingerMode;
        UpdateRingerHighlight();

        _suppressDndEvent = true;
        BtnDnd.IsChecked = status.DndEnabled;
        _suppressDndEvent = false;
    }

    private void UpdateRingerHighlight()
    {
        var accent = Application.Current.Resources["AccentButtonStyle"] as Style;
        var normal = Application.Current.Resources["DefaultButtonStyle"] as Style;
        BtnRingerNormal.Style = _currentRingerMode == "normal" ? accent : normal;
        BtnRingerVibrate.Style = _currentRingerMode == "vibrate" ? accent : normal;
        BtnRingerSilent.Style = _currentRingerMode == "silent" ? accent : normal;
    }

    private async void AddOrUpdateNotification(NotificationItem item)
    {
        if (!string.IsNullOrEmpty(item.PackageName) && _iconCache.TryGetValue(item.PackageName, out var cached))
        {
            item.AppIconImage = cached;
        }
        else if (!string.IsNullOrEmpty(item.AppIconBase64))
        {
            var bmp = await DecodeBitmapAsync(item.AppIconBase64);
            if (bmp is not null)
            {
                item.AppIconImage = bmp;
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

        if (!MainWindow.IsWindowVisible)
        {
            ShowNativeToast(item);
        }
    }

    private void ShowNativeToast(NotificationItem item)
    {
        try
        {
            var setting = AppNotificationManager.Default.Setting;
            if (setting != AppNotificationSetting.Enabled)
            {
                StatusLogText.Text = $"Windows notifications disabled ({setting}) — enable in Windows Settings";
                return;
            }

            var builder = new AppNotificationBuilder()
                .AddText(item.AppName)
                .AddText(string.IsNullOrWhiteSpace(item.Title) ? item.Text : $"{item.Title}: {item.Text}")
                .AddArgument("id", item.Id);

            if (item.CanReply)
            {
                builder
                    .AddTextBox("reply", "Quick reply...", "")
                    .AddButton(new AppNotificationButton("Send")
                        .AddArgument("action", "reply")
                        .AddArgument("id", item.Id)
                        .SetInputId("reply"));
            }

            builder.AddButton(new AppNotificationButton("Dismiss")
                .AddArgument("action", "dismiss")
                .AddArgument("id", item.Id));

            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception ex)
        {
            StatusLogText.Text = $"Toast error: {ex.Message}";
        }
    }

    private async void UpdateTransferCard(string name, string direction, int percent)
    {
        TransferProgressCard.Visibility = Visibility.Visible;
        TransferDirectionText.Text = direction;
        TransferFileNameText.Text = name;
        TransferRing.Value = percent;
        TransferPercentText.Text = $"{percent}%";
        if (percent >= 100)
        {
            await Task.Delay(1200);
            if (TransferRing.Value >= 100)
            {
                TransferProgressCard.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async void LoadWallpaperAsync(string base64Data)
    {
        var bmp = await DecodeBitmapAsync(base64Data);
        if (bmp is not null)
        {
            PhoneWallpaperImage.Source = bmp;
        }
    }

    private static async Task<BitmapImage?> DecodeBitmapAsync(string base64Data)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(base64Data);
            var bmp = new BitmapImage();
            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(bytes.AsBuffer());
            ras.Seek(0);
            await bmp.SetSourceAsync(ras);
            return bmp;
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
        NotificationsList.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => RefreshNotificationFilter();

    private async void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (NotificationsView is null || MessagesView is null || CallsView is null ||
            PhotosView is null || FilesView is null || AppsView is null)
        {
            return;
        }
        if (args.SelectedItemContainer?.Tag is not string tag)
        {
            return;
        }

        NotificationsView.Visibility = tag == "notifications" ? Visibility.Visible : Visibility.Collapsed;
        MessagesView.Visibility = tag == "messages" ? Visibility.Visible : Visibility.Collapsed;
        CallsView.Visibility = tag == "calls" ? Visibility.Visible : Visibility.Collapsed;
        PhotosView.Visibility = tag == "photos" ? Visibility.Visible : Visibility.Collapsed;
        FilesView.Visibility = tag == "files" ? Visibility.Visible : Visibility.Collapsed;
        AppsView.Visibility = tag == "apps" ? Visibility.Visible : Visibility.Collapsed;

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

    private void SetWindowsClipboard(string text)
    {
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
        StatusLogText.Text = $"Clipboard synced from phone ({text.Length} chars)";
    }

    private void OnCopyPin(object sender, RoutedEventArgs e)
    {
        var pkg = new DataPackage();
        pkg.SetText(_server.PairingPin);
        Clipboard.SetContent(pkg);
        StatusLogText.Text = $"Copied PIN {_server.PairingPin} to clipboard";
    }

    private async void OnSetRingerNormal(object sender, RoutedEventArgs e)
    {
        _currentRingerMode = "normal";
        UpdateRingerHighlight();
        await _server.SendSetModeAsync("normal", BtnDnd.IsChecked == true);
    }

    private async void OnSetRingerVibrate(object sender, RoutedEventArgs e)
    {
        _currentRingerMode = "vibrate";
        UpdateRingerHighlight();
        await _server.SendSetModeAsync("vibrate", BtnDnd.IsChecked == true);
    }

    private async void OnSetRingerSilent(object sender, RoutedEventArgs e)
    {
        _currentRingerMode = "silent";
        UpdateRingerHighlight();
        await _server.SendSetModeAsync("silent", BtnDnd.IsChecked == true);
    }

    private async void OnDndClicked(object sender, RoutedEventArgs e)
    {
        if (_suppressDndEvent)
        {
            return;
        }
        await _server.SendSetModeAsync(_currentRingerMode, BtnDnd.IsChecked == true);
    }

    private async void OnMediaPrev(object sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("prev");
    private async void OnMediaPlayPause(object sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("play_pause");
    private async void OnMediaNext(object sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("next");
    private async void OnVolDown(object sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("vol_down");
    private async void OnVolUp(object sender, RoutedEventArgs e) => await _server.SendMediaCommandAsync("vol_up");

    private async void OnSendClipboard(object sender, RoutedEventArgs e)
    {
        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.Text))
        {
            string text = await content.GetTextAsync();
            await _server.SendClipboardAsync(text);
            StatusLogText.Text = $"Sent clipboard to phone ({text.Length} chars)";
        }
    }

    private async void OnReplyNotification(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id)
        {
            return;
        }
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

    private async void OnDismissNotification(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            RemoveNotification(id);
            await _server.SendNotificationDismissAsync(id);
        }
    }

    private void OnClearAllNotifications(object sender, RoutedEventArgs e)
    {
        _allNotifications.Clear();
        RefreshNotificationFilter();
    }

    // Phase 2: Files & Photos
    private async void OnSendFile(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, MainWindow.Hwnd);
        picker.FileTypeFilter.Add("*");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        await _server.SendFileAsync(file.Path);
        var info = new FileInfo(file.Path);
        _files.Insert(0, new FileTransferItem
        {
            FileName = info.Name,
            Direction = "Sent",
            SizeLabel = NearLinkServer.FormatSize(info.Length),
            SavedPath = file.Path,
        });
        StatusLogText.Text = $"Sent {info.Name} to phone";
    }

    private void OnOpenDownloadsFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_server.DownloadsFolder);
        Process.Start(new ProcessStartInfo
        {
            FileName = _server.DownloadsFolder,
            UseShellExecute = true,
        });
    }

    private async void OnRefreshPhotos(object sender, RoutedEventArgs e) => await _server.RequestPhotosAsync(_photoLimit);

    private void OnPhotoSizeChanged(object sender, SelectionChangedEventArgs e)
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

    private async void OnPhotoLimitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PhotoLimitCombo?.SelectedItem is ComboBoxItem item && item.Tag is string lim && int.TryParse(lim, out int val))
        {
            _photoLimit = val;
            if (PhotosView?.Visibility == Visibility.Visible)
            {
                await _server.RequestPhotosAsync(_photoLimit);
            }
        }
    }

    private async void LoadPhotosAsync(List<PhotoItem> items)
    {
        _photos.Clear();
        foreach (var item in items)
        {
            item.TileWidth = _photoTileWidth;
            item.ThumbHeight = _photoThumbHeight;
            if (!string.IsNullOrEmpty(item.ThumbnailBase64))
            {
                try
                {
                    byte[] bytes = Convert.FromBase64String(item.ThumbnailBase64);
                    var bmp = new BitmapImage();
                    using var ras = new InMemoryRandomAccessStream();
                    await ras.WriteAsync(bytes.AsBuffer());
                    ras.Seek(0);
                    await bmp.SetSourceAsync(ras);
                    item.ThumbnailImage = bmp;
                }
                catch
                {
                }
            }
            _photos.Add(item);
        }
        StatusLogText.Text = $"Loaded {_photos.Count} recent photos";
    }

    private async void OnSavePhoto(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            await _server.RequestFullPhotoAsync(id);
        }
    }

    // Phase 3: SMS & Calls
    private async void OnRefreshSms(object sender, RoutedEventArgs e) => await _server.RequestSmsThreadsAsync();

    private void LoadSms(List<SmsMessageItem> items)
    {
        _smsMessages.Clear();
        foreach (var msg in items)
        {
            _smsMessages.Add(msg);
        }
        StatusLogText.Text = $"Loaded {_smsMessages.Count} SMS messages";
    }

    private async void OnSendSms(object sender, RoutedEventArgs e)
    {
        string to = SmsToBox.Text?.Trim() ?? string.Empty;
        string body = SmsBodyBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(to) || string.IsNullOrEmpty(body))
        {
            return;
        }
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

    private void OnSmsSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SmsList.SelectedItem is SmsMessageItem item && !string.IsNullOrWhiteSpace(item.Address))
        {
            SmsToBox.Text = item.Address;
        }
    }

    private async void OnRefreshCallLog(object sender, RoutedEventArgs e) => await _server.RequestCallLogAsync();

    private void LoadCallLog(List<CallEventModel> calls)
    {
        _callHistory.Clear();
        foreach (var c in calls)
        {
            _callHistory.Add(c);
        }
        StatusLogText.Text = $"Loaded {_callHistory.Count} recent calls";
    }

    private void OnDialPadDigit(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string digit)
        {
            DialNumberBox.Text += digit;
        }
    }

    private async void OnQuickCallNumber(object sender, RoutedEventArgs e)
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
            ActiveCallBanner.Visibility = Visibility.Visible;
            ActiveCallStateText.Text = ev.State == "ringing" ? "Incoming Call" : "In Call";
            ActiveCallCallerText.Text = ev.DisplayCaller;
        }
        else
        {
            ActiveCallBanner.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnDialCall(object sender, RoutedEventArgs e)
    {
        string number = DialNumberBox.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(number))
        {
            await _server.SendCallActionAsync("dial", number);
            StatusLogText.Text = $"Dialing {number} on phone";
        }
    }

    private async void OnAnswerCall(object sender, RoutedEventArgs e) => await _server.SendCallActionAsync("answer");
    private async void OnEndCall(object sender, RoutedEventArgs e) => await _server.SendCallActionAsync("end");

    // Phase 4: Android Apps
    private async void OnRefreshApps(object sender, RoutedEventArgs e) => await _server.RequestAppsAsync();

    private async void LoadAppsAsync(List<AndroidAppItem> apps)
    {
        _allApps.Clear();
        foreach (var app in apps)
        {
            if (!string.IsNullOrEmpty(app.PackageName) && _iconCache.TryGetValue(app.PackageName, out var cached))
            {
                app.IconImage = cached;
            }
            else if (!string.IsNullOrEmpty(app.IconBase64))
            {
                var bmp = await DecodeBitmapAsync(app.IconBase64);
                if (bmp is not null)
                {
                    app.IconImage = bmp;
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

    private void OnAppSearchChanged(object sender, TextChangedEventArgs e) => RefreshAppFilter();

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

    private async void OnEnableWirelessAdb(object sender, RoutedEventArgs e)
    {
        string? scrcpyExe = FindScrcpyExecutable();
        string? adbExe = FindAdbExecutable(scrcpyExe);
        if (adbExe is null)
        {
            StatusLogText.Text = "adb.exe not found — install scrcpy or Android platform-tools";
            return;
        }
        await Task.Run(() =>
        {
            using var tcpip = Process.Start(new ProcessStartInfo
            {
                FileName = adbExe,
                Arguments = "tcpip 5555",
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            tcpip?.WaitForExit(4000);
            if (!string.IsNullOrEmpty(_server.PeerIpAddress))
            {
                using var conn = Process.Start(new ProcessStartInfo
                {
                    FileName = adbExe,
                    Arguments = $"connect {_server.PeerIpAddress}:5555",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                conn?.WaitForExit(4000);
            }
        });
        StatusLogText.Text = string.IsNullOrEmpty(_server.PeerIpAddress)
            ? "Enabled ADB TCP/IP (5555) — you can unplug USB"
            : $"Wireless ADB ready ({_server.PeerIpAddress}:5555) — you can unplug USB";
    }

    private async void OnLaunchAndroidApp(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string pkg)
        {
            return;
        }

        string? scrcpyExe = FindScrcpyExecutable();
        if (scrcpyExe is null)
        {
            var dlg = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "scrcpy is not installed",
                Content = "NearLink uses scrcpy to stream isolated Android app windows with screen curtain.\n\nInstall scrcpy now via WinGet?",
                PrimaryButtonText = "Install scrcpy",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };

            if (await dlg.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            ScrcpyInstallBanner.Visibility = Visibility.Visible;
            ScrcpyInstallText.Text = "Installing scrcpy via WinGet (Genymobile.scrcpy)...";
            StatusLogText.Text = "Installing scrcpy...";

            int exitCode = await Task.Run(() =>
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "winget",
                    Arguments = "install --id Genymobile.scrcpy -e --accept-package-agreements --accept-source-agreements",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                proc?.WaitForExit();
                return proc?.ExitCode ?? -1;
            });

            scrcpyExe = FindScrcpyExecutable();
            ScrcpyInstallBanner.Visibility = Visibility.Collapsed;
            if (scrcpyExe is null)
            {
                StatusLogText.Text = $"scrcpy install exited ({exitCode}).";
                return;
            }
        }

        string? adbExe = FindAdbExecutable(scrcpyExe);
        if (adbExe is not null && !string.IsNullOrEmpty(_server.PeerIpAddress))
        {
            await Task.Run(() =>
            {
                using var conn = Process.Start(new ProcessStartInfo
                {
                    FileName = adbExe,
                    Arguments = $"connect {_server.PeerIpAddress}:5555",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                conn?.WaitForExit(2500);
            });
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = scrcpyExe,
            Arguments = $"--new-display=720x1440/280 --no-vd-system-decorations --turn-screen-off --audio-source=output --audio-codec=raw --window-width=410 --window-height=820 --start-app={pkg}",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        StatusLogText.Text = $"Streaming {pkg} (screen curtain on)";
    }

    private static string? FindAdbExecutable(string? scrcpyExe)
    {
        var candidates = new[]
        {
            scrcpyExe is not null ? Path.Combine(Path.GetDirectoryName(scrcpyExe) ?? string.Empty, "adb.exe") : string.Empty,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe"),
        };
        return candidates.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }

    private static string? FindScrcpyExecutable()
    {
        string wingetDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(wingetDir))
        {
            var found = Directory.GetFiles(wingetDir, "scrcpy.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (found is not null)
            {
                return found;
            }
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = "scrcpy",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            string? line = p?.StandardOutput.ReadLine();
            p?.WaitForExit(1000);
            if (!string.IsNullOrWhiteSpace(line) && File.Exists(line))
            {
                return line.Trim();
            }
        }
        catch
        {
        }
        return null;
    }
}
