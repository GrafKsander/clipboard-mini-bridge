using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Border = System.Windows.Controls.Border;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using MessageBox = ClipboardMiniBridge.MaterialMessageBox;
using System.Windows.Media.Imaging;
using ClipboardMiniBridge.Models;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge;

public partial class MainWindow : Window
{
    private Brush NavigationSelectedBackground => (Brush)FindResource("AccentSurfaceBrush");
    private Brush NavigationSelectedForeground => (Brush)FindResource("AccentBrush");
    private Brush NavigationDefaultBackground => Brushes.Transparent;
    private Brush NavigationDefaultForeground => (Brush)FindResource("SecondaryTextBrush");

    private readonly ObservableCollection<ClipboardHistoryItemViewModel> _historyItems = new();
    private readonly ObservableCollection<DiscoveredDevice> _availableDevices = new();
    private readonly ObservableCollection<DiscoveredDevice> _connectedDevices = new();
    private readonly ObservableCollection<TrustedDeviceRecord> _savedDevices = new();
    private string? _selectedDeviceId;
    private bool _isLoadingDeviceSettings;
    private DeviceDiscoveryService? _deviceDiscovery;
    private AppSettings _settings = new();
    private ClipboardHistoryStore? _historyStore;
    private ClipboardCaptureService? _clipboardCapture;
    private ClipboardContentType? _activeFilter;
    private bool _showPinnedOnly;
    private bool _allowClose;
    private bool _isInitializingSettings;

    public MainWindow()
    {
        InitializeComponent();
        HistoryItemsControl.ItemsSource = _historyItems;
        AvailableDevicesItemsControl.ItemsSource = _availableDevices;
        ConnectedDevicesItemsControl.ItemsSource = _connectedDevices;
        SavedDevicesItemsControl.ItemsSource = _savedDevices;
        LoadWindowSettings();
        LocalizationService.SetLanguageMode(_settings.LanguageMode);
        LocalizationService.ApplyToWindow(this);
        InitializeSettingsControls();

        try
        {
            _historyStore = new ClipboardHistoryStore(
                _settings.ClipboardHistoryLimit,
                _settings.ClipboardHistoryRetentionDays);
            RefreshHistory();
            _clipboardCapture = new ClipboardCaptureService(this);
            _clipboardCapture.ClipboardChanged += OnClipboardChanged;
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось открыть локальную историю буфера обмена. Исходные данные не были перезаписаны.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        LocalizationService.LanguageChanged += LocalizationService_LanguageChanged;
        Loaded += MainWindow_Loaded;
        Deactivated += MainWindow_Deactivated;
        Closed += MainWindow_Closed;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        LocationChanged += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
            {
                _settings.WindowLeft = Left;
                _settings.WindowTop = Top;
            }
        };
    }

    public bool AllowClose
    {
        get => _allowClose;
        set => _allowClose = value;
    }

    private static SolidColorBrush CreateBrush(string color) =>
        new((Color)ColorConverter.ConvertFromString(color));

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _clipboardCapture?.Start();
        ScheduleLocalizationRefresh();

        if (_deviceDiscovery is null &&
            System.Windows.Application.Current is App app &&
            app.DeviceIdentity is not null)
        {
            try
            {
                _deviceDiscovery = new DeviceDiscoveryService(app.DeviceIdentity);
                _deviceDiscovery.IsImagePluginEnabledForDevice = deviceId =>
                    Dispatcher.CheckAccess()
                        ? _settings.GetSettingsForDevice(deviceId).ImagePluginEnabled
                        : Dispatcher.Invoke(() => _settings.GetSettingsForDevice(deviceId).ImagePluginEnabled);
                _deviceDiscovery.DeviceDiscovered += OnDeviceDiscovered;
                _deviceDiscovery.DeviceUnavailable += OnDeviceUnavailable;
                _deviceDiscovery.ClipboardTextPacketReceived += OnClipboardTextPacketReceived;
                _deviceDiscovery.ClipboardImagePacketReceived += OnClipboardImagePacketReceived;
                _deviceDiscovery.StatusChanged += OnDiscoveryStatusChanged;
                _deviceDiscovery.PairingRequestReceived += OnPairingRequestReceived;
                _deviceDiscovery.PairingStateChanged += OnPairingStateChanged;
                _deviceDiscovery.Start();
                RefreshSavedDevices();
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    this,
                    $"Не удалось загрузить список доверенных устройств. Существующие данные не изменены.\n\n{exception.Message}",
                    "Clipboard Mini Bridge — сопряжение",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        LocalizationService.LanguageChanged -= LocalizationService_LanguageChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;

        if (_deviceDiscovery is not null)
        {
            _deviceDiscovery.DeviceDiscovered -= OnDeviceDiscovered;
            _deviceDiscovery.DeviceUnavailable -= OnDeviceUnavailable;
            _deviceDiscovery.ClipboardTextPacketReceived -= OnClipboardTextPacketReceived;
            _deviceDiscovery.ClipboardImagePacketReceived -= OnClipboardImagePacketReceived;
            _deviceDiscovery.StatusChanged -= OnDiscoveryStatusChanged;
            _deviceDiscovery.PairingRequestReceived -= OnPairingRequestReceived;
            _deviceDiscovery.PairingStateChanged -= OnPairingStateChanged;
            _deviceDiscovery.Dispose();
            _deviceDiscovery = null;
        }

        if (_clipboardCapture is not null)
        {
            _clipboardCapture.ClipboardChanged -= OnClipboardChanged;
            _clipboardCapture.Dispose();
            _clipboardCapture = null;
        }
    }

    private void OnClipboardChanged(CapturedClipboardContent captured)
    {
        if (captured.Text is not null)
        {
            try
            {
                _historyStore?.AddText(captured.Text, "Этот компьютер", isSensitive: captured.IsSensitive);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                DiscoveryDiagnosticLog.Record($"Could not save local text history: {exception.Message}");
            }

            SendTextToEnabledPeers(captured);
        }
        else if (captured.ImagePng is { Length: > 0 } imageBytes)
        {
            try
            {
                using var stream = new MemoryStream(imageBytes, writable: false);
                _historyStore?.AddImage(stream, "image/png", "Этот компьютер");
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                DiscoveryDiagnosticLog.Record($"Could not save local image history: {exception.Message}");
            }

            SendImageToEnabledPeers(
                imageBytes,
                automatic: true,
                captureEventId: captured.EventId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        try
        {
            RefreshHistory();
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DiscoveryDiagnosticLog.Record($"Could not refresh local clipboard history: {exception.Message}");
        }
    }

    private void SendImageToEnabledPeers(
        byte[] imageBytes,
        bool automatic,
        string? captureEventId = null)
    {
        if (_deviceDiscovery is null)
        {
            return;
        }

        foreach (var device in _connectedDevices.ToArray())
        {
            var settings = _settings.GetSettingsForDevice(device.DeviceId);
            if (!settings.ImagePluginEnabled ||
                (automatic && !settings.ImageAutoShareEnabled) ||
                imageBytes.LongLength > settings.MaxImageSizeMB * 1024L * 1024L)
            {
                continue;
            }

            DiscoveryDiagnosticLog.Record(
                $"Image send requested: captureEvent={captureEventId ?? "untracked"}, " +
                $"peer='{device.Name}' ({device.DeviceId}), bytes={imageBytes.Length}, automatic={automatic}.");
            _ = _deviceDiscovery.SendClipboardImageAsync(
                device.DeviceId, imageBytes, "image/png", captureEventId);
        }
    }

    private void OnClipboardImagePacketReceived(DiscoveredDevice device, ClipboardImagePacket packet)
    {
        Dispatcher.InvokeAsync(() =>
        {
            var settings = _settings.GetSettingsForDevice(device.DeviceId);
            if (!settings.ImagePluginEnabled || _clipboardCapture is null)
            {
                return;
            }

            var currentImage = _clipboardCapture.GetCurrentImageSnapshot();
            if (currentImage is not null &&
                currentImage.AsSpan().SequenceEqual(packet.ImageBytes))
            {
                return;
            }

            try
            {
                _clipboardCapture.SetImage(packet.ImageBytes);
                using var stream = new MemoryStream(packet.ImageBytes, writable: false);
                _historyStore?.AddImage(
                    stream,
                    packet.MimeType,
                    device.Name,
                    device.DeviceId);
                RefreshHistory();
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                DiscoveryDiagnosticLog.Record($"Could not apply received clipboard image from '{device.Name}': {exception.Message}");
            }
        });
    }

    private void SendTextToEnabledPeers(CapturedClipboardContent captured)
    {
        if (captured.Text is not null)
        {
            SendTextToEnabledPeers(captured.Text, captured.IsSensitive);
        }
    }

    private void SendTextToEnabledPeers(string text, bool isSensitive)
    {
        if (_deviceDiscovery is null)
        {
            return;
        }

        foreach (var device in _connectedDevices.ToArray())
        {
            var settings = _settings.GetSettingsForDevice(device.DeviceId);
            if (!settings.TextPluginEnabled ||
                !settings.TextAutoShareEnabled ||
                (isSensitive && !settings.SendPasswords))
            {
                continue;
            }

            _ = _deviceDiscovery.SendClipboardTextAsync(device.DeviceId, text);
        }
    }

    private void OnClipboardTextPacketReceived(DiscoveredDevice device, ClipboardTextPacket packet)
    {
        Dispatcher.InvokeAsync(() =>
        {
            var settings = _settings.GetSettingsForDevice(device.DeviceId);
            if (!settings.TextPluginEnabled || _clipboardCapture is null)
            {
                return;
            }

            var current = _clipboardCapture.GetCurrentTextSnapshot();
            var isConnectPacket = packet.Type == ClipboardTextProtocol.ClipboardConnectPacketType;
            var timestamp = packet.TimestampUnixMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            if (isConnectPacket &&
                (packet.TimestampUnixMs is null or 0 ||
                 (current is not null && timestamp < current.Value.TimestampUnixMs)))
            {
                DiscoveryDiagnosticLog.Record(
                    $"Ignored stale/unknown clipboard.connect from '{device.Name}': incoming={packet.TimestampUnixMs}, local={current?.TimestampUnixMs}.");
                return;
            }

            if (current is not null &&
                string.Equals(current.Value.Text, packet.Content, StringComparison.Ordinal))
            {
                if (isConnectPacket)
                {
                    _clipboardCapture.UpdateCurrentTextTimestamp(timestamp);
                }
                return;
            }

            try
            {
                _clipboardCapture.SetText(packet.Content, timestamp);
                _historyStore?.AddText(
                    packet.Content,
                    device.Name,
                    device.DeviceId,
                    DateTimeOffset.FromUnixTimeMilliseconds(timestamp));
                RefreshHistory();
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                DiscoveryDiagnosticLog.Record(
                    $"Could not apply received clipboard text from '{device.Name}': {exception.Message}");
            }
        });
    }

    private async Task SendConnectClipboardToDeviceAsync(string deviceId)
    {
        if (_deviceDiscovery is null || _clipboardCapture is null)
        {
            return;
        }

        var settings = _settings.GetSettingsForDevice(deviceId);
        if (!settings.TextPluginEnabled || !settings.TextAutoShareEnabled)
        {
            return;
        }

        var snapshot = _clipboardCapture.GetCurrentTextSnapshot();
        if (snapshot is null ||
            (snapshot.Value.IsSensitive && !settings.SendPasswords))
        {
            return;
        }

        await _deviceDiscovery.SendClipboardTextAsync(
            deviceId,
            snapshot.Value.Text,
            isConnectPacket: true,
            timestampUnixMs: snapshot.Value.TimestampUnixMs);
    }

    private DevicePluginSettings GetEditableDeviceSettings(string deviceId)
    {
        var current = _settings.GetSettingsForDevice(deviceId);
        return new DevicePluginSettings
        {
            TextPluginEnabled = current.TextPluginEnabled,
            TextAutoShareEnabled = current.TextAutoShareEnabled,
            SendPasswords = current.SendPasswords,
            ImagePluginEnabled = current.ImagePluginEnabled,
            ImageAutoShareEnabled = current.ImageAutoShareEnabled,
            MaxImageSizeMB = current.MaxImageSizeMB
        };
    }

    private void RefreshHistory()
    {
        if (_historyStore is null)
        {
            return;
        }

        var allEntries = _historyStore.GetAll();
        IEnumerable<ClipboardHistoryEntry> filtered = allEntries;

        if (_showPinnedOnly)
        {
            filtered = filtered.Where(entry => entry.IsPinned);
        }

        if (_activeFilter is ClipboardContentType contentType)
        {
            filtered = filtered.Where(entry => entry.ContentType == contentType);
        }

        var visibleEntries = filtered.ToArray();
        _historyItems.Clear();

        foreach (var entry in visibleEntries)
        {
            _historyItems.Add(new ClipboardHistoryItemViewModel(entry, LoadImagePreview(entry)));
        }

        ClearHistoryButton.IsEnabled = allEntries.Count > 0;
        EmptyHistoryPanel.Visibility = visibleEntries.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (allEntries.Count == 0)
        {
            EmptyHistoryTitle.Text = LocalizationService.T("История пока пуста");
            EmptyHistoryDescription.Text =
                LocalizationService.T("Здесь будут появляться скопированные тексты и изображения. История хранится локально на этом компьютере.");
        }
        else
        {
            EmptyHistoryTitle.Text = LocalizationService.T("Нет записей по выбранным условиям");
            EmptyHistoryDescription.Text =
                LocalizationService.T("Попробуйте переключить вкладку или фильтр, чтобы увидеть другие записи.");
        }

        ScheduleLocalizationRefresh();
    }

    private ImageSource? LoadImagePreview(ClipboardHistoryEntry entry)
    {
        if (_historyStore is null || entry.ContentType != ClipboardContentType.Image)
        {
            return null;
        }

        var path = _historyStore.GetImagePath(entry);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 280;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (
            exception is IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_historyStore is null || _historyStore.GetAll().Count == 0)
        {
            return;
        }

        var confirmation = ShowClearHistoryDialog();
        if (!confirmation.Confirmed)
        {
            return;
        }

        try
        {
            _historyStore.Clear(includePinned: confirmation.IncludePinned);
            RefreshHistory();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            ShowHistoryStorageError(exception);
        }
    }

    private (bool Confirmed, bool IncludePinned) ShowClearHistoryDialog() =>
        MaterialMessageBox.ShowClearHistory(this);

    private void HistoryCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not Border card || !TryCopyHistoryItem(card))
        {
            return;
        }

        if (card.DataContext is ClipboardHistoryItemViewModel item)
        {
            if (item.Entry.ContentType == ClipboardContentType.Text &&
                item.Entry.TextContent is not null)
            {
                SendTextToEnabledPeers(item.Entry.TextContent, item.Entry.IsSensitive);
            }
            else if (item.Entry.ContentType == ClipboardContentType.Image &&
                     _historyStore is not null)
            {
                var imagePath = _historyStore.GetImagePath(item.Entry);
                if (imagePath is not null && File.Exists(imagePath))
                {
                    try
                    {
                        SendImageToEnabledPeers(
                            File.ReadAllBytes(imagePath),
                            automatic: false,
                            captureEventId: $"history-copy-{Guid.NewGuid():N}");
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException)
                    {
                        DiscoveryDiagnosticLog.Record($"Could not send image history item: {exception.Message}");
                    }
                }
            }
        }

        var pulse = new DoubleAnimation
        {
            From = 1.0,
            To = 0.72,
            Duration = TimeSpan.FromMilliseconds(110),
            AutoReverse = true,
            FillBehavior = FillBehavior.Stop
        };
        card.BeginAnimation(UIElement.OpacityProperty, pulse);
    }

    private bool TryCopyHistoryItem(FrameworkElement source)
    {
        if (_historyStore is null || _clipboardCapture is null ||
            source.DataContext is not ClipboardHistoryItemViewModel item)
        {
            return false;
        }

        try
        {
            if (item.Entry.ContentType == ClipboardContentType.Text &&
                item.Entry.TextContent is not null)
            {
                _clipboardCapture.SetText(item.Entry.TextContent, isSensitive: item.Entry.IsSensitive);
                return true;
            }

            var path = _historyStore.GetImagePath(item.Entry);
            if (path is null || !File.Exists(path))
            {
                MessageBox.Show(
                    "Файл изображения для этой записи не найден.",
                    "Clipboard Mini Bridge",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }

            _clipboardCapture.SetImage(File.ReadAllBytes(path));
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(
                $"Не удалось скопировать запись в буфер обмена.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }
    }

    private void PinHistoryItem_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_historyStore is null ||
            (sender as FrameworkElement)?.DataContext is not ClipboardHistoryItemViewModel item)
        {
            return;
        }

        try
        {
            _historyStore.SetPinned(item.Id, !item.Entry.IsPinned);
            RefreshHistory();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            ShowHistoryStorageError(exception);
        }
    }

    private void DeleteHistoryItem_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_historyStore is null ||
            (sender as FrameworkElement)?.DataContext is not ClipboardHistoryItemViewModel item)
        {
            return;
        }

        try
        {
            _historyStore.Delete(item.Id);
            RefreshHistory();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            ShowHistoryStorageError(exception);
        }
    }

    private static void ShowHistoryStorageError(Exception exception)
    {
        MessageBox.Show(
            $"Не удалось сохранить изменения истории буфера обмена.\n\n{exception.Message}",
            "Clipboard Mini Bridge",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void LoadWindowSettings()
    {
        try
        {
            _settings = SettingsStore.Load();
        }
        catch
        {
            _settings = new AppSettings();
        }

        Topmost = _settings.KeepOnTop;
        UpdateTopmostButton();
        ApplyTheme();

        if (_settings.WindowLeft is double left && _settings.WindowTop is double top &&
            left >= SystemParameters.VirtualScreenLeft &&
            top >= SystemParameters.VirtualScreenTop &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height)
        {
            Left = left;
            Top = top;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - Width - 24;
            Top = area.Bottom - Height - 24;
        }

        if (_settings.StartExpanded)
        {
            SetExpandedMode(true);
        }
    }

    private void SaveWindowSettings()
    {
        try
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            _settings.KeepOnTop = Topmost;
            SettingsStore.Save(_settings);
        }
        catch
        {
            // The clipboard panel should remain usable if settings storage is unavailable.
        }
    }

    private void SystemEvents_UserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (_settings.ThemeMode == "System")
        {
            Dispatcher.Invoke(ApplyTheme);
        }
    }

    private void InitializeSettingsControls()
    {
        _isInitializingSettings = true;
        try
        {
            bool actualAutoStart;
            try
            {
                actualAutoStart = AutoStartService.IsEnabled();
            }
            catch
            {
                actualAutoStart = _settings.AutoStartEnabled;
            }

            _settings.AutoStartEnabled = actualAutoStart;
            AutoStartCheckBox.IsChecked = actualAutoStart;
            StartupModeComboBox.SelectedIndex = _settings.StartExpanded ? 1 : 0;
            ThemeComboBox.SelectedIndex = _settings.ThemeMode switch
            {
                "Light" => 1,
                "Dark" => 2,
                _ => 0
            };
            LanguageComboBox.SelectedIndex = _settings.LanguageMode switch
            {
                "ru" => 1,
                "uk" => 2,
                "en" => 3,
                _ => 0
            };
            ApplyTheme();
            LocalizationService.SetLanguageMode(_settings.LanguageMode);
            RefreshLocalizedSettingsComboBoxes();
            LocalizationService.ApplyToWindow(this);
        }
        finally
        {
            _isInitializingSettings = false;
        }
    }

    private void AutoStartCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings || AutoStartCheckBox.IsChecked is not bool enabled)
        {
            return;
        }

        try
        {
            AutoStartService.SetEnabled(enabled);
            _settings.AutoStartEnabled = enabled;
            SaveApplicationSettings();
        }
        catch (Exception exception)
        {
            _isInitializingSettings = true;
            AutoStartCheckBox.IsChecked = !enabled;
            _isInitializingSettings = false;
            MessageBox.Show(
                $"Не удалось изменить автозапуск Windows.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void StartupModeComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || StartupModeComboBox.SelectedIndex < 0)
        {
            return;
        }

        _settings.StartExpanded = StartupModeComboBox.SelectedIndex == 1;
        SaveApplicationSettings();
    }

    private void ThemeComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || ThemeComboBox.SelectedIndex < 0)
        {
            return;
        }

        _settings.ThemeMode = ThemeComboBox.SelectedIndex switch
        {
            1 => "Light",
            2 => "Dark",
            _ => "System"
        };
        ApplyTheme();
        SaveApplicationSettings();
    }

    private void HistoryLimitComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || HistoryLimitComboBox.SelectedIndex < 0) return;

        _settings.ClipboardHistoryLimit = new[] { 5, 10, 25, 50, 100 }[HistoryLimitComboBox.SelectedIndex];
        _historyStore?.ConfigureRetention(
            _settings.ClipboardHistoryLimit,
            _settings.ClipboardHistoryRetentionDays);
        SaveApplicationSettings();
        RefreshHistory();
    }

    private void HistoryRetentionComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || HistoryRetentionComboBox.SelectedIndex < 0) return;

        _settings.ClipboardHistoryRetentionDays =
            new[] { 7, 14, 30, 90, 180, 365, 0 }[HistoryRetentionComboBox.SelectedIndex];
        _historyStore?.ConfigureRetention(
            _settings.ClipboardHistoryLimit,
            _settings.ClipboardHistoryRetentionDays);
        SaveApplicationSettings();
        RefreshHistory();
    }

    private void LanguageComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || LanguageComboBox.SelectedIndex < 0) return;

        _settings.LanguageMode = LanguageComboBox.SelectedIndex switch
        {
            1 => "ru",
            2 => "uk",
            3 => "en",
            _ => "System"
        };

        LocalizationService.SetLanguageMode(_settings.LanguageMode);
        SaveApplicationSettings();
    }

    private void LocalizationService_LanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => LocalizationService_LanguageChanged(sender, e));
            return;
        }

        RefreshLocalizedSettingsComboBoxes();
        RefreshDeviceLanguageBindings();

        // Recreate history item view models so computed labels (for example,
        // the local source name "This computer") are evaluated in the new language.
        RefreshHistory();

        ScheduleLocalizationRefresh();
    }

    private void RefreshLocalizedSettingsComboBoxes()
    {
        var wasInitializing = _isInitializingSettings;
        _isInitializingSettings = true;
        try
        {
            SetLocalizedComboItems(StartupModeComboBox, "Компактное окно", "Большое окно");
            StartupModeComboBox.SelectedIndex = _settings.StartExpanded ? 1 : 0;

            SetLocalizedComboItems(ThemeComboBox, "Автоматически", "Светлая", "Тёмная");
            ThemeComboBox.SelectedIndex = _settings.ThemeMode switch
            {
                "Light" => 1,
                "Dark" => 2,
                _ => 0
            };

            SetLocalizedComboItems(LanguageComboBox, "Автоматически", "Русский", "Українська", "English");
            LanguageComboBox.SelectedIndex = _settings.LanguageMode switch
            {
                "ru" => 1,
                "uk" => 2,
                "en" => 3,
                _ => 0
            };

            SetLocalizedComboItems(
                HistoryLimitComboBox,
                "5 записей", "10 записей", "25 записей", "50 записей", "100 записей");
            HistoryLimitComboBox.SelectedIndex = Array.IndexOf(
                new[] { 5, 10, 25, 50, 100 }, _settings.ClipboardHistoryLimit);
            if (HistoryLimitComboBox.SelectedIndex < 0) HistoryLimitComboBox.SelectedIndex = 4;

            SetLocalizedComboItems(
                HistoryRetentionComboBox,
                "7 дней", "14 дней", "30 дней", "90 дней", "180 дней", "365 дней", "Неограниченно");
            HistoryRetentionComboBox.SelectedIndex = Array.IndexOf(
                new[] { 7, 14, 30, 90, 180, 365, 0 }, _settings.ClipboardHistoryRetentionDays);
            if (HistoryRetentionComboBox.SelectedIndex < 0) HistoryRetentionComboBox.SelectedIndex = 2;
        }
        finally
        {
            _isInitializingSettings = wasInitializing;
        }
    }

    private static void SetLocalizedComboItems(
        System.Windows.Controls.ComboBox comboBox,
        params string[] sourceLabels)
    {
        comboBox.Items.Clear();
        foreach (var sourceLabel in sourceLabels)
        {
            comboBox.Items.Add(new System.Windows.Controls.ComboBoxItem
            {
                Content = LocalizationService.T(sourceLabel)
            });
        }
    }

    private void RefreshDeviceLanguageBindings()
    {
        // A Replace notification is not sufficient for every already-realized
        // ItemsControl DataTemplate. Reset each collection so WPF recreates
        // the device cards and reevaluates the computed Details property.
        var availableDevices = _availableDevices.ToArray();
        _availableDevices.Clear();
        foreach (var device in availableDevices)
        {
            _availableDevices.Add(device with { });
        }

        var connectedDevices = _connectedDevices.ToArray();
        _connectedDevices.Clear();
        foreach (var device in connectedDevices)
        {
            _connectedDevices.Add(device with { });
        }

        if (_selectedDeviceId is not null)
        {
            var selectedDevice = _connectedDevices.FirstOrDefault(
                device => string.Equals(device.DeviceId, _selectedDeviceId, StringComparison.Ordinal));
            if (selectedDevice is not null)
            {
                DeviceDetailsSubtitle.Text = selectedDevice.Details;
            }
        }

        UpdateDevicesUi();
    }

    private void ScheduleLocalizationRefresh()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(ScheduleLocalizationRefresh);
            return;
        }

        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ContextIdle,
            new Action(() => LocalizationService.ApplyToWindow(this)));
    }

    private void ApplyTheme()
    {
        var dark = _settings.ThemeMode switch
        {
            "Dark" => true,
            "Light" => false,
            _ => IsWindowsDarkMode()
        };

        var palette = dark
            ? new Dictionary<string, string>
            {
                ["AppBackgroundBrush"] = "#111827",
                ["SurfaceBrush"] = "#1F2937",
                ["BorderBrush"] = "#374151",
                ["PrimaryTextBrush"] = "#F9FAFB",
                ["BodyTextBrush"] = "#E5E7EB",
                ["SecondaryTextBrush"] = "#CBD5E1",
                ["MutedTextBrush"] = "#94A3B8",
                ["AccentSurfaceBrush"] = "#1E3A8A",
                ["AccentBrush"] = "#BFDBFE",
                ["AccentStrongBrush"] = "#60A5FA",
                ["ChipSurfaceBrush"] = "#374151",
                ["ChipSelectedBrush"] = "#334155",
                ["DividerBrush"] = "#374151",
                ["ScrollbarThumbBrush"] = "#64748B",
                ["ScrollbarHoverBrush"] = "#94A3B8",
                ["ScrollbarDragBrush"] = "#CBD5E1"
            }
            : new Dictionary<string, string>
            {
                ["AppBackgroundBrush"] = "#F8FAFC",
                ["SurfaceBrush"] = "#FFFFFF",
                ["BorderBrush"] = "#E6EAF0",
                ["PrimaryTextBrush"] = "#172033",
                ["BodyTextBrush"] = "#344054",
                ["SecondaryTextBrush"] = "#667085",
                ["MutedTextBrush"] = "#98A2B3",
                ["AccentSurfaceBrush"] = "#EAF1FF",
                ["AccentBrush"] = "#2457C5",
                ["AccentStrongBrush"] = "#2563EB",
                ["ChipSurfaceBrush"] = "#F2F4F7",
                ["ChipSelectedBrush"] = "#E4E7EC",
                ["DividerBrush"] = "#EEF0F3",
                ["ScrollbarThumbBrush"] = "#C7D2E0",
                ["ScrollbarHoverBrush"] = "#98A9BE",
                ["ScrollbarDragBrush"] = "#7187A2"
            };

        foreach (var (key, color) in palette)
        {
            Resources[key] = CreateBrush(color);
        }
    }

    private static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    private void SaveApplicationSettings()
    {
        try
        {
            SettingsStore.Save(_settings);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось сохранить настройки приложения.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void CreateBackupButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = LocalizationService.T("Создать резервную копию"),
            Filter = LocalizationService.T("Резервная копия Clipboard Mini Bridge (*.zip)|*.zip"),
            DefaultExt = ".zip",
            AddExtension = true,
            FileName = $"clipboard-mini-bridge-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            SaveWindowSettings();
            AppBackupService.CreateBackup(dialog.FileName);
            MessageBox.Show(
                "Резервная копия настроек и локальной истории успешно создана.",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось создать резервную копию.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void RestoreBackupButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = LocalizationService.T("Выбрать резервную копию"),
            Filter = LocalizationService.T("Резервная копия Clipboard Mini Bridge (*.zip)|*.zip"),
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var confirmation = MessageBox.Show(
            "Текущие настройки и локальная история будут заменены данными из выбранной копии. Перед заменой приложение автоматически сохранит текущие данные в отдельный ZIP-файл. Продолжить?",
            "Восстановление резервной копии",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            SaveWindowSettings();
            var safetyBackup = AppBackupService.RestoreBackup(dialog.FileName);
            _settings = SettingsStore.Load();
            string? startupWarning = null;
            try
            {
                AutoStartService.SetEnabled(_settings.AutoStartEnabled);
            }
            catch (Exception startupException)
            {
                startupWarning = startupException.Message;
                _settings.AutoStartEnabled = false;
            }

            Topmost = _settings.KeepOnTop;
            UpdateTopmostButton();
            InitializeSettingsControls();
            _historyStore = new ClipboardHistoryStore(
                _settings.ClipboardHistoryLimit,
                _settings.ClipboardHistoryRetentionDays);
            RefreshHistory();
            SaveApplicationSettings();

            var restoreMessage = LocalizationService.T("Данные восстановлены. Предыдущая версия сохранена отдельно:\n") + safetyBackup;
            if (startupWarning is not null)
            {
                restoreMessage += $"\n\n{LocalizationService.T("Не удалось восстановить параметр автозапуска Windows: ")}{startupWarning}";
            }

            MessageBox.Show(
                restoreMessage,
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                startupWarning is null ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось восстановить резервную копию. Исходные данные по возможности сохранены.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void SaveDiscoveryLogButton_Click(object sender, RoutedEventArgs e)
    {
        var sourcePath = DiscoveryDiagnosticLog.LogFilePath;
        if (!File.Exists(sourcePath))
        {
            MessageBox.Show(
                "Журнал пока пуст. Запустите приложение и дождитесь попытки обнаружения устройств.",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = LocalizationService.T("Сохранить журнал сетевого обнаружения"),
            Filter = LocalizationService.T("Текстовый журнал (*.log;*.txt)|*.log;*.txt"),
            DefaultExt = ".log",
            AddExtension = true,
            FileName = $"clipboard-mini-bridge-discovery-{DateTime.Now:yyyyMMdd-HHmmss}.log"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.Copy(sourcePath, dialog.FileName, overwrite: true);
            MessageBox.Show(
                "Журнал диагностики сохранён.",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось сохранить журнал диагностики.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OpenGitHubButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://github.com/GrafKsander/clipboard-mini-bridge",
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось открыть страницу проекта.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        // Only compact mode behaves like a dismissible palette. Checking the
        // physical mouse button distinguishes an outside click from Alt+Tab.
        if (Width >= 700 || !IsVisible || !IsLeftMouseButtonDown())
        {
            return;
        }

        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() =>
            {
                if (!IsVisible || Width >= 700 || OwnedWindows.Count > 0)
                {
                    return;
                }

                var cursor = System.Windows.Forms.Cursor.Position;
                var topLeft = PointToScreen(new System.Windows.Point(0, 0));
                var bottomRight = PointToScreen(new System.Windows.Point(ActualWidth, ActualHeight));
                var cursorInsideWindow =
                    cursor.X >= topLeft.X && cursor.X <= bottomRight.X &&
                    cursor.Y >= topLeft.Y && cursor.Y <= bottomRight.Y;

                if (!cursorInsideWindow)
                {
                    SaveWindowSettings();
                    Hide();
                }
            }));
    }

    private static bool IsLeftMouseButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        SaveWindowSettings();
        Hide();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void TopmostButton_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        _settings.KeepOnTop = Topmost;
        UpdateTopmostButton();
        SaveWindowSettings();
    }

    private void UpdateTopmostButton()
    {
        TopmostButton.Opacity = Topmost ? 1.0 : 0.58;
        TopmostButton.ToolTip = LocalizationService.T(Topmost
            ? "Открепить от остальных окон"
            : "Закрепить поверх остальных окон");
    }

    private void WindowModeButton_Click(object sender, RoutedEventArgs e)
    {
        SetExpandedMode(Width < 700);
    }

    private void SetExpandedMode(bool expanded)
    {
        var area = SystemParameters.WorkArea;
        var centerX = Left + Width / 2;
        var centerY = Top + Height / 2;

        MainLayoutGrid.ColumnDefinitions.Clear();
        MainLayoutGrid.RowDefinitions.Clear();

        if (expanded)
        {
            Width = 980;
            Height = 700;
            MinWidth = 820;
            MinHeight = 600;
            MaxWidth = double.PositiveInfinity;
            MaxHeight = double.PositiveInfinity;
            ResizeMode = ResizeMode.CanResize;

            MainLayoutGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(172) });
            MainLayoutGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            MainLayoutGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(62) });
            MainLayoutGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            MainLayoutGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(0) });

            System.Windows.Controls.Grid.SetRow(NavigationPanel, 1);
            System.Windows.Controls.Grid.SetColumn(NavigationPanel, 0);
            System.Windows.Controls.Grid.SetColumnSpan(NavigationPanel, 1);
            NavigationPanel.Width = 172;
            NavigationPanel.CornerRadius = new CornerRadius(0, 0, 0, 18);
            NavigationPanel.BorderThickness = new Thickness(0, 0, 1, 0);
            NavigationPanel.Padding = new Thickness(10, 14, 10, 14);

            NavigationItemsGrid.ColumnDefinitions.Clear();
            NavigationItemsGrid.RowDefinitions.Clear();
            NavigationItemsGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < 3; i++)
            {
                NavigationItemsGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
            }

            var buttons = new[] { BufferNavigationButton, DevicesNavigationButton, SettingsNavigationButton };
            for (var i = 0; i < buttons.Length; i++)
            {
                System.Windows.Controls.Grid.SetRow(buttons[i], i);
                System.Windows.Controls.Grid.SetColumn(buttons[i], 0);
                buttons[i].HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch;
                buttons[i].Margin = new Thickness(0, 0, 0, 8);
                buttons[i].Padding = new Thickness(12, 12, 12, 12);
            }

            MinimizeButton.Visibility = Visibility.Visible;
            WindowModeButton.Content = "⤡";
            WindowModeButton.ToolTip = LocalizationService.T("Вернуться в компактное окно");
        }
        else
        {
            Width = 390;
            Height = 590;
            MinWidth = 390;
            MinHeight = 590;
            MaxWidth = 390;
            MaxHeight = 590;
            ResizeMode = ResizeMode.NoResize;

            MainLayoutGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(0) });
            MainLayoutGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            MainLayoutGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(62) });
            MainLayoutGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            MainLayoutGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(68) });

            System.Windows.Controls.Grid.SetRow(NavigationPanel, 2);
            System.Windows.Controls.Grid.SetColumn(NavigationPanel, 0);
            System.Windows.Controls.Grid.SetColumnSpan(NavigationPanel, 2);
            NavigationPanel.ClearValue(FrameworkElement.WidthProperty);
            NavigationPanel.CornerRadius = new CornerRadius(0, 0, 18, 18);
            NavigationPanel.BorderThickness = new Thickness(0, 1, 0, 0);
            NavigationPanel.Padding = new Thickness(12, 7, 12, 7);

            NavigationItemsGrid.ColumnDefinitions.Clear();
            NavigationItemsGrid.RowDefinitions.Clear();
            for (var i = 0; i < 3; i++)
            {
                NavigationItemsGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            var buttons = new[] { BufferNavigationButton, DevicesNavigationButton, SettingsNavigationButton };
            for (var i = 0; i < buttons.Length; i++)
            {
                System.Windows.Controls.Grid.SetRow(buttons[i], 0);
                System.Windows.Controls.Grid.SetColumn(buttons[i], i);
                buttons[i].HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center;
                buttons[i].Margin = new Thickness(0);
                buttons[i].Padding = new Thickness(4, 5, 4, 5);
            }

            MinimizeButton.Visibility = Visibility.Collapsed;
            WindowModeButton.Content = "⤢";
            WindowModeButton.ToolTip = LocalizationService.T("Открыть обычное окно");
        }

        Left = Math.Max(area.Left, Math.Min(centerX - Width / 2, area.Right - Width));
        Top = Math.Max(area.Top, Math.Min(centerY - Height / 2, area.Bottom - Height));
        SaveWindowSettings();
    }

    private void BufferNavigationButton_Click(object sender, RoutedEventArgs e) =>
        ShowSection(BufferSection);

    private void DevicesNavigationButton_Click(object sender, RoutedEventArgs e) =>
        ShowSection(DevicesSection);

    private void SettingsNavigationButton_Click(object sender, RoutedEventArgs e) =>
        ShowSection(SettingsSection);

    private void ShowSection(UIElement section)
    {
        BufferSection.Visibility = section == BufferSection ? Visibility.Visible : Visibility.Collapsed;
        DevicesSection.Visibility = section == DevicesSection ? Visibility.Visible : Visibility.Collapsed;
        SettingsSection.Visibility = section == SettingsSection ? Visibility.Visible : Visibility.Collapsed;

        SetNavigationButtonState(BufferNavigationButton, section == BufferSection);
        SetNavigationButtonState(DevicesNavigationButton, section == DevicesSection);
        SetNavigationButtonState(SettingsNavigationButton, section == SettingsSection);
        ScheduleLocalizationRefresh();
    }

    private void SetNavigationButtonState(System.Windows.Controls.Button button, bool selected)
    {
        button.Background = selected ? NavigationSelectedBackground : NavigationDefaultBackground;
        button.Foreground = selected ? NavigationSelectedForeground : NavigationDefaultForeground;

        if (button.Content is System.Windows.Controls.StackPanel stack &&
            stack.Children.Count > 1 &&
            stack.Children[1] is System.Windows.Controls.TextBlock label)
        {
            label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void AllItemsTab_Click(object sender, RoutedEventArgs e)
    {
        _showPinnedOnly = false;
        SetActiveTab(AllItemsTab, PinnedItemsTab);
        RefreshHistory();
    }

    private void PinnedItemsTab_Click(object sender, RoutedEventArgs e)
    {
        _showPinnedOnly = true;
        SetActiveTab(PinnedItemsTab, AllItemsTab);
        RefreshHistory();
    }

    private void SetActiveTab(
        System.Windows.Controls.Button active,
        System.Windows.Controls.Button inactive)
    {
        active.Background = Brushes.Transparent;
        active.Foreground = NavigationSelectedForeground;
        active.BorderBrush = NavigationSelectedForeground;
        active.BorderThickness = new Thickness(0, 0, 0, 2);
        active.FontWeight = FontWeights.SemiBold;

        inactive.Background = Brushes.Transparent;
        inactive.Foreground = (Brush)FindResource("SecondaryTextBrush");
        inactive.BorderBrush = Brushes.Transparent;
        inactive.BorderThickness = new Thickness(0, 0, 0, 2);
        inactive.FontWeight = FontWeights.Normal;
    }

    private void AllFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(null, AllFilterButton);

    private void TextFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(ClipboardContentType.Text, TextFilterButton);

    private void ImageFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(ClipboardContentType.Image, ImageFilterButton);

    private void SetActiveFilter(ClipboardContentType? contentType, System.Windows.Controls.Button active)
    {
        _activeFilter = contentType;

        foreach (var button in new[] { AllFilterButton, TextFilterButton, ImageFilterButton })
        {
            button.Background = button == active
                ? (Brush)FindResource("ChipSelectedBrush")
                : (Brush)FindResource("ChipSurfaceBrush");
        }

        RefreshHistory();
    }


    private void OnDeviceDiscovered(DiscoveredDevice device)
    {
        Dispatcher.InvokeAsync(() =>
        {
            RemoveDeviceFromCollection(_availableDevices, device.DeviceId);
            RemoveDeviceFromCollection(_connectedDevices, device.DeviceId);
            (device.IsPaired ? _connectedDevices : _availableDevices).Add(device);
            RefreshSavedDevices();
            UpdateDevicesUi();
            if (device.IsPaired)
            {
                _ = SendConnectClipboardToDeviceAsync(device.DeviceId);
            }
        });
    }

    private void OnDeviceUnavailable(string deviceId)
    {
        Dispatcher.InvokeAsync(() =>
        {
            RemoveDeviceFromCollection(_availableDevices, deviceId);
            RemoveDeviceFromCollection(_connectedDevices, deviceId);
            RefreshSavedDevices();
            UpdateDevicesUi();
        });
    }

    private void OnPairingRequestReceived(DiscoveredDevice device, string verificationCode)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();

            var answer = MessageBox.Show(
                this,
                $"{LocalizationService.T("Устройство «")}{device.Name}» {LocalizationService.T("запрашивает сопряжение.")}\n\n" +
                $"Проверочный код: {verificationCode}\n\n" +
                LocalizationService.T("Сравните код с тем, который отображается на другом устройстве. ") +
                LocalizationService.T("Если вы доверяете этому устройству и коды совпадают, нажмите «Да»."),
                "Запрос сопряжения KDE Connect",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                _deviceDiscovery?.AcceptPairing(device.DeviceId);
            }
            else
            {
                _deviceDiscovery?.RejectPairing(device.DeviceId);
            }
        });
    }

    private void OnPairingStateChanged(DiscoveredDevice device, bool isPaired)
    {
        Dispatcher.InvokeAsync(() =>
        {
            RemoveDeviceFromCollection(_availableDevices, device.DeviceId);
            RemoveDeviceFromCollection(_connectedDevices, device.DeviceId);
            var updated = device with { IsPaired = isPaired };
            (isPaired ? _connectedDevices : _availableDevices).Add(updated);
            RefreshSavedDevices();
            UpdateDevicesUi();
            if (isPaired)
            {
                _ = SendConnectClipboardToDeviceAsync(device.DeviceId);
            }
        });
    }

    private void RefreshSavedDevices()
    {
        _savedDevices.Clear();
        if (_deviceDiscovery is null)
        {
            return;
        }

        var onlineIds = _connectedDevices
            .Concat(_availableDevices)
            .Select(device => device.DeviceId)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var record in _deviceDiscovery.GetTrustedDevices()
                     .Where(record => !onlineIds.Contains(record.DeviceId))
                     .OrderBy(record => record.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            _savedDevices.Add(record);
        }
    }

    private static void RemoveDeviceFromCollection(
        ObservableCollection<DiscoveredDevice> devices,
        string deviceId)
    {
        var existing = devices.FirstOrDefault(
            item => string.Equals(item.DeviceId, deviceId, StringComparison.Ordinal));
        if (existing is not null) devices.Remove(existing);
    }

    private void PairDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not System.Windows.Controls.Button { Tag: string deviceId }) return;

        var code = _deviceDiscovery?.RequestPairing(deviceId);
        if (code is null)
        {
            MessageBox.Show(
                this,
                "Устройство больше не подключено или уже сопряжено.",
                "Сопряжение",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        MessageBox.Show(
            this,
            $"{LocalizationService.T("Проверочный код: ")}{code}\n\n" +
            LocalizationService.T("Сравните его с кодом на Android-устройстве и подтвердите запрос там. ") +
            LocalizationService.T("Не подтверждайте сопряжение, если коды не совпадают."),
            "Сопряжение KDE Connect",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private async void ManualSendTextButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not System.Windows.Controls.Button { Tag: string deviceId } ||
            _deviceDiscovery is null ||
            _clipboardCapture is null)
        {
            return;
        }

        var settings = _settings.GetSettingsForDevice(deviceId);
        var imageSnapshot = _clipboardCapture.GetCurrentImageSnapshot();
        if (imageSnapshot is { Length: > 0 })
        {
            if (!settings.ImagePluginEnabled)
            {
                MessageBox.Show(
                    this,
                    "Плагин изображений для этого устройства выключен. Включите его в настройках устройства.",
                    "Clipboard Mini Bridge",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (imageSnapshot.LongLength > settings.MaxImageSizeMB * 1024L * 1024L)
            {
                MessageBox.Show(
                    this,
                    LocalizationService.T("Изображение превышает установленный лимит ") + settings.MaxImageSizeMB + LocalizationService.T(" МиБ для этого устройства."),
                    "Clipboard Mini Bridge",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var imageSent = await _deviceDiscovery.SendClipboardImageAsync(deviceId, imageSnapshot, "image/png");
            if (!imageSent)
            {
                MessageBox.Show(
                    this,
                    "Не удалось отправить изображение. Устройство должно быть подключено и сопряжено.",
                    "Clipboard Mini Bridge",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        if (!settings.TextPluginEnabled)
        {
            MessageBox.Show(
                this,
                "Текстовый плагин для этого устройства выключен. Включите его в настройках устройства.",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var snapshot = _clipboardCapture.GetCurrentTextSnapshot();
        if (snapshot is null)
        {
            MessageBox.Show(
                this,
                "В буфере Windows сейчас нет текста или поддерживаемого изображения.",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (snapshot.Value.IsSensitive && !settings.SendPasswords)
        {
            MessageBox.Show(
                this,
                "Отправка содержимого с пометкой менеджера паролей запрещена настройками этого устройства.",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var sent = await _deviceDiscovery.SendClipboardTextAsync(deviceId, snapshot.Value.Text);
        if (!sent)
        {
            MessageBox.Show(
                this,
                "Не удалось отправить текст. Устройство должно быть подключено и сопряжено.",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ConnectedDeviceCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not Border card || card.DataContext is not DiscoveredDevice device)
        {
            return;
        }

        _selectedDeviceId = device.DeviceId;
        var settings = GetEditableDeviceSettings(device.DeviceId);
        _isLoadingDeviceSettings = true;
        DeviceDetailsTitle.Text = device.Name;
        DeviceDetailsSubtitle.Text = device.Details;
        TextPluginEnabledCheckBox.IsChecked = settings.TextPluginEnabled;
        TextAutoShareCheckBox.IsChecked = settings.TextAutoShareEnabled;
        SendPasswordsCheckBox.IsChecked = settings.SendPasswords;
        ImagePluginEnabledCheckBox.IsChecked = settings.ImagePluginEnabled;
        ImageAutoShareCheckBox.IsChecked = settings.ImageAutoShareEnabled;
        ImageSizeTextBox.Text = settings.MaxImageSizeMB.ToString();
        _isLoadingDeviceSettings = false;

        DeviceListView.Visibility = Visibility.Collapsed;
        DeviceDetailsView.Visibility = Visibility.Visible;
        ScheduleLocalizationRefresh();
    }

    private void DeviceDetailsBackButton_Click(object sender, RoutedEventArgs e)
    {
        DeviceDetailsView.Visibility = Visibility.Collapsed;
        DeviceListView.Visibility = Visibility.Visible;
        _selectedDeviceId = null;
    }

    private void DevicePluginSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingDeviceSettings ||
            _selectedDeviceId is null ||
            sender is not System.Windows.Controls.CheckBox checkBox ||
            checkBox.Tag is not string settingName)
        {
            return;
        }

        var settings = GetEditableDeviceSettings(_selectedDeviceId);
        var enabled = checkBox.IsChecked == true;
        var wasTextEnabled = settings.TextPluginEnabled;

        switch (settingName)
        {
            case "TextPluginEnabled":
                settings.TextPluginEnabled = enabled;
                break;
            case "TextAutoShareEnabled":
                settings.TextAutoShareEnabled = enabled;
                break;
            case "SendPasswords":
                settings.SendPasswords = enabled;
                break;
            case "ImagePluginEnabled":
                settings.ImagePluginEnabled = enabled;
                break;
            case "ImageAutoShareEnabled":
                settings.ImageAutoShareEnabled = enabled;
                break;
            default:
                return;
        }

        _settings.DeviceSettings[_selectedDeviceId] = settings;
        SaveApplicationSettings();

        if (!wasTextEnabled && settings.TextPluginEnabled)
        {
            _ = SendConnectClipboardToDeviceAsync(_selectedDeviceId);
        }
    }

    private void ImageSizeTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isLoadingDeviceSettings || _selectedDeviceId is null)
        {
            return;
        }

        var settings = GetEditableDeviceSettings(_selectedDeviceId);
        if (!int.TryParse(ImageSizeTextBox.Text, out var size))
        {
            size = settings.MaxImageSizeMB;
        }

        settings.MaxImageSizeMB = Math.Clamp(size, 1, 128);
        ImageSizeTextBox.Text = settings.MaxImageSizeMB.ToString();
        _settings.DeviceSettings[_selectedDeviceId] = settings;
        SaveApplicationSettings();
    }

    private void RevokeSavedDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not System.Windows.Controls.Button { Tag: string deviceId })
        {
            return;
        }

        var record = _savedDevices.FirstOrDefault(item => item.DeviceId == deviceId);
        if (record is null)
        {
            return;
        }

        var answer = MessageBox.Show(
            this,
            LocalizationService.T("Отозвать доверие устройства «") + record.Name + LocalizationService.T("»? Для повторного обмена данными потребуется сопрячь его заново. Его настройки буфера обмена будут сохранены."),
            "Отзыв доверия",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes)
        {
            _deviceDiscovery?.RevokeTrustedDevice(deviceId);
            RefreshSavedDevices();
            UpdateDevicesUi();
        }
    }

    private void UnpairDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not System.Windows.Controls.Button { Tag: string deviceId }) return;

        var answer = MessageBox.Show(
            this,
            "Удалить сопряжение с этим устройством? Для повторного обмена данными потребуется сопрячь его заново.",
            "Удаление сопряжения",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer == MessageBoxResult.Yes) _deviceDiscovery?.Unpair(deviceId);
    }

    private void OnDiscoveryStatusChanged(string status)
    {
        Dispatcher.InvokeAsync(() => DiscoveryStatusText.Text = status);
    }

    private void UpdateDevicesUi()
    {
        AvailableDevicesCountText.Text = _availableDevices.Count.ToString();
        AvailableDevicesEmptyState.Visibility = _availableDevices.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        AvailableDevicesItemsControl.Visibility = _availableDevices.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        ConnectedDevicesCountText.Text = _connectedDevices.Count.ToString();
        ConnectedDevicesEmptyState.Visibility = _connectedDevices.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        ConnectedDevicesItemsControl.Visibility = _connectedDevices.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        SavedDevicesCountText.Text = _savedDevices.Count.ToString();
        SavedDevicesEmptyState.Visibility = _savedDevices.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        SavedDevicesItemsControl.Visibility = _savedDevices.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        ScheduleLocalizationRefresh();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            SaveWindowSettings();
            Hide();
            return;
        }

        SaveWindowSettings();
        base.OnClosing(e);
    }
}
