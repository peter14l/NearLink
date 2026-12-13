using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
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
    private readonly List<ContactItem> _allContacts = new();
    private readonly ObservableCollection<ContactItem> _visibleContacts = new();
    private readonly ObservableCollection<ClipboardHistoryItem> _clipboardHistory = new();
    private readonly Dictionary<string, Bitmap> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mutedApps = new(StringComparer.OrdinalIgnoreCase);

    private string _currentRingerMode = "normal";
    private bool _suppressDndEvent;
    private double _photoTileWidth = 165;
    private double _photoThumbHeight = 120;
    private int _photoLimit = 120;
    private bool _suppressVolumeSlider;
    private int _lastSentVolume = -1;
    private bool _clipboardWatchEnabled = true;
    private string _lastClipboardText = string.Empty;
    private DispatcherTimer? _clipboardTimer;
    private readonly AppSettings _settings = AppSettings.Load();
    private bool _suppressSettingsEvents;
    private bool _allowClose;
    private string? _previewPhotoId;

    public void AllowClose() => _allowClose = true;

    public MainWindow()
    {
        InitializeComponent();
        using var iconStream = AssetLoader.Open(new Uri("avares://NearLink/app_icon.png"));
        this.Icon = new WindowIcon(iconStream);
        NotificationsList.ItemsSource = _visibleNotifications;
        SmsList.ItemsSource = _smsMessages;
        CallHistoryList.ItemsSource = _callHistory;
        PhotosGrid.ItemsSource = _photos;
        FilesList.ItemsSource = _files;
        AppsList.ItemsSource = _visibleApps;
        ContactsList.ItemsSource = _visibleContacts;
        ClipboardHistoryList.ItemsSource = _clipboardHistory;

        ApplyLoadedSettings();

        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);

        Opened += OnOpened;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private void ApplyLoadedSettings()
    {
        _suppressSettingsEvents = true;
        try
        {
            ApplyTheme(_settings.Theme);
            if (ThemeCombo is not null)
            {
                ThemeCombo.SelectedIndex = _settings.Theme switch
                {
                    "dark" => 1,
                    "light" => 2,
                    _ => 0,
                };
            }
            if (MinimizeToTrayToggle is not null) MinimizeToTrayToggle.IsChecked = _settings.MinimizeToTrayOnClose;
            if (NativeNotificationsToggle is not null) NativeNotificationsToggle.IsChecked = _settings.UseNativeNotifications;
            if (PhotoSizeCombo is not null) PhotoSizeCombo.SelectedIndex = Math.Clamp(_settings.PhotoSizeIndex, 0, 2);
            if (PhotoLimitCombo is not null) PhotoLimitCombo.SelectedIndex = Math.Clamp(_settings.PhotoLimitIndex, 0, 2);
            if (ScrcpyCurtainToggle is not null) ScrcpyCurtainToggle.IsChecked = _settings.ScrcpyCurtain;
            if (ScrcpyAudioCombo is not null) ScrcpyAudioCombo.SelectedIndex = Math.Clamp(_settings.ScrcpyAudioIndex, 0, 3);
            if (ScrcpyBitrateCombo is not null) ScrcpyBitrateCombo.SelectedIndex = Math.Clamp(_settings.ScrcpyBitrateIndex, 0, 3);
            if (ScrcpyFpsCombo is not null) ScrcpyFpsCombo.SelectedIndex = Math.Clamp(_settings.ScrcpyFpsIndex, 0, 2);
            if (ScrcpyDisplayCombo is not null) ScrcpyDisplayCombo.SelectedIndex = Math.Clamp(_settings.ScrcpyDisplayIndex, 0, 2);
            _clipboardWatchEnabled = _settings.ClipboardWatchEnabled;
            if (ClipboardWatchToggle is not null) ClipboardWatchToggle.IsChecked = _clipboardWatchEnabled;
            if (RelayUrlBox is not null) RelayUrlBox.Text = _settings.RelayUrl;
            _mutedApps.Clear();
            foreach (var pkg in _settings.MutedApps) _mutedApps.Add(pkg);

            if (PhotoSizeCombo?.SelectedItem is ComboBoxItem sizeItem && sizeItem.Tag is string dims)
            {
                var parts = dims.Split(',');
                if (parts.Length == 2 && double.TryParse(parts[0], out var w) && double.TryParse(parts[1], out var h))
                {
                    _photoTileWidth = w;
                    _photoThumbHeight = h;
                }
            }
            if (PhotoLimitCombo?.SelectedItem is ComboBoxItem limItem && limItem.Tag is string lim && int.TryParse(lim, out int val))
            {
                _photoLimit = val;
            }
        }
        finally
        {
            _suppressSettingsEvents = false;
        }
    }

    private void ApplyTheme(string theme)
    {
        RequestedThemeVariant = theme switch
        {
            "dark" => ThemeVariant.Dark,
            "light" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose && _settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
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
        _server.FileReceived += item => Dispatcher.UIThread.Post(() => { _files.Insert(0, item); UpdateEmptyStates(); });
        _server.PhotosReceived += items => Dispatcher.UIThread.Post(() => LoadPhotos(items));
        _server.PhotoSaved += (name, path) => Dispatcher.UIThread.Post(() => StatusLogText.Text = $"Saved photo {name} -> {path}");
        _server.SmsThreadsReceived += items => Dispatcher.UIThread.Post(() => LoadSms(items));
        _server.CallLogReceived += calls => Dispatcher.UIThread.Post(() => LoadCallLog(calls));
        _server.RelayStatusChanged += text => Dispatcher.UIThread.Post(() =>
        {
            if (RelayStatusText is not null) RelayStatusText.Text = text;
        });
        _server.CallEventReceived += ev => Dispatcher.UIThread.Post(() => HandleCallEvent(ev));
        _server.AppsReceived += apps => Dispatcher.UIThread.Post(() => LoadApps(apps));
        _server.ContactsReceived += contacts => Dispatcher.UIThread.Post(() => LoadContacts(contacts));
        _server.MediaStateReceived += media => Dispatcher.UIThread.Post(() => ApplyMediaState(media));
        _server.CameraPhotoReceived += (name, b64) => Dispatcher.UIThread.Post(() => SaveCameraPhoto(name, b64));
        _server.WallpaperReceived += b64 => Dispatcher.UIThread.Post(() => LoadWallpaper(b64));
        _server.TransferProgress += (name, dir, pct) => Dispatcher.UIThread.Post(() => UpdateTransferCard(name, dir, pct));
        _server.LogMessage += msg => Dispatcher.UIThread.Post(() => StatusLogText.Text = msg);

        _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _clipboardTimer.Tick += OnClipboardPollTick;
        _clipboardTimer.Start();

        _server.Start();
        UpdateRingerHighlight();
        RefreshNotificationFilter();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _clipboardTimer?.Stop();
        _server.Dispose();
    }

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
            StatusLogText.Text = "Disconnected — waiting for phone to reconnect...";
            UpdateAdbIpHint();
            return;
        }

        UpdateAdbIpHint();
        string charge = status.IsCharging ? "+" : string.Empty;
        BatteryText.Text = $"{status.BatteryPercent}%{charge}";
        _currentRingerMode = status.RingerMode;
        UpdateRingerHighlight();

        _suppressVolumeSlider = true;
        if (status.VolumePercent >= 0 && VolumeSlider is not null)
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
        var activeBg = GetThemeBrush("Accent", Color.FromRgb(79, 140, 255));
        var normalBg = GetThemeBrush("Chip.Background", Color.FromRgb(35, 42, 56));
        var normalFg = GetThemeBrush("Text.Primary", Colors.White);
        BtnRingerNormal.Background = _currentRingerMode == "normal" ? activeBg : normalBg;
        BtnRingerVibrate.Background = _currentRingerMode == "vibrate" ? activeBg : normalBg;
        BtnRingerSilent.Background = _currentRingerMode == "silent" ? activeBg : normalBg;
        BtnRingerNormal.Foreground = _currentRingerMode == "normal" ? Brushes.White : normalFg;
        BtnRingerVibrate.Foreground = _currentRingerMode == "vibrate" ? Brushes.White : normalFg;
        BtnRingerSilent.Foreground = _currentRingerMode == "silent" ? Brushes.White : normalFg;
    }

    private IBrush GetThemeBrush(string key, Color fallback)
    {
        if (global::Avalonia.Application.Current is { } app &&
            app.TryGetResource(key, app.ActualThemeVariant, out var res) &&
            res is IBrush brush)
        {
            return brush;
        }
        return new SolidColorBrush(fallback);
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

        if (!isDuplicateContent && !IsActive)
        {
            if (_settings.UseNativeNotifications && NativeNotifier.TryNotify(item.AppName, item.Title, item.Text))
            {
                return;
            }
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
            var old = PhoneWallpaperImage.Source as IDisposable;
            PhoneWallpaperImage.Source = bmp;
            old?.Dispose();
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
        if (NotifNavBadge is not null && NotifNavCountText is not null)
        {
            NotifNavCountText.Text = _allNotifications.Count > 99 ? "99+" : _allNotifications.Count.ToString();
            NotifNavBadge.IsVisible = _allNotifications.Count > 0;
        }
        bool hasItems = _visibleNotifications.Count > 0;
        NotificationsList.IsVisible = hasItems;
        EmptyStatePanel.IsVisible = !hasItems;
    }

    private void UpdateEmptyStates()
    {
        if (SmsList is not null && SmsEmptyState is not null)
        {
            bool has = _smsMessages.Count > 0;
            SmsList.IsVisible = has;
            SmsEmptyState.IsVisible = !has;
        }
        if (CallHistoryList is not null && CallsEmptyState is not null)
        {
            bool has = _callHistory.Count > 0;
            CallHistoryList.IsVisible = has;
            CallsEmptyState.IsVisible = !has;
        }
        if (ContactsList is not null && ContactsEmptyState is not null)
        {
            bool has = _visibleContacts.Count > 0;
            ContactsList.IsVisible = has;
            ContactsEmptyState.IsVisible = !has;
        }
        if (PhotosScrollViewer is not null && PhotosEmptyState is not null)
        {
            bool has = _photos.Count > 0;
            PhotosScrollViewer.IsVisible = has;
            PhotosEmptyState.IsVisible = !has;
        }
        if (FilesList is not null && FilesEmptyState is not null)
        {
            bool has = _files.Count > 0;
            FilesList.IsVisible = has;
            FilesEmptyState.IsVisible = !has;
        }
        if (AppsScrollViewer is not null && AppsEmptyState is not null)
        {
            bool has = _visibleApps.Count > 0;
            AppsScrollViewer.IsVisible = has;
            AppsEmptyState.IsVisible = !has;
        }
        if (ClipboardHistoryList is not null && ClipboardEmptyState is not null)
        {
            bool has = _clipboardHistory.Count > 0;
            ClipboardHistoryList.IsVisible = has;
            ClipboardEmptyState.IsVisible = !has;
        }
    }

    private void OnSearchChanged(object? sender, TextChangedEventArgs e) => RefreshNotificationFilter();

    private async void OnNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (NotificationsView is null || MessagesView is null || CallsView is null ||
            PhotosView is null || FilesView is null || AppsView is null || ClipboardView is null ||
            SettingsView is null)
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
        ClipboardView.IsVisible = tag == "clipboard";
        SettingsView.IsVisible = tag == "settings";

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
        else if (tag == "apps")
        {
            _ = RefreshAdbStatusAsync();
            if (_allApps.Count == 0)
            {
                await _server.RequestAppsAsync();
            }
        }
        else if (tag == "settings")
        {
            UpdateAdbIpHint();
            _ = RefreshAdbStatusAsync();
        }
    }

    private async void SetDesktopClipboardAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _lastClipboardText = text;
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
        AddClipboardHistory(text);
        StatusLogText.Text = $"Clipboard synced from phone ({text.Length} chars)";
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

    private void OnReplyKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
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

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SearchBox?.Focus();
            e.Handled = true;
        }
    }

    private void OnThemeComboChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        string theme = (ThemeCombo?.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";
        _settings.Theme = theme;
        _settings.Save();
        ApplyTheme(theme);
    }

    private void OnTraySettingChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents || MinimizeToTrayToggle is null) return;
        _settings.MinimizeToTrayOnClose = MinimizeToTrayToggle.IsChecked == true;
        _settings.Save();
    }

    private void OnNotificationModeChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents || NativeNotificationsToggle is null) return;
        _settings.UseNativeNotifications = NativeNotificationsToggle.IsChecked == true;
        _settings.Save();
        StatusLogText.Text = _settings.UseNativeNotifications
            ? "Notifications: native desktop (notify-send)"
            : "Notifications: in-app floating popup";
    }

    private void OnScrcpyCurtainChanged(object? sender, RoutedEventArgs e) => SaveScrcpyPresets();
    private void OnScrcpyComboChanged(object? sender, SelectionChangedEventArgs e) => SaveScrcpyPresets();

    private void SaveScrcpyPresets()
    {
        if (_suppressSettingsEvents) return;
        if (ScrcpyCurtainToggle is not null) _settings.ScrcpyCurtain = ScrcpyCurtainToggle.IsChecked == true;
        if (ScrcpyAudioCombo is not null) _settings.ScrcpyAudioIndex = ScrcpyAudioCombo.SelectedIndex;
        if (ScrcpyBitrateCombo is not null) _settings.ScrcpyBitrateIndex = ScrcpyBitrateCombo.SelectedIndex;
        if (ScrcpyFpsCombo is not null) _settings.ScrcpyFpsIndex = ScrcpyFpsCombo.SelectedIndex;
        if (ScrcpyDisplayCombo is not null) _settings.ScrcpyDisplayIndex = ScrcpyDisplayCombo.SelectedIndex;
        _settings.Save();
    }

    private void OnSaveRelayUrl(object? sender, RoutedEventArgs e)
    {
        string url = RelayUrlBox?.Text?.Trim() ?? string.Empty;
        if (_server.ConfigureRelay(url))
        {
            _settings.RelayUrl = url;
            _settings.Save();
        }
    }

    private void OnToggleTheme(object? sender, RoutedEventArgs e)
    {
        string next = RequestedThemeVariant == ThemeVariant.Dark ? "light" : "dark";
        _settings.Theme = next;
        _settings.Save();
        ApplyTheme(next);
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
        UpdateEmptyStates();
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
            if (!_suppressSettingsEvents)
            {
                _settings.PhotoSizeIndex = PhotoSizeCombo.SelectedIndex;
                _settings.Save();
            }
        }
    }

    private async void OnPhotoLimitChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PhotoLimitCombo?.SelectedItem is ComboBoxItem item && item.Tag is string lim && int.TryParse(lim, out int val))
        {
            _photoLimit = val;
            if (!_suppressSettingsEvents)
            {
                _settings.PhotoLimitIndex = PhotoLimitCombo.SelectedIndex;
                _settings.Save();
            }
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
        UpdateEmptyStates();
        StatusLogText.Text = $"Loaded {_photos.Count} recent photos";
    }

    private void OnPreviewPhoto(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id) return;
        var photo = _photos.FirstOrDefault(p => p.Id == id);
        if (photo is null || PhotoPreviewOverlay is null || PhotoPreviewImage is null || PhotoPreviewTitle is null) return;
        _previewPhotoId = photo.Id;
        PhotoPreviewTitle.Text = photo.Name;
        PhotoPreviewImage.Source = photo.ThumbnailBitmap;
        PhotoPreviewOverlay.IsVisible = true;
    }

    private void OnClosePhotoPreview(object? sender, RoutedEventArgs e)
    {
        if (PhotoPreviewOverlay is not null)
        {
            PhotoPreviewOverlay.IsVisible = false;
        }
        _previewPhotoId = null;
    }

    private async void OnSavePreviewedPhoto(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_previewPhotoId))
        {
            await _server.RequestFullPhotoAsync(_previewPhotoId);
        }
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
        UpdateEmptyStates();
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
        UpdateEmptyStates();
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

    private async void HandleCallEvent(CallEventModel ev)
    {
        if (ev.State is "ringing" or "offhook")
        {
            ActiveCallBanner.IsVisible = true;
            ActiveCallStateText.Text = ev.State == "ringing" ? "Incoming Call" : "In Call";
            ActiveCallCallerText.Text = string.IsNullOrWhiteSpace(ev.Number) && string.IsNullOrWhiteSpace(ev.CallerName)
                ? (ev.State == "ringing" ? "Incoming call on phone" : "Call in progress")
                : ev.DisplayCaller;
        }
        else
        {
            ActiveCallBanner.IsVisible = false;
            await Task.Delay(700);
            await _server.RequestCallLogAsync();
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
        _allApps.AddRange(apps.OrderBy(a => a.DisplayLabel, StringComparer.OrdinalIgnoreCase));
        RefreshAppFilter();
        PopulateMuteAppsList();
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
                app.DisplayLabel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                app.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _visibleApps.Add(app);
            }
        }
        UpdateEmptyStates();
    }

    private void UpdateAdbIpHint()
    {
        if (AdbPairingIpText is null) return;
        AdbPairingIpText.Text = string.IsNullOrEmpty(_server.PeerIpAddress)
            ? "Phone IP: connect phone first (or enable USB debugging and run adb tcpip 5555)"
            : $"Phone IP: {_server.PeerIpAddress} — enter pairing port & 6-digit code from Developer options → Wireless debugging";
    }

    private async void OnCheckAdbStatus(object? sender, RoutedEventArgs e)
    {
        await RefreshAdbStatusAsync();
    }

    private async Task<bool> RefreshAdbStatusAsync()
    {
        var (ok, summary) = await Task.Run(() =>
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "adb",
                    Arguments = "devices",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                if (p is null) return (false, "ADB unavailable");
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(l => !l.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var ready = lines.FirstOrDefault(l => l.EndsWith("\tdevice", StringComparison.Ordinal));
                if (ready is not null)
                {
                    string id = ready.Split('\t')[0];
                    return (true, $"ADB: Connected ({id})");
                }
                if (lines.Count > 0)
                {
                    return (false, $"ADB: {lines[0]}");
                }
                return (false, "ADB: Not connected");
            }
            catch (Exception ex)
            {
                return (false, $"ADB error: {ex.Message}");
            }
        });
        if (AdbStatusText is not null) AdbStatusText.Text = summary;
        if (AdbSettingsStatusText is not null) AdbSettingsStatusText.Text = summary;
        return ok;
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
        await RefreshAdbStatusAsync();
        StatusLogText.Text = string.IsNullOrEmpty(_server.PeerIpAddress)
            ? "Enabled ADB TCP/IP (5555)"
            : $"Wireless ADB ready ({_server.PeerIpAddress}:5555)";
    }

    private async void OnLaunchAndroidApp(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string pkg) return;
        string adbConnectMsg = string.Empty;
        if (!string.IsNullOrEmpty(_server.PeerIpAddress))
        {
            adbConnectMsg = await Task.Run(() =>
            {
                try
                {
                    using var conn = Process.Start(new ProcessStartInfo
                    {
                        FileName = "adb",
                        Arguments = $"connect {_server.PeerIpAddress}:5555",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    if (conn is null) return string.Empty;
                    string outText = conn.StandardOutput.ReadToEnd();
                    string errText = conn.StandardError.ReadToEnd();
                    conn.WaitForExit(3000);
                    return string.IsNullOrWhiteSpace(errText) ? outText.Trim() : errText.Trim();
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            });
        }
        try
        {
            string scrcpyArgs = BuildScrcpyArgs(pkg);
            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "scrcpy",
                Arguments = scrcpyArgs,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (proc is null)
            {
                StatusLogText.Text = "Failed to start scrcpy process";
                return;
            }

            StatusLogText.Text = $"Starting {pkg} via scrcpy...";
            bool exitedEarly = await Task.Run(() => proc.WaitForExit(900));
            if (exitedEarly && proc.ExitCode != 0)
            {
                string stderr = await proc.StandardError.ReadToEndAsync();
                string stdout = await proc.StandardOutput.ReadToEndAsync();
                string detail = !string.IsNullOrWhiteSpace(stderr) ? stderr : stdout;
                string firstErr = detail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase))
                    ?? detail.Trim();
                if (string.IsNullOrWhiteSpace(firstErr))
                {
                    firstErr = !string.IsNullOrWhiteSpace(adbConnectMsg)
                        ? adbConnectMsg
                        : $"scrcpy exited with code {proc.ExitCode}";
                }
                StatusLogText.Text = $"scrcpy failed: {firstErr}";
                await RefreshAdbStatusAsync();
                proc.Dispose();
                return;
            }

            StatusLogText.Text = $"Streaming {pkg}";
            await RefreshAdbStatusAsync();
        }
        catch
        {
            StatusLogText.Text = "scrcpy not found — install with: sudo pacman -S scrcpy (Arch) or winget install Genymobile.scrcpy";
        }
    }

    private async void OnRingPhone(object? sender, RoutedEventArgs e)
    {
        await _server.SendRingPhoneAsync(12);
        StatusLogText.Text = "Ringing phone for 12 seconds";
    }

    private async void OnVolumeSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolumeSlider) return;
        int vol = (int)Math.Round(e.NewValue);
        if (vol == _lastSentVolume) return;
        _lastSentVolume = vol;
        await _server.SendSetVolumeAsync(vol);
    }

    private void ApplyMediaState(MediaStateModel media)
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
            var old = AlbumArtImage.Source as IDisposable;
            AlbumArtImage.Source = !string.IsNullOrEmpty(media.AlbumArtBase64)
                ? DecodeBitmap(media.AlbumArtBase64)
                : null;
            old?.Dispose();
        }
    }

    private async void OnClipboardPollTick(object? sender, EventArgs e)
    {
        if (!_clipboardWatchEnabled) return;
        try
        {
            var clipboard = GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
            string? text = await clipboard.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text) || text == _lastClipboardText) return;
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
        _clipboardHistory.Insert(0, new ClipboardHistoryItem { Text = text });
        while (_clipboardHistory.Count > 10)
        {
            _clipboardHistory.RemoveAt(_clipboardHistory.Count - 1);
        }
        UpdateEmptyStates();
    }

    private void OnClearClipboardHistory(object? sender, RoutedEventArgs e)
    {
        _clipboardHistory.Clear();
        UpdateEmptyStates();
        StatusLogText.Text = "Clipboard history cleared";
    }

    private async void OnClipboardWatchToggled(object? sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents || ClipboardWatchToggle is null) return;
        _clipboardWatchEnabled = ClipboardWatchToggle.IsChecked == true;
        _settings.ClipboardWatchEnabled = _clipboardWatchEnabled;
        _settings.Save();
        await _server.SendClipboardWatchAsync(_clipboardWatchEnabled);
        StatusLogText.Text = _clipboardWatchEnabled ? "Auto clipboard sync enabled" : "Auto clipboard sync paused";
    }

    private async void OnCopyHistoryItem(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string text)
        {
            SetDesktopClipboardAsync(text);
            await _server.SendClipboardAsync(text);
            var original = btn.Content;
            btn.Content = "Copied!";
            await Task.Delay(1200);
            btn.Content = original;
        }
    }

    private async void OnCallsTabClick(object? sender, RoutedEventArgs e)
    {
        CallHistoryPanel.IsVisible = true;
        ContactsPanel.IsVisible = false;
        CallsTabButton.Background = GetThemeBrush("Accent", Color.FromRgb(79, 140, 255));
        CallsTabButton.Foreground = Brushes.White;
        ContactsTabButton.Background = GetThemeBrush("Chip.Background", Color.FromRgb(35, 42, 56));
        ContactsTabButton.Foreground = GetThemeBrush("Text.Primary", Colors.LightGray);
        if (_callHistory.Count == 0)
        {
            await _server.RequestCallLogAsync();
        }
    }

    private async void OnContactsTabClick(object? sender, RoutedEventArgs e)
    {
        CallHistoryPanel.IsVisible = false;
        ContactsPanel.IsVisible = true;
        ContactsTabButton.Background = GetThemeBrush("Accent", Color.FromRgb(79, 140, 255));
        ContactsTabButton.Foreground = Brushes.White;
        CallsTabButton.Background = GetThemeBrush("Chip.Background", Color.FromRgb(35, 42, 56));
        CallsTabButton.Foreground = GetThemeBrush("Text.Primary", Colors.LightGray);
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

    private void OnContactSearchChanged(object? sender, TextChangedEventArgs e) => RefreshContactsFilter();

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
        UpdateEmptyStates();
    }

    private async void OnCallContact(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string number && !string.IsNullOrWhiteSpace(number))
        {
            DialNumberBox.Text = number;
            await _server.SendCallActionAsync("dial", number);
            StatusLogText.Text = $"Calling {number} on phone";
        }
    }

    private async void OnCaptureCameraPhoto(object? sender, RoutedEventArgs e)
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

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnWindowDrop(object? sender, DragEventArgs e)
    {
        var items = e.Data.GetFiles();
        if (items is null) return;
        foreach (var item in items)
        {
            string? path = item.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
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
        }
    }

    private void PopulateMuteAppsList()
    {
        if (MuteAppsPanel is null) return;
        MuteAppsPanel.Children.Clear();
        foreach (var app in _allApps)
        {
            MuteAppsPanel.Children.Add(new CheckBox
            {
                Content = $"{app.DisplayLabel} ({app.PackageName})",
                Tag = app.PackageName,
                IsChecked = _mutedApps.Contains(app.PackageName),
            });
        }
    }

    private async void OnApplyMuteList(object? sender, RoutedEventArgs e)
    {
        if (MuteAppsPanel is null) return;
        _mutedApps.Clear();
        foreach (var child in MuteAppsPanel.Children)
        {
            if (child is CheckBox cb && cb.IsChecked == true && cb.Tag is string pkg)
            {
                _mutedApps.Add(pkg);
            }
        }
        _settings.MutedApps = _mutedApps.ToList();
        _settings.Save();
        await _server.SendMutedAppsAsync(_mutedApps);
        StatusLogText.Text = $"Muted {_mutedApps.Count} app(s) from mirroring notifications";
    }

    private async void OnAdbPair(object? sender, RoutedEventArgs e)
    {
        string port = AdbPairPortBox?.Text?.Trim() ?? string.Empty;
        string code = AdbPairCodeBox?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(port) || string.IsNullOrEmpty(code) || string.IsNullOrEmpty(_server.PeerIpAddress))
        {
            StatusLogText.Text = "Enter pairing port, 6-digit code, and ensure phone is connected";
            return;
        }
        string ip = _server.PeerIpAddress;
        string output = await Task.Run(() =>
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "adb",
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
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        });
        StatusLogText.Text = $"ADB pair: {output.Trim()}";
    }

    private string BuildScrcpyArgs(string pkg)
    {
        var args = new List<string>();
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
        if (ScrcpyCurtainToggle?.IsChecked == true)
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
            case "off":
                args.Add("--no-audio");
                break;
            case "both":
                args.Add("--audio-source=playback");
                args.Add("--audio-dup");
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
