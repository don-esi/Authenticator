namespace Authenticator;

public partial class App : Application
{
    private TrayIconService? _tray;
    private GlobalHotkeyService? _hotkey;
    private MainWindow? _mainWindow;
    private bool _exiting;
    private bool _secondaryInitStarted;
    private bool _hotkeyEnabledPreferred = true;

    public App()
    {
        InitializeComponent();
    }

    public new static App Current => (App)Application.Current;

    public MainWindow? MainWindowInstance => _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        LoggingConfiguration.Initialize();
        DispatcherUnhandledException += (_, args) =>
        {
            LoggingConfiguration.LogException(args.Exception, "Unhandled UI exception.", nameof(App));
            MessageBox.Show(args.Exception.Message, "Authenticator", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var prefs = new CodesUiPreferences().Load();
        _hotkeyEnabledPreferred = prefs.GlobalHotkeyEnabled;
        ThemeService.Initialize(prefs.ThemeMode);
        SyncfusionBootstrap.Initialize();
        LoggingConfiguration.LogInfo("WPF application launch started.", nameof(App));

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _mainWindow = new MainWindow();
        MainWindow = _mainWindow;
        SyncfusionBootstrap.ApplyTo(_mainWindow);
        _mainWindow.ContentRendered += MainWindow_FirstContentRendered;
        _mainWindow.Show();

        base.OnStartup(e);
    }

    /// <summary>
    /// Tray / hotkey are not needed for first paint — defer until after ContentRendered + idle.
    /// </summary>
    private void MainWindow_FirstContentRendered(object? sender, EventArgs e)
    {
        if (sender is Window window)
            window.ContentRendered -= MainWindow_FirstContentRendered;

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, InitializeSecondaryServices);
    }

    private void InitializeSecondaryServices()
    {
        if (_secondaryInitStarted || _exiting || _mainWindow is null)
            return;
        _secondaryInitStarted = true;

        try
        {
            _tray = new TrayIconService();
            _tray.Initialize();
            _tray.OpenRequested += (_, _) => Dispatcher.Invoke(() => _mainWindow?.TryShowForUser());
            _tray.ExitRequested += (_, _) => Dispatcher.Invoke(RequestExit);

            _hotkey = new GlobalHotkeyService();
            _hotkey.Attach(_mainWindow);
            _hotkey.HotkeyPressed += (_, _) => Dispatcher.Invoke(() => _mainWindow?.TryShowForUser());
            ApplyHotkeyPreference(_hotkeyEnabledPreferred);

            LoggingConfiguration.LogInfo("Tray and global hotkey initialized (post-first-frame).", nameof(App));
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Deferred tray/hotkey init failed.", nameof(App));
        }
    }

    public void ApplyHotkeyPreference(bool enabled)
    {
        _hotkeyEnabledPreferred = enabled;
        if (_hotkey is null)
            return;

        if (enabled)
            _hotkey.TryRegister();
        else
            _hotkey.TryUnregister();
    }

    public void RequestExit()
    {
        if (_exiting)
            return;
        _exiting = true;
        LoggingConfiguration.LogInfo("Application exit requested.", nameof(App));

        try
        {
            _hotkey?.Dispose();
            _hotkey = null;
            _tray?.Dispose();
            _tray = null;
            _mainWindow?.ForceClose();
            _mainWindow = null;
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Error during RequestExit cleanup.", nameof(App));
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Drop the bridge session token file so it does not outlive the process.
        VaultNativePipeServer.Instance.Stop();
        _hotkey?.Dispose();
        _tray?.Dispose();
        LoggingConfiguration.LogInfo("WPF application exit.", nameof(App));
        LoggingConfiguration.Shutdown();
        base.OnExit(e);
    }
}
