using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Panel = System.Windows.Controls.Panel;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using CheckBox = System.Windows.Controls.CheckBox;
using Brushes = System.Windows.Media.Brushes;
using Control = System.Windows.Controls.Control;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ColorConverter = System.Windows.Media.ColorConverter;
using Color = System.Windows.Media.Color;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge;

internal static class MaterialMessageBox
{
    public static MessageBoxResult Show(string text, string title, MessageBoxButton buttons, MessageBoxImage icon) =>
        ShowCore(null, text, title, buttons, DefaultResult(buttons));

    public static MessageBoxResult Show(Window owner, string text, string title, MessageBoxButton buttons, MessageBoxImage icon) =>
        ShowCore(owner, text, title, buttons, DefaultResult(buttons));

    public static MessageBoxResult Show(Window owner, string text, string title, MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult defaultResult) =>
        ShowCore(owner, text, title, buttons, defaultResult);

    public static (bool Confirmed, bool IncludePinned) ShowClearHistory(Window owner)
    {
        var dialog = CreateWindow(owner, LocalizationService.T("Очистка истории"), 390);
        var panel = new StackPanel { Margin = new Thickness(2), MaxWidth = 390 };
        AddHeader(dialog, panel, owner, "Очистка истории");
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T("Очистить историю буфера обмена? Закреплённые записи по умолчанию останутся."),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = GetBrush(owner, "BodyTextBrush", "#344054")
        });

        var includePinned = new CheckBox
        {
            Content = LocalizationService.T("Удалить также закреплённые записи"),
            IsChecked = false,
            FontSize = 12,
            Foreground = GetBrush(owner, "BodyTextBrush", "#344054"),
            Margin = new Thickness(0, 14, 0, 18),
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(includePinned);

        var buttons = CreateButtonPanel();
        buttons.Children.Add(CreateButton(owner, "Отмена", false, () => dialog.DialogResult = false, isCancel: true));
        buttons.Children.Add(CreateButton(owner, "Очистить", true, () => dialog.DialogResult = true, isDefault: true));
        panel.Children.Add(buttons);
        dialog.Content = CreateSurface(owner, panel);
        var confirmed = dialog.ShowDialog() == true;
        return (confirmed, confirmed && includePinned.IsChecked == true);
    }

    private static MessageBoxResult ShowCore(Window? owner, string message, string title, MessageBoxButton buttons, MessageBoxResult defaultResult)
    {
        var dialog = CreateWindow(owner, LocalizationService.T(title), 430);
        var panel = new StackPanel { Margin = new Thickness(2), MaxWidth = 390 };
        AddHeader(dialog, panel, owner, title);
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(message),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = GetBrush(owner, "BodyTextBrush", "#344054")
        });

        var clickedResult = MessageBoxResult.None;
        var buttonPanel = CreateButtonPanel();
        foreach (var option in GetButtons(buttons))
        {
            buttonPanel.Children.Add(CreateButton(
                owner,
                option.Label,
                option.Primary,
                () => { clickedResult = option.Result; dialog.DialogResult = true; },
                isCancel: option.Result == MessageBoxResult.Cancel,
                isDefault: option.Result == defaultResult));
        }
        panel.Children.Add(buttonPanel);
        dialog.Content = CreateSurface(owner, panel);
        dialog.ShowDialog();
        return clickedResult == MessageBoxResult.None ? defaultResult : clickedResult;
    }

    private static Window CreateWindow(Window? owner, string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        MinHeight = 130,
        MaxHeight = 620,
        ResizeMode = ResizeMode.NoResize,
        WindowStyle = WindowStyle.None,
        AllowsTransparency = true,
        Background = Brushes.Transparent,
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        Owner = owner,
        ShowInTaskbar = false
    };

    private static void AddHeader(Window dialog, Panel panel, Window? owner, string title)
    {
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 14) };
        var close = new Button
        {
            Content = "×",
            Width = 28,
            Height = 28,
            FontSize = 18,
            Background = GetBrush(owner, "ChipSurfaceBrush", "#F2F4F7"),
            Foreground = GetBrush(owner, "BodyTextBrush", "#344054"),
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            IsCancel = true
        };
        var closeRoot = new FrameworkElementFactory(typeof(Border));
        closeRoot.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(
                System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        closeRoot.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var closePresenter = new FrameworkElementFactory(typeof(ContentPresenter));
        closePresenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        closePresenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        closeRoot.AppendChild(closePresenter);
        close.Template = new ControlTemplate(typeof(Button)) { VisualTree = closeRoot };
        close.Click += (_, _) => dialog.DialogResult = false;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(title),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetBrush(owner, "PrimaryTextBrush", "#172033"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        });
        panel.Children.Add(header);
    }

    private static Border CreateSurface(Window? owner, UIElement content) => new()
    {
        Background = GetBrush(owner, "SurfaceBrush", "#FFFFFF"),
        BorderBrush = GetBrush(owner, "BorderBrush", "#E6EAF0"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16),
        Padding = new Thickness(20),
        Child = content,
        Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 5, Opacity = 0.18 }
    };

    private static StackPanel CreateButtonPanel() => new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 20, 0, 0)
    };

    private static Button CreateButton(Window? owner, string russianLabel, bool primary, Action click, bool isCancel = false, bool isDefault = false)
    {
        var button = new Button
        {
            Content = LocalizationService.T(russianLabel),
            MinWidth = 84,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(12, 8, 12, 8),
            Background = primary
                ? GetBrush(owner, "AccentStrongBrush", "#2563EB")
                : GetBrush(owner, "ChipSurfaceBrush", "#F2F4F7"),
            Foreground = primary ? Brushes.White : GetBrush(owner, "BodyTextBrush", "#344054"),
            BorderThickness = new Thickness(0),
            IsCancel = isCancel,
            IsDefault = isDefault,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var root = new FrameworkElementFactory(typeof(Border));
        root.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(
                System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        root.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        root.SetValue(Border.PaddingProperty, new Thickness(12, 8, 12, 8));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        root.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        button.Click += (_, _) => click();
        return button;
    }

    private static IEnumerable<(string Label, MessageBoxResult Result, bool Primary)> GetButtons(MessageBoxButton buttons) =>
        buttons switch
        {
            MessageBoxButton.OK => new[] { ("ОК", MessageBoxResult.OK, true) },
            MessageBoxButton.OKCancel => new[] { ("Отмена", MessageBoxResult.Cancel, false), ("ОК", MessageBoxResult.OK, true) },
            MessageBoxButton.YesNo => new[] { ("Нет", MessageBoxResult.No, false), ("Да", MessageBoxResult.Yes, true) },
            MessageBoxButton.YesNoCancel => new[] { ("Отмена", MessageBoxResult.Cancel, false), ("Нет", MessageBoxResult.No, false), ("Да", MessageBoxResult.Yes, true) },
            _ => new[] { ("ОК", MessageBoxResult.OK, true) }
        };

    private static MessageBoxResult DefaultResult(MessageBoxButton buttons) =>
        buttons switch
        {
            MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel => MessageBoxResult.No,
            MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
            _ => MessageBoxResult.OK
        };

    private static Brush GetBrush(Window? owner, string key, string fallback)
    {
        if (owner?.TryFindResource(key) is Brush brush) return brush;

        var dark = false;
        if (owner is null)
        {
            try
            {
                var mode = SettingsStore.Load().ThemeMode;
                dark = mode == "Dark" || (mode == "System" && IsWindowsDarkMode());
            }
            catch
            {
                dark = IsWindowsDarkMode();
            }
        }

        var color = dark ? key switch
        {
            "SurfaceBrush" => "#1F2937",
            "BorderBrush" => "#374151",
            "BodyTextBrush" => "#E5E7EB",
            "PrimaryTextBrush" => "#F9FAFB",
            "ChipSurfaceBrush" => "#374151",
            "AccentStrongBrush" => "#2563EB",
            _ => fallback
        } : fallback;
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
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
}
