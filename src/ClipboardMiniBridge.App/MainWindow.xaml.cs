using System.Windows;
using ClipboardMiniBridge.Models;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge;

public partial class MainWindow : Window
{
    private AppSettings _settings = new();

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
    }

    private void LoadSettings()
    {
        try
        {
            _settings = SettingsStore.Load();

            DeviceNameTextBox.Text = _settings.DeviceName;
            TextSyncCheckBox.IsChecked = _settings.TextSyncEnabled;
            ImageSyncCheckBox.IsChecked = _settings.ImageSyncEnabled;
            DataPathText.Text = SettingsStore.DataDirectory;
        }
        catch (Exception exception)
        {
            FeedbackText.Text = "Could not load settings: " + exception.Message;
            DataPathText.Text = SettingsStore.DataDirectory;
        }
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var normalizedName = AppSettings.NormalizeDeviceName(DeviceNameTextBox.Text);

        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            FeedbackText.Text = "Enter a device name containing at least one valid character.";
            return;
        }

        _settings.DeviceName = normalizedName;
        _settings.TextSyncEnabled = TextSyncCheckBox.IsChecked == true;
        _settings.ImageSyncEnabled = ImageSyncCheckBox.IsChecked == true;

        try
        {
            SettingsStore.Save(_settings);
            DeviceNameTextBox.Text = normalizedName;
            FeedbackText.Text = "Settings saved locally.";
        }
        catch (Exception exception)
        {
            FeedbackText.Text = "Could not save settings: " + exception.Message;
        }
    }
}
