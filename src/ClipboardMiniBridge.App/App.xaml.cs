using System.Drawing;
using System.IO;
using Application = System.Windows.Application;
using StartupEventArgs = System.Windows.StartupEventArgs;
using ExitEventArgs = System.Windows.ExitEventArgs;
using WindowState = System.Windows.WindowState;
using Forms = System.Windows.Forms;

namespace ClipboardMiniBridge;

public partial class App : Application
{
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _trayAppIcon;

    internal Services.DeviceIdentity? DeviceIdentity { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        base.OnStartup(e);

        try
        {
            DeviceIdentity = Services.DeviceIdentityStore.LoadOrCreate();
        }
        catch (Exception exception)
        {
            System.Windows.MessageBox.Show(
                $"Не удалось загрузить постоянную идентичность устройства. Приложение остановлено, чтобы не создавать новый ID и не нарушить существующие сопряжения.\\n\\n{exception.Message}",
                "Clipboard Mini Bridge — ошибка идентичности",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            Shutdown();
            return;
        }

        var startHidden = e.Args.Any(argument =>
            string.Equals(argument, Services.AutoStartService.StartupArgument, StringComparison.OrdinalIgnoreCase));

        try
        {
            Services.AutoStartService.MigrateExistingEntry();
        }
        catch (Exception exception)
        {
            Services.DiscoveryDiagnosticLog.Record(
                $"Could not migrate the Windows startup entry: {exception.Message}");
        }

        MainWindow = new ClipboardMiniBridge.MainWindow();
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "ClipboardMiniBridge.ico");
        if (File.Exists(iconPath))
        {
            MainWindow.Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri(iconPath));
        }

        InitializeTrayIcon();

        if (startHidden)
        {
            // Initialize the HWND and Loaded-based background services without flashing a window.
            MainWindow.Opacity = 0;
            MainWindow.ShowInTaskbar = false;
            MainWindow.ShowActivated = false;
            MainWindow.Show();
            MainWindow.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() =>
                {
                    if (MainWindow.IsVisible)
                    {
                        MainWindow.Hide();
                    }

                    MainWindow.Opacity = 1;
                    MainWindow.ShowInTaskbar = true;
                }));
        }
        else
        {
            MainWindow.Show();
        }
    }

    private void InitializeTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть буфер обмена", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitApplication());

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "Clipboard Mini Bridge",
            Icon = LoadApplicationIcon(),
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.MouseClick += (_, eventArgs) =>
        {
            if (eventArgs.Button == Forms.MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };
    }

    private Icon LoadApplicationIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "ClipboardMiniBridge.ico");
        if (!File.Exists(iconPath))
        {
            return SystemIcons.Application;
        }

        _trayAppIcon = new Icon(iconPath);
        return _trayAppIcon;
    }

    private void ShowMainWindow()
    {
        if (MainWindow is null)
        {
            return;
        }

        MainWindow.Opacity = 1;
        MainWindow.ShowInTaskbar = true;
        MainWindow.Show();
        if (MainWindow.WindowState == WindowState.Minimized)
        {
            MainWindow.WindowState = WindowState.Normal;
        }
        MainWindow.Activate();
    }

    private void ExitApplication()
    {
        if (MainWindow is ClipboardMiniBridge.MainWindow window)
        {
            window.AllowClose = true;
            window.Close();
        }

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _trayAppIcon?.Dispose();
        _trayAppIcon = null;

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DeviceIdentity?.Certificate.Dispose();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _trayAppIcon?.Dispose();
        _trayAppIcon = null;

        base.OnExit(e);
    }
}
