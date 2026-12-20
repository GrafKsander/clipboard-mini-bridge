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
                buttons[i].HorizontalContentAlignment = HorizontalAlignment.Stretch;
                buttons[i].Margin = new Thickness(0, 0, 0, 8);
                buttons[i].Padding = new Thickness(12, 12, 12, 12);
            }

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
                buttons[i].HorizontalContentAlignment = HorizontalAlignment.Center;
                buttons[i].Margin = new Thickness(0);
                buttons[i].Padding = new Thickness(4, 5, 4, 5);
            }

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

    private void AllItemsTab_Click(object sender, RoutedEventArgs e) =>
        SetActiveTab(AllItemsTab, PinnedItemsTab);

    private void PinnedItemsTab_Click(object sender, RoutedEventArgs e) =>
        SetActiveTab(PinnedItemsTab, AllItemsTab);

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
