using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipboardMiniBridge.Models;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge;

public partial class MainWindow : Window
{
    private static readonly Brush NavigationSelectedBackground = CreateBrush("#EAF1FF");
    private static readonly Brush NavigationSelectedForeground = CreateBrush("#2457C5");
    private static readonly Brush NavigationDefaultBackground = Brushes.Transparent;
    private static readonly Brush NavigationDefaultForeground = CreateBrush("#667085");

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

    private static SolidColorBrush CreateBrush(string color) =>
        new((Color)ColorConverter.ConvertFromString(color));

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

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        SaveWindowSettings();
        Hide();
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

    private void AllItemsTab_Click(object sender, RoutedEventArgs e) =>
        SetActiveTab(AllItemsTab, PinnedItemsTab);

    private void PinnedItemsTab_Click(object sender, RoutedEventArgs e) =>
        SetActiveTab(PinnedItemsTab, AllItemsTab);

    private static void SetActiveTab(
        System.Windows.Controls.Button active,
        System.Windows.Controls.Button inactive)
    {
        active.Background = CreateBrush("#E8EEFF");
        active.Foreground = NavigationSelectedForeground;
        inactive.Background = CreateBrush("#F2F4F7");
        inactive.Foreground = CreateBrush("#344054");
    }

    private void AllFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(AllFilterButton);

    private void TextFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(TextFilterButton);

    private void ImageFilterButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveFilter(ImageFilterButton);

    private void SetActiveFilter(System.Windows.Controls.Button active)
    {
        foreach (var button in new[] { AllFilterButton, TextFilterButton, ImageFilterButton })
        {
            button.Background = button == active ? CreateBrush("#E4E7EC") : CreateBrush("#F2F4F7");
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
