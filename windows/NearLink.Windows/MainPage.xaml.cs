using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using NearLink_Windows.Models;
using NearLink_Windows.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using ClipboardHistoryItem = NearLink_Windows.Models.ClipboardHistoryItem;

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
    private readonly List<ContactItem> _allContacts = new();
    private readonly ObservableCollection<ContactItem> _visibleContacts = new();
    private readonly ObservableCollection<ClipboardHistoryItem> _clipboardHistory = new();
    private readonly Dictionary<string, BitmapImage> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mutedApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Uri> _toastIconCache = new(StringComparer.OrdinalIgnoreCase);

    private string _currentRingerMode = "normal";
    private bool _suppressDndEvent;
    private double _photoTileWidth = 168;
    private double _photoThumbHeight = 120;
    private int _photoLimit = 120;
    private bool _suppressVolumeSlider;
    private int _lastSentVolume = -1;
    private bool _nativeToastEnabled = true;
    private bool _nativeToastRegistered;
    private int _nativeToastWrites;
    private int _inAppToastCount;
    private bool _clipboardWatchEnabled = true;
    private string _lastClipboardText = string.Empty;
    private bool _suppressClipboardEvent;
    private bool _isConnected;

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
        ContactsList.ItemsSource = _visibleContacts;
        ClipboardHistoryList.ItemsSource = _clipboardHistory;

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
        _server.ContactsReceived += contacts => DispatcherQueue.TryEnqueue(() => LoadContacts(contacts));
        _server.MediaStateReceived += media => DispatcherQueue.TryEnqueue(() => ApplyMediaState(media));
        _server.CameraPhotoReceived += (name, b64) => DispatcherQueue.TryEnqueue(() => SaveCameraPhoto(name, b64));
        _server.WallpaperReceived += b64 => DispatcherQueue.TryEnqueue(() => LoadWallpaperAsync(b64));
        _server.TransferProgress += (name, dir, pct) => DispatcherQueue.TryEnqueue(() => UpdateTransferCard(name, dir, pct));
        _server.LogMessage += msg => DispatcherQueue.TryEnqueue(() => StatusLogText.Text = msg);
        _server.RelayStatusChanged += msg => DispatcherQueue.TryEnqueue(() => RelayStatusText.Text = msg);

        try
        {
            if (AppNotificationManager.IsSupported())
            {
                AppNotificationManager.Default.NotificationInvoked += OnNativeNotificationInvoked;
                if (HasPackageIdentity())
                {
                    AppNotificationManager.Default.Register();
                }
                else
                {
                    string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
                    AppNotificationManager.Default.Register("NearLink", new Uri(iconPath));
                }
                _nativeToastRegistered = true;
            }
        }
        catch (Exception ex)
        {
            StatusLogText.Text = $"Toast register error: {ex.Message}";
        }

        Clipboard.ContentChanged += OnWindowsClipboardChanged;
        if (ClipboardWatchToggle is not null)
        {
            ClipboardWatchToggle.IsOn = _clipboardWatchEnabled;
        }

        _server.Start();

        if (RelayUrlBox is not null)
        {
            RelayUrlBox.Text = _server.RelayUrl ?? string.Empty;
            RelayStatusText.Text = _server.RelayEnabled ? "Relay starting..." : "Relay off — LAN only";
        }

        App.ExternalFileRequested += path => DispatcherQueue.TryEnqueue(async () => await SendOrQueueFileAsync(path));
        App.ExternalTextRequested += text => DispatcherQueue.TryEnqueue(async () => await SendOrQueueTextAsync(text));
        PopulateTrustedDevicesList();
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
            _isConnected = false;
            BatteryText.Text = "--";
            BatteryIcon.Glyph = "\uEBAA";
            return;
        }

        _isConnected = true;
        PopulateTrustedDevicesList();
        _ = FlushPendingSharesAsync();

        BatteryText.Text = $"{status.BatteryPercent}%";
        BatteryIcon.Glyph = status.IsCharging ? "\uE945" : "\uEBAA";
        _currentRingerMode = status.RingerMode;
        UpdateRingerHighlight();

        _suppressVolumeSlider = true;
        if (status.VolumePercent >= 0)
        {
            VolumeSlider.Value = status.VolumePercent;
            _lastSentVolume = status.VolumePercent;
        }
        _suppressVolumeSlider = false;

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

        var existing = _allNotifications.FirstOrDefault(n => n.Id == item.Id);
        bool isDuplicateContent = existing is not null && existing.Title == item.Title && existing.Text == item.Text;

        if (isDuplicateContent)
        {
            return;
        }

        _allNotifications.Insert(0, item);
        if (_allNotifications.Count > 100)
        {
            _allNotifications.RemoveRange(100, _allNotifications.Count - 100);
        }
        RefreshNotificationFilter();
        _inAppToastCount++;
        UpdateToastCounterText();

        if (!isDuplicateContent && !MainWindow.IsWindowVisible && _nativeToastEnabled)
        {
            ShowNativeToast(item);
        }
    }

    private void UpdateToastCounterText()
    {
        if (ToastWriteCounterText is null)
        {
            return;
        }
        ToastWriteCounterText.Text = $"Native toast writes: {_nativeToastWrites} · in-app: {_inAppToastCount}";
    }

    private Uri? TryMaterializeToastIcon(NotificationItem item)
    {
        if (string.IsNullOrEmpty(item.AppIconBase64))
        {
            return null;
        }
        string key = string.IsNullOrEmpty(item.PackageName) ? item.Id : item.PackageName;
        if (_toastIconCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        try
        {
            byte[] bytes = Convert.FromBase64String(item.AppIconBase64);
            string dir = Path.Combine(Path.GetTempPath(), "NearLink", "toasticons");
            Directory.CreateDirectory(dir);
            string safe = string.Concat(key.Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_'));
            string path = Path.Combine(dir, safe + ".png");
            File.WriteAllBytes(path, bytes);
            var uri = new Uri(path);
            _toastIconCache[key] = uri;
            return uri;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder? packageFullName);

    private static bool HasPackageIdentity()
    {
        int length = 0;
        int rc = GetCurrentPackageFullName(ref length, null);
        return rc != 15700; // APPMODEL_ERROR_NO_PACKAGE
    }

    private void ShowFallbackPopup(NotificationItem item)
    {
        var popup = new NotificationPopupWindow(
            item,
            _server.SendNotificationReplyAsync,
            id =>
            {
                RemoveNotification(id);
                return _server.SendNotificationDismissAsync(id);
            });
        popup.Activate();
    }

    private void ShowNativeToast(NotificationItem item)
    {
        if (!_nativeToastRegistered)
        {
            ShowFallbackPopup(item);
            return;
        }

        try
        {
            var setting = AppNotificationManager.Default.Setting;
            if (setting != AppNotificationSetting.Enabled)
            {
                StatusLogText.Text = $"Windows notifications disabled ({setting}) — enable in Windows Settings";
                ShowFallbackPopup(item);
                return;
            }

            var builder = new AppNotificationBuilder()
                .AddText(item.AppName)
                .AddText(string.IsNullOrWhiteSpace(item.Title) ? item.Text : $"{item.Title}: {item.Text}")
                .AddArgument("id", item.Id);

            var iconUri = TryMaterializeToastIcon(item);
            if (iconUri is not null)
            {
                builder.SetAppLogoOverride(iconUri, AppNotificationImageCrop.Default);
            }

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
            _nativeToastWrites++;
            UpdateToastCounterText();
        }
        catch (Exception ex)
        {
            StatusLogText.Text = $"Toast error: {ex.Message}";
            ShowFallbackPopup(item);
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
            PhotosView is null || FilesView is null || AppsView is null || ClipboardView is null ||
            SettingsView is null)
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
        ClipboardView.Visibility = tag == "clipboard" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "messages" && _smsMessages.Count == 0)
        {
            await _server.RequestSmsThreadsAsync();
        }
        else if (tag == "calls")
        {
            if (_callHistory.Count == 0)
            {
                await _server.RequestCallLogAsync();
            }
            if (_allContacts.Count == 0)
            {
                await _server.RequestContactsAsync();
            }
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
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        _lastClipboardText = text;
        _suppressClipboardEvent = true;
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(text);
            Clipboard.SetContent(pkg);
        }
        finally
        {
            _suppressClipboardEvent = false;
        }
        AddClipboardHistory(text);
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

    private void OnReplyKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }
        var shiftState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        if ((int)shiftState != 0)
        {
            return;
        }
        if (sender is TextBox tb && tb.Parent is Grid grid)
        {
            foreach (var child in grid.Children)
            {
                if (child is Button btn && btn.Tag is string)
                {
                    OnReplyNotification(btn, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                }
            }
        }
    }

    private void OnSearchAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AppsView?.Visibility == Visibility.Visible)
        {
            AppSearchBox?.Focus(FocusState.Programmatic);
        }
        else if (CallsView?.Visibility == Visibility.Visible && ContactsPanel?.Visibility == Visibility.Visible)
        {
            ContactSearchBox?.Focus(FocusState.Programmatic);
        }
        else
        {
            SearchBox?.Focus(FocusState.Programmatic);
        }
        args.Handled = true;
    }

    private void OnTabShortcutInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        int idx = sender.Key switch
        {
            VirtualKey.Number1 => 0,
            VirtualKey.Number2 => 1,
            VirtualKey.Number3 => 2,
            VirtualKey.Number4 => 3,
            VirtualKey.Number5 => 4,
            VirtualKey.Number6 => 5,
            VirtualKey.Number7 => 6,
            VirtualKey.Number8 => 7,
            _ => -1,
        };
        if (idx >= 0 && NavView?.MenuItems.Count > idx)
        {
            NavView.SelectedItem = NavView.MenuItems[idx];
            args.Handled = true;
        }
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            this.RequestedTheme = tag switch
            {
                "light" => ElementTheme.Light,
                "dark" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
            StatusLogText.Text = $"Theme: {tag}";
        }
    }

    private async void OnClearAllNotifications(object sender, RoutedEventArgs e)
    {
        var ids = _allNotifications.Select(n => n.Id).ToList();
        _allNotifications.Clear();
        RefreshNotificationFilter();
        foreach (var id in ids)
        {
            await _server.SendNotificationDismissAsync(id);
        }
    }

    // Phase 2: Files & Photos
    private async void OnSendFile(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, MainWindow.Hwnd);
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0)
        {
            return;
        }

        foreach (var file in files)
        {
            await SendOrQueueFileAsync(file.Path);
        }
    }

    private async Task FlushPendingSharesAsync()
    {
        while (App.PendingSendFiles.TryDequeue(out var path))
        {
            await SendFileAndRecordAsync(path);
        }
        while (App.PendingShareTexts.TryDequeue(out var text))
        {
            await _server.SendClipboardAsync(text);
            StatusLogText.Text = $"Shared text/link to phone ({text.Length} chars)";
        }
    }

    private async Task SendOrQueueFileAsync(string path)
    {
        if (!_isConnected)
        {
            App.PendingSendFiles.Enqueue(path);
            StatusLogText.Text = $"Queued {Path.GetFileName(path)} (waiting for phone)";
            return;
        }
        await SendFileAndRecordAsync(path);
    }

    private async Task SendOrQueueTextAsync(string text)
    {
        if (!_isConnected)
        {
            App.PendingShareTexts.Enqueue(text);
            StatusLogText.Text = "Queued shared text/link (waiting for phone)";
            return;
        }
        await _server.SendClipboardAsync(text);
        StatusLogText.Text = $"Shared text/link to phone ({text.Length} chars)";
    }

    private async Task SendFileAndRecordAsync(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }
        await _server.SendFileAsync(path);
        var info = new FileInfo(path);
        _files.Insert(0, new FileTransferItem
        {
            FileName = info.Name,
            Direction = "Sent",
            SizeLabel = NearLinkServer.FormatSize(info.Length),
            SavedPath = path,
        });
        StatusLogText.Text = $"Sent {info.Name} to phone";
    }

    private void OnCancelTransfer(object sender, RoutedEventArgs e)
    {
        _server.CancelActiveTransfer();
    }

    private void OnFileItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FileTransferItem item && !string.IsNullOrEmpty(item.SavedPath) && File.Exists(item.SavedPath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.SavedPath,
                UseShellExecute = true,
            });
        }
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

    private async void OnPhotoItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PhotoItem photo)
        {
            return;
        }
        var img = new Image
        {
            Source = photo.ThumbnailImage,
            Stretch = Stretch.Uniform,
            MaxHeight = 460,
        };
        var dlg = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = photo.Name,
            Content = img,
            PrimaryButtonText = "Save Full Resolution",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
        {
            await _server.RequestFullPhotoAsync(photo.Id);
        }
    }

    // Phase 3: SMS & Calls
    private async void OnRefreshSms(object sender, RoutedEventArgs e) => await _server.RequestSmsThreadsAsync();

    private void LoadSms(List<SmsMessageItem> items)
    {
        _smsMessages.Clear();
        foreach (var msg in items)
        {
            var contact = _allContacts.FirstOrDefault(c =>
                !string.IsNullOrEmpty(c.Number) &&
                NormalizePhone(c.Number) == NormalizePhone(msg.Address));
            if (contact is not null && !string.IsNullOrWhiteSpace(contact.Name) &&
                !msg.Address.Contains(contact.Name, StringComparison.OrdinalIgnoreCase))
            {
                msg.Address = $"{contact.Name} ({msg.Address})";
            }
            _smsMessages.Add(msg);
        }
        StatusLogText.Text = $"Loaded {_smsMessages.Count} SMS messages";
    }

    private static string NormalizePhone(string s) =>
        new string(s.Where(char.IsDigit).TakeLast(10).ToArray());

    private void OnSmsBodyKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            OnSendSms(sender, new RoutedEventArgs());
            e.Handled = true;
        }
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
            int open = item.Address.LastIndexOf('(');
            int close = item.Address.LastIndexOf(')');
            SmsToBox.Text = open >= 0 && close > open
                ? item.Address[(open + 1)..close]
                : item.Address;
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

    private async void HandleCallEvent(CallEventModel ev)
    {
        if (ev.State is "ringing" or "offhook")
        {
            ActiveCallBanner.Visibility = Visibility.Visible;
            ActiveCallStateText.Text = ev.State == "ringing" ? "Incoming Call" : "In Call";
            ActiveCallCallerText.Text = string.IsNullOrWhiteSpace(ev.Number) && string.IsNullOrWhiteSpace(ev.CallerName)
                ? (ev.State == "ringing" ? "Incoming call on phone" : "Call in progress")
                : ev.DisplayCaller;
        }
        else
        {
            ActiveCallBanner.Visibility = Visibility.Collapsed;
            await Task.Delay(700);
            await _server.RequestCallLogAsync();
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
        PopulateMuteAppsList();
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

        string? serial = ResolveAdbSerial(adbExe, _server.PeerIpAddress);
        string scrcpyArgs = BuildScrcpyArgs(pkg, serial);
        Process.Start(new ProcessStartInfo
        {
            FileName = scrcpyExe,
            Arguments = scrcpyArgs,
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        StatusLogText.Text = serial is null ? $"Streaming {pkg}" : $"Streaming {pkg} ({serial})";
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

    private void OnToastModeToggled(object sender, RoutedEventArgs e)
    {
        if (ToastModeToggle is null)
        {
            return;
        }
        _nativeToastEnabled = ToastModeToggle.IsOn;
        StatusLogText.Text = _nativeToastEnabled
            ? "Toast mode: Native Windows notifications (colored app icon)"
            : "Toast mode: In-app only (zero wpndatabase.db writes)";
    }

    private void OnPaneResizeDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (NavView is null)
        {
            return;
        }
        double next = Math.Clamp(NavView.OpenPaneLength + e.HorizontalChange, 240, 480);
        NavView.OpenPaneLength = next;
    }

    private async void OnRingPhone(object sender, RoutedEventArgs e)
    {
        await _server.SendRingPhoneAsync(12);
        StatusLogText.Text = "Ringing phone for 12 seconds";
    }

    private async void OnVolumeSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolumeSlider)
        {
            return;
        }
        int vol = (int)Math.Round(e.NewValue);
        if (vol == _lastSentVolume)
        {
            return;
        }
        _lastSentVolume = vol;
        await _server.SendSetVolumeAsync(vol);
    }

    private async void ApplyMediaState(MediaStateModel media)
    {
        if (NowPlayingTitle is not null)
        {
            NowPlayingTitle.Text = string.IsNullOrWhiteSpace(media.Title) ? "Nothing playing" : media.Title;
        }
        if (NowPlayingArtist is not null)
        {
            NowPlayingArtist.Text = string.IsNullOrWhiteSpace(media.Artist)
                ? (string.IsNullOrWhiteSpace(media.Album) ? "—" : media.Album)
                : media.Artist;
        }
        if (AlbumArtImage is not null)
        {
            AlbumArtImage.Source = !string.IsNullOrEmpty(media.AlbumArtBase64)
                ? await DecodeBitmapAsync(media.AlbumArtBase64)
                : null;
        }
    }

    private async void OnWindowsClipboardChanged(object? sender, object e)
    {
        if (_suppressClipboardEvent || !_clipboardWatchEnabled)
        {
            return;
        }
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text))
            {
                return;
            }
            string text = await content.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text) || text == _lastClipboardText)
            {
                return;
            }
            _lastClipboardText = text;
            AddClipboardHistory(text);
            await _server.SendClipboardAsync(text);
        }
        catch
        {
        }
    }

    private void AddClipboardHistory(string text)
    {
        _clipboardHistory.Insert(0, new ClipboardHistoryItem
        {
            Text = text,
        });
        while (_clipboardHistory.Count > 10)
        {
            _clipboardHistory.RemoveAt(_clipboardHistory.Count - 1);
        }
    }

    private async void OnClipboardWatchToggled(object sender, RoutedEventArgs e)
    {
        if (ClipboardWatchToggle is null)
        {
            return;
        }
        _clipboardWatchEnabled = ClipboardWatchToggle.IsOn;
        await _server.SendClipboardWatchAsync(_clipboardWatchEnabled);
        StatusLogText.Text = _clipboardWatchEnabled ? "Auto clipboard sync enabled" : "Auto clipboard sync paused";
    }

    private async void OnCopyHistoryItem(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string text)
        {
            SetWindowsClipboard(text);
            await _server.SendClipboardAsync(text);
        }
    }

    private async void OnCallsTabClick(object sender, RoutedEventArgs e)
    {
        if (CallHistoryPanel is not null) CallHistoryPanel.Visibility = Visibility.Visible;
        if (ContactsPanel is not null) ContactsPanel.Visibility = Visibility.Collapsed;
        if (CallsTabButton is not null) CallsTabButton.Style = Application.Current.Resources["AccentButtonStyle"] as Style;
        if (ContactsTabButton is not null) ContactsTabButton.Style = null;
        if (_callHistory.Count == 0)
        {
            await _server.RequestCallLogAsync();
        }
    }

    private async void OnContactsTabClick(object sender, RoutedEventArgs e)
    {
        if (CallHistoryPanel is not null) CallHistoryPanel.Visibility = Visibility.Collapsed;
        if (ContactsPanel is not null) ContactsPanel.Visibility = Visibility.Visible;
        if (ContactsTabButton is not null) ContactsTabButton.Style = Application.Current.Resources["AccentButtonStyle"] as Style;
        if (CallsTabButton is not null) CallsTabButton.Style = null;
        if (_allContacts.Count == 0)
        {
            await _server.RequestContactsAsync();
        }
    }

    private void LoadContacts(List<ContactItem> contacts)
    {
        _allContacts.Clear();
        _allContacts.AddRange(contacts.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase));
        RefreshContactsFilter();
        StatusLogText.Text = $"Loaded {_allContacts.Count} contacts";
    }

    private void OnContactSearchChanged(object sender, TextChangedEventArgs e) => RefreshContactsFilter();

    private void RefreshContactsFilter()
    {
        string q = ContactSearchBox?.Text?.Trim() ?? string.Empty;
        _visibleContacts.Clear();
        foreach (var c in _allContacts)
        {
            if (string.IsNullOrEmpty(q) ||
                c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.Number.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _visibleContacts.Add(c);
            }
        }
    }

    private async void OnCallContact(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string number && !string.IsNullOrWhiteSpace(number))
        {
            DialNumberBox.Text = number;
            await _server.SendCallActionAsync("dial", number);
            StatusLogText.Text = $"Calling {number} on phone";
        }
    }

    private async void OnCaptureCameraPhoto(object sender, RoutedEventArgs e)
    {
        StatusLogText.Text = "Capturing photo on phone camera...";
        await _server.RequestCameraCaptureAsync();
    }

    private void SaveCameraPhoto(string name, string base64)
    {
        try
        {
            Directory.CreateDirectory(_server.DownloadsFolder);
            string safeName = string.IsNullOrWhiteSpace(name)
                ? $"camera_{DateTime.Now:yyyyMMdd_HHmmss}.jpg"
                : Path.GetFileName(name);
            string path = Path.Combine(_server.DownloadsFolder, safeName);
            File.WriteAllBytes(path, Convert.FromBase64String(base64));
            StatusLogText.Text = $"Saved camera snapshot -> {safeName}";
        }
        catch (Exception ex)
        {
            StatusLogText.Text = $"Camera save error: {ex.Message}";
        }
    }

    private void OnPageDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void OnPageDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        var items = await e.DataView.GetStorageItemsAsync();
        foreach (var item in items)
        {
            if (item is StorageFile file && File.Exists(file.Path))
            {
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
        }
    }

    private void OnRegeneratePin(object sender, RoutedEventArgs e)
    {
        _server.RegeneratePin();
        PinText.Text = _server.PairingPin;
        StatusLogText.Text = $"Regenerated pairing PIN: {_server.PairingPin}";
    }

    private void OnCopyPairingUri(object sender, RoutedEventArgs e)
    {
        string uri = _server.GetPairingQrPayload();
        var pkg = new DataPackage();
        pkg.SetText(uri);
        Clipboard.SetContent(pkg);
        StatusLogText.Text = "Copied pairing URI to clipboard";
    }

    private void OnSaveRelayUrl(object sender, RoutedEventArgs e)
    {
        string url = (RelayUrlBox.Text ?? string.Empty).Trim();
        if (!_server.ConfigureRelay(url))
        {
            return;
        }

        RelayUrlBox.Text = _server.RelayUrl ?? string.Empty;
        StatusLogText.Text = _server.RelayEnabled
            ? "Relay saved — reconnect the phone on your LAN so it receives the relay slot"
            : "Internet relay disabled";
    }

    private void PopulateTrustedDevicesList()
    {
        if (TrustedDevicesPanel is null)
        {
            return;
        }
        TrustedDevicesPanel.Children.Clear();
        var devices = _server.GetTrustedDevices();
        if (devices.Count == 0)
        {
            TrustedDevicesPanel.Children.Add(new TextBlock
            {
                Text = "No paired devices yet.",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 156, 163, 175)),
            });
            return;
        }
        foreach (var dev in devices)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock
            {
                Text = dev,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var unpairBtn = new Button
            {
                Content = "Unpair",
                Tag = dev,
                CornerRadius = new CornerRadius(6),
            };
            unpairBtn.Click += (_, _) =>
            {
                _server.RemoveTrustedDevice(dev);
                PopulateTrustedDevicesList();
            };
            Grid.SetColumn(label, 0);
            Grid.SetColumn(unpairBtn, 1);
            row.Children.Add(label);
            row.Children.Add(unpairBtn);
            TrustedDevicesPanel.Children.Add(row);
        }
    }

    private void OnRegisterExplorerMenu(object sender, RoutedEventArgs e)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                return;
            }
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\*\shell\NearLinkSendToPhone");
            key.SetValue(null, "Send to Phone via NearLink");
            key.SetValue("Icon", exe);
            using var cmd = key.CreateSubKey("command");
            cmd.SetValue(null, $"\"{exe}\" --send-file \"%1\"");
            StatusLogText.Text = "Added 'Send to Phone via NearLink' to Explorer right-click menu";
        }
        catch (Exception ex)
        {
            StatusLogText.Text = $"Explorer menu error: {ex.Message}";
        }
    }

    private void PopulateMuteAppsList()
    {
        if (MuteAppsPanel is null)
        {
            return;
        }
        MuteAppsPanel.Children.Clear();
        foreach (var app in _allApps)
        {
            var cb = new CheckBox
            {
                Content = $"{app.Label} ({app.PackageName})",
                Tag = app.PackageName,
                IsChecked = _mutedApps.Contains(app.PackageName),
            };
            MuteAppsPanel.Children.Add(cb);
        }
    }

    private async void OnApplyMuteList(object sender, RoutedEventArgs e)
    {
        if (MuteAppsPanel is null)
        {
            return;
        }
        _mutedApps.Clear();
        foreach (var child in MuteAppsPanel.Children)
        {
            if (child is CheckBox cb && cb.IsChecked == true && cb.Tag is string pkg)
            {
                _mutedApps.Add(pkg);
            }
        }
        await _server.SendMutedAppsAsync(_mutedApps);
        StatusLogText.Text = $"Muted {_mutedApps.Count} app(s) from mirroring notifications";
    }

    private async void OnAdbPair(object sender, RoutedEventArgs e)
    {
        string port = AdbPairPortBox?.Text?.Trim() ?? string.Empty;
        string code = AdbPairCodeBox?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(port) || string.IsNullOrEmpty(code) || string.IsNullOrEmpty(_server.PeerIpAddress))
        {
            StatusLogText.Text = "Enter pairing port, 6-digit code, and ensure phone is connected";
            return;
        }
        string? scrcpyExe = FindScrcpyExecutable();
        string? adbExe = FindAdbExecutable(scrcpyExe);
        if (adbExe is null)
        {
            StatusLogText.Text = "adb.exe not found — install scrcpy or Android platform-tools";
            return;
        }
        string ip = _server.PeerIpAddress;
        string output = await Task.Run(() =>
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = adbExe,
                Arguments = $"pair {ip}:{port} {code}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            string stdout = p?.StandardOutput.ReadToEnd() ?? string.Empty;
            string stderr = p?.StandardError.ReadToEnd() ?? string.Empty;
            p?.WaitForExit(6000);
            return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
        });
        StatusLogText.Text = $"ADB pair: {output.Trim()}";
    }

    private static string? ResolveAdbSerial(string? adbExe, string? peerIp)
    {
        if (adbExe is null)
        {
            return null;
        }

        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = adbExe,
                Arguments = "devices",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            string output = p?.StandardOutput.ReadToEnd() ?? string.Empty;
            p?.WaitForExit(2500);

            var devices = new List<string>();
            foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!line.EndsWith("\tdevice", StringComparison.Ordinal))
                {
                    continue;
                }
                devices.Add(line[..line.IndexOf('\t')]);
            }

            if (devices.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(peerIp))
            {
                string tcpSerial = $"{peerIp}:5555";
                if (devices.Contains(tcpSerial, StringComparer.OrdinalIgnoreCase))
                {
                    return tcpSerial;
                }
            }

            string? usb = devices.FirstOrDefault(d => !d.Contains(':'));
            return usb ?? devices[0];
        }
        catch
        {
            return null;
        }
    }

    private string BuildScrcpyArgs(string pkg, string? serial)
    {
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(serial))
        {
            args.Add($"-s {serial}");
        }
        string? disp = (ScrcpyDisplayCombo?.SelectedItem as ComboBoxItem)?.Tag as string;
        if (disp is not null && disp != "native")
        {
            var parts = disp.Split(',');
            if (parts.Length == 3)
            {
                args.Add($"--new-display={parts[0]}");
                args.Add("--no-vd-system-decorations");
                args.Add($"--window-width={parts[1]}");
                args.Add($"--window-height={parts[2]}");
            }
        }
        if (ScrcpyCurtainToggle?.IsOn == true)
        {
            args.Add("--turn-screen-off");
        }
        string audio = (ScrcpyAudioCombo?.SelectedItem as ComboBoxItem)?.Tag as string ?? "pc";
        switch (audio)
        {
            case "pc":
                args.Add("--audio-source=output");
                args.Add("--audio-codec=raw");
                break;
            case "phone":
                args.Add("--no-audio");
                break;
            case "both":
                args.Add("--audio-dup");
                break;
            case "off":
                args.Add("--no-audio");
                break;
        }
        string bitrate = (ScrcpyBitrateCombo?.SelectedItem as ComboBoxItem)?.Tag as string ?? "8M";
        args.Add($"--video-bit-rate={bitrate}");
        string fps = (ScrcpyFpsCombo?.SelectedItem as ComboBoxItem)?.Tag as string ?? "60";
        args.Add($"--max-fps={fps}");
        args.Add($"--start-app={pkg}");
        return string.Join(" ", args);
    }
}
