using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using MessageBox = System.Windows.MessageBox;
using System.Windows.Media.Imaging;
using ClipboardMiniBridge.Models;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge;

public partial class MainWindow : Window
{
    private static readonly Brush NavigationSelectedBackground = CreateBrush("#EAF1FF");
    private static readonly Brush NavigationSelectedForeground = CreateBrush("#2457C5");
    private static readonly Brush NavigationDefaultBackground = Brushes.Transparent;
    private static readonly Brush NavigationDefaultForeground = CreateBrush("#667085");

    private readonly ObservableCollection<ClipboardHistoryItemViewModel> _historyItems = new();
    private AppSettings _settings = new();
    private ClipboardHistoryStore? _historyStore;
    private ClipboardCaptureService? _clipboardCapture;
    private ClipboardContentType? _activeFilter;
    private bool _showPinnedOnly;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        HistoryItemsControl.ItemsSource = _historyItems;
        LoadWindowSettings();

        try
        {
            _historyStore = new ClipboardHistoryStore();
            RefreshHistory();
            _clipboardCapture = new ClipboardCaptureService(this);
            _clipboardCapture.ClipboardChanged += OnClipboardChanged;
            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось открыть локальную историю буфера обмена. Исходные данные не были перезаписаны.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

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
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        if (_clipboardCapture is not null)
        {
            _clipboardCapture.ClipboardChanged -= OnClipboardChanged;
            _clipboardCapture.Dispose();
            _clipboardCapture = null;
        }
    }

    private void OnClipboardChanged(CapturedClipboardContent captured)
    {
        if (_historyStore is null)
        {
            return;
        }

        try
        {
            if (captured.Text is not null)
            {
                _historyStore.AddText(captured.Text, "Этот компьютер");
            }
            else if (captured.ImagePng is { Length: > 0 } imageBytes)
            {
                using var stream = new MemoryStream(imageBytes, writable: false);
                _historyStore.AddImage(stream, "image/png", "Этот компьютер");
            }

            RefreshHistory();
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // A failed capture must not prevent subsequent clipboard changes.
        }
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
            EmptyHistoryTitle.Text = "История пока пуста";
            EmptyHistoryDescription.Text =
                "Здесь будут появляться скопированные тексты и изображения. История хранится локально на этом компьютере.";
        }
        else
        {
            EmptyHistoryTitle.Text = "Нет записей по выбранным условиям";
            EmptyHistoryDescription.Text =
                "Попробуйте переключить вкладку или фильтр, чтобы увидеть другие записи.";
        }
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

        var result = MessageBox.Show(
            "Очистить всю историю буфера обмена? Будут удалены также все закреплённые записи. Это действие нельзя отменить.",
            "Очистка истории",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (result == MessageBoxResult.Yes)
        {
            try
            {
                _historyStore.Clear();
                RefreshHistory();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                ShowHistoryStorageError(exception);
            }
        }
    }

    private void CopyHistoryItem_Click(object sender, RoutedEventArgs e)
    {
        if (_historyStore is null || _clipboardCapture is null ||
            (sender as FrameworkElement)?.DataContext is not ClipboardHistoryItemViewModel item)
        {
            return;
        }

        try
        {
            if (item.Entry.ContentType == ClipboardContentType.Text &&
                item.Entry.TextContent is not null)
            {
                _clipboardCapture.SetText(item.Entry.TextContent);
                return;
            }

            var path = _historyStore.GetImagePath(item.Entry);
            if (path is null || !File.Exists(path))
            {
                MessageBox.Show(
                    "Файл изображения для этой записи не найден.",
                    "Clipboard Mini Bridge",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _clipboardCapture.SetImage(File.ReadAllBytes(path));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(
                $"Не удалось скопировать запись в буфер обмена.\n\n{exception.Message}",
                "Clipboard Mini Bridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void PinHistoryItem_Click(object sender, RoutedEventArgs e)
    {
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
            $"Не удалось сохранить изменения истории буфера обмена.\\n\\n{exception.Message}",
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

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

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
        TopmostButton.ToolTip = Topmost
            ? "Открепить от остальных окон"
            : "Закрепить поверх остальных окон";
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
            WindowModeButton.ToolTip = "Вернуться в компактное окно";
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
            WindowModeButton.ToolTip = "Открыть обычное окно";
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
    }

    private static void SetNavigationButtonState(System.Windows.Controls.Button button, bool selected)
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

    private static void SetActiveTab(
        System.Windows.Controls.Button active,
        System.Windows.Controls.Button inactive)
    {
        active.Background = Brushes.Transparent;
        active.Foreground = NavigationSelectedForeground;
        active.BorderBrush = NavigationSelectedForeground;
        active.BorderThickness = new Thickness(0, 0, 0, 2);
        active.FontWeight = FontWeights.SemiBold;

        inactive.Background = Brushes.Transparent;
        inactive.Foreground = CreateBrush("#667085");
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
            button.Background = button == active ? CreateBrush("#E4E7EC") : CreateBrush("#F2F4F7");
        }

        RefreshHistory();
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
