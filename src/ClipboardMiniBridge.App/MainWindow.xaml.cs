using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using ClipboardMiniBridge.Models;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge;

public partial class MainWindow : Window
{
    private AppSettings _settings = new();
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        LoadWindowSettings();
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

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var settingsWindow = new SettingsWindow { Owner = this };
        settingsWindow.ShowDialog();
        _settings = SettingsStore.Load();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        SaveWindowSettings();
        Hide();
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "Очистка станет доступна после подключения локальной истории. Она будет защищена подтверждением.",
            "Буфер обмена",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void AllItemsTab_Click(object sender, RoutedEventArgs e) =>
        SetActiveTab(AllItemsTab, PinnedItemsTab);

    private void PinnedItemsTab_Click(object sender, RoutedEventArgs e) =>
        SetActiveTab(PinnedItemsTab, AllItemsTab);

    private void AllFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(AllFilterButton);

    private void TextFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(TextFilterButton);

    private void ImageFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(ImageFilterButton);

    private static void SetActiveTab(System.Windows.Controls.Button active, System.Windows.Controls.Button inactive)
    {
        active.Background = System.Windows.Media.Brushes.White;
        active.Foreground = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2457C5"));
        inactive.Background = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F2F4F7"));
        inactive.Foreground = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#344054"));
    }

    private void SetActiveFilter(System.Windows.Controls.Button active)
    {
        foreach (var button in new[] { AllFilterButton, TextFilterButton, ImageFilterButton })
        {
            button.Background = button == active
                ? new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#E4E7EC"))
                : new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F2F4F7"));
        }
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
