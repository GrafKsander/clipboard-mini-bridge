using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using System.Windows.Media;
using ClipboardMiniBridge.Models;

namespace ClipboardMiniBridge;

internal sealed class DeviceTextSettingsDialog : Window
{
    private readonly CheckBox _enabled;
    private readonly CheckBox _autoShare;
    private readonly CheckBox _sendPasswords;

    public DevicePluginSettings Result { get; private set; }

    public DeviceTextSettingsDialog(Window owner, string deviceName, DevicePluginSettings settings)
    {
        Result = new DevicePluginSettings
        {
            TextPluginEnabled = settings.TextPluginEnabled,
            TextAutoShareEnabled = settings.TextAutoShareEnabled,
            SendPasswords = settings.SendPasswords,
            ImagePluginEnabled = settings.ImagePluginEnabled,
            ImageAutoShareEnabled = settings.ImageAutoShareEnabled,
            MaxImageSizeMB = settings.MaxImageSizeMB
        };

        Title = "Настройки буфера обмена";
        Width = 390;
        SizeToContent = SizeToContent.Height;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = (Brush)owner.FindResource("SurfaceBrush");
        Foreground = (Brush)owner.FindResource("BodyTextBrush");

        var panel = new StackPanel { Margin = new Thickness(20), MaxWidth = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = deviceName,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Текстовый буфер обмена",
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 14)
        });

        _enabled = AddCheckBox(panel, "Включить текстовую синхронизацию", settings.TextPluginEnabled);
        _autoShare = AddCheckBox(panel, "Автоматически отправлять изменения этого компьютера", settings.TextAutoShareEnabled);
        _sendPasswords = AddCheckBox(panel, "Разрешить отправку содержимого с пометкой менеджера паролей", settings.SendPasswords);

        _enabled.Checked += (_, _) => UpdateDependentControls();
        _enabled.Unchecked += (_, _) => UpdateDependentControls();
        UpdateDependentControls();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var cancel = new Button { Content = "Отмена", MinWidth = 84, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var save = new Button { Content = "Сохранить", MinWidth = 96, Padding = new Thickness(12, 7, 12, 7), IsDefault = true };
        save.Click += (_, _) =>
        {
            Result = new DevicePluginSettings
            {
                TextPluginEnabled = _enabled.IsChecked == true,
                TextAutoShareEnabled = _autoShare.IsChecked == true,
                SendPasswords = _sendPasswords.IsChecked == true,
                ImagePluginEnabled = settings.ImagePluginEnabled,
                ImageAutoShareEnabled = settings.ImageAutoShareEnabled,
                MaxImageSizeMB = settings.MaxImageSizeMB
            };
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private static CheckBox AddCheckBox(Panel panel, string text, bool isChecked)
    {
        var checkBox = new CheckBox
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            IsChecked = isChecked,
            Margin = new Thickness(0, 0, 0, 12),
            FontSize = 12
        };
        panel.Children.Add(checkBox);
        return checkBox;
    }

    private void UpdateDependentControls()
    {
        var enabled = _enabled.IsChecked == true;
        _autoShare.IsEnabled = enabled;
        _sendPasswords.IsEnabled = enabled;
    }
}
