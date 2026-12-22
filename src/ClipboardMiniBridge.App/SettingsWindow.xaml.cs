using System.Windows;
using ClipboardMiniBridge.Models;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge;

public partial class SettingsWindow : Window
{
    private AppSettings _settings = new();

    public SettingsWindow()
    {
        InitializeComponent();
        LoadSettings();
    }

    private void LoadSettings()
    {
        try
        {
            _settings = SettingsStore.Load();
            var pluginSettings = _settings.DefaultDeviceSettings;

            DeviceNameTextBox.Text = _settings.DeviceName;
            TextPluginEnabledCheckBox.IsChecked = pluginSettings.TextPluginEnabled;
            TextAutoShareCheckBox.IsChecked = pluginSettings.TextAutoShareEnabled;
            TextSendPasswordsCheckBox.IsChecked = pluginSettings.SendPasswords;
            ImagePluginEnabledCheckBox.IsChecked = pluginSettings.ImagePluginEnabled;
            ImageAutoShareCheckBox.IsChecked = pluginSettings.ImageAutoShareEnabled;
            ImageSendPasswordsCheckBox.IsChecked = pluginSettings.ImageSendPasswords;
            MaxImageSizeTextBox.Text = pluginSettings.MaxImageSizeMB.ToString();
            DataPathText.Text = SettingsStore.DataDirectory;
        }
        catch (Exception exception)
        {
            FeedbackText.Text = "Не удалось загрузить настройки: " + exception.Message;
            DataPathText.Text = SettingsStore.DataDirectory;
        }
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var normalizedName = AppSettings.NormalizeDeviceName(DeviceNameTextBox.Text);

        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            FeedbackText.Text = "Укажите имя устройства, содержащее хотя бы один допустимый символ.";
            return;
        }

        if (!int.TryParse(MaxImageSizeTextBox.Text, out var maxImageSizeMB) ||
            maxImageSizeMB is < 1 or > 128)
        {
            FeedbackText.Text = "Размер изображения должен быть целым числом от 1 до 128 МБ.";
            MaxImageSizeTextBox.Focus();
            MaxImageSizeTextBox.SelectAll();
            return;
        }

        _settings.DeviceName = normalizedName;
        var pluginSettings = _settings.DefaultDeviceSettings;
        pluginSettings.TextPluginEnabled = TextPluginEnabledCheckBox.IsChecked == true;
        pluginSettings.TextAutoShareEnabled = TextAutoShareCheckBox.IsChecked == true;
        pluginSettings.SendPasswords = TextSendPasswordsCheckBox.IsChecked == true;
        pluginSettings.ImagePluginEnabled = ImagePluginEnabledCheckBox.IsChecked == true;
        pluginSettings.ImageAutoShareEnabled = ImageAutoShareCheckBox.IsChecked == true;
        pluginSettings.ImageSendPasswords = ImageSendPasswordsCheckBox.IsChecked == true;
        pluginSettings.MaxImageSizeMB = maxImageSizeMB;

        try
        {
            SettingsStore.Save(_settings);
            DeviceNameTextBox.Text = normalizedName;
            FeedbackText.Text = "Настройки сохранены локально.";
        }
        catch (Exception exception)
        {
            FeedbackText.Text = "Не удалось сохранить настройки: " + exception.Message;
        }
    }
}
