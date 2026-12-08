using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KunciApp.Assets;
using KunciApp.Models;
using KunciApp.Services;
using KunciApp.ViewModels;
using KunciApp.Views;
using WinForms = System.Windows.Forms;

namespace KunciApp;

/// <summary>
/// KunciApp application lifecycle coordinator: single-instance management, first-run onboarding,
/// System Tray integration, process guard prompt orchestration, and visual screenshot mode.
/// </summary>
public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\KunciApp_SingleInstance_Mutex";
    private const string WakeupEventName = @"Local\KunciApp_Wakeup_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeupEvent;
    private RegisteredWaitHandle? _wakeupRegistration;

    private ConfigService? _configService;
    private PasswordService? _passwordService;
    private AppDiscoveryService? _discoveryService;
    private ProcessGuardService? _processGuardService;
    private StartupService? _startupService;

    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;

    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ToolStripMenuItem? _toggleProtectionMenuItem;
    private bool _shownMinimizeTip;
    private bool _isPromptShowing;
    private readonly Queue<UnlockRequestEventArgs> _pendingUnlockQueue = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (TryHandleScreenshotMode(e.Args))
        {
            return;
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        RegisterWakeupListener();

        _configService = new ConfigService();
        _passwordService = new PasswordService();
        _discoveryService = new AppDiscoveryService();
        _startupService = new StartupService();
        _processGuardService = new ProcessGuardService(_configService);

        _configService.ConfigChanged += OnConfigChanged;
        _processGuardService.UnlockRequested += OnUnlockRequested;

        InitializeTrayIcon();

        if (!_configService.HasMasterPassword)
        {
            var setupVm = new SetupPasswordViewModel(_configService, _passwordService);
            var setupWin = new SetupPasswordWindow(setupVm);
            bool? setupOk = setupWin.ShowDialog();
            if (setupOk != true || !_configService.HasMasterPassword)
            {
                ExitApplicationCore();
                return;
            }

            _processGuardService.Start();
            ShowDashboardWindow(requirePasswordCheck: false);
            return;
        }

        _processGuardService.Start();

        bool startMinimized = e.Args.Any(a =>
            string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        if (!startMinimized)
        {
            ShowDashboardWindow(requirePasswordCheck: _configService.Current.RequirePasswordToOpenSettings);
        }
        else
        {
            _notifyIcon?.ShowBalloonTip(
                2500,
                "KunciApp",
                "Proteksi aplikasi aktif di System Tray.",
                WinForms.ToolTipIcon.Info);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupResources();
        base.OnExit(e);
    }

    private void InitializeTrayIcon()
    {
        if (_configService is null)
        {
            return;
        }

        var menu = new WinForms.ContextMenuStrip();

        var openItem = new WinForms.ToolStripMenuItem("Buka Dashboard");
        openItem.Click += (_, _) => Dispatcher.BeginInvoke(() =>
            ShowDashboardWindow(requirePasswordCheck: _configService.Current.RequirePasswordToOpenSettings));

        var lockAllItem = new WinForms.ToolStripMenuItem("Kunci Semua Aplikasi");
        lockAllItem.Click += (_, _) => Dispatcher.BeginInvoke(LockAllFromTray);

        _toggleProtectionMenuItem = new WinForms.ToolStripMenuItem();
        _toggleProtectionMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(ToggleProtectionFromTray);

        var exitItem = new WinForms.ToolStripMenuItem("Keluar (Perlu Sandi)");
        exitItem.Click += (_, _) => Dispatcher.BeginInvoke(ExitFromTray);

        menu.Items.Add(openItem);
        menu.Items.Add(lockAllItem);
        menu.Items.Add(_toggleProtectionMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(() =>
            ShowDashboardWindow(requirePasswordCheck: _configService.Current.RequirePasswordToOpenSettings));

        UpdateTrayState();
    }

    private void UpdateTrayState()
    {
        if (_notifyIcon is null || _configService is null)
        {
            return;
        }

        bool active = _configService.Current.IsProtectionEnabled;
        _notifyIcon.Icon = AppIconProvider.GetTrayIcon(active);
        _notifyIcon.Text = active
            ? "KunciApp - Proteksi Aktif"
            : "KunciApp - Proteksi Dijeda";

        if (_toggleProtectionMenuItem is not null)
        {
            _toggleProtectionMenuItem.Text = active
                ? "Jeda Proteksi (Perlu Sandi)"
                : "Aktifkan Proteksi";
        }
    }

    private void OnConfigChanged(object? sender, AppConfig e)
    {
        Dispatcher.BeginInvoke(UpdateTrayState);
    }

    private void ShowDashboardWindow(bool requirePasswordCheck)
    {
        if (_configService is null || _passwordService is null ||
            _discoveryService is null || _processGuardService is null || _startupService is null)
        {
            return;
        }

        if (_mainWindow is { IsVisible: true })
        {
            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
            }

            _mainWindow.Activate();
            return;
        }

        if (requirePasswordCheck &&
            !PromptForPassword(PasswordPromptPurpose.OpenDashboard, "KunciApp", "kunciapp.exe"))
        {
            return;
        }

        if (_mainWindow is null)
        {
            _mainViewModel = new MainViewModel(
                _configService,
                _passwordService,
                _discoveryService,
                _processGuardService,
                _startupService,
                confirmPassword: PromptForPassword,
                requestExit: ExitApplicationCore,
                dispatcher: Dispatcher);

            _mainWindow = new MainWindow(_mainViewModel);
            _mainWindow.MinimizedToTray += OnMainWindowMinimizedToTray;
        }

        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
    }

    private void OnMainWindowMinimizedToTray(object? sender, EventArgs e)
    {
        if (_shownMinimizeTip || _notifyIcon is null)
        {
            return;
        }

        _shownMinimizeTip = true;
        _notifyIcon.ShowBalloonTip(
            2800,
            "KunciApp Tetap Berjalan",
            "KunciApp diminimalkan ke System Tray dan terus melindungi aplikasi Anda.",
            WinForms.ToolTipIcon.Info);
    }

    private void LockAllFromTray()
    {
        if (_processGuardService is null || _configService is null)
        {
            return;
        }

        _processGuardService.LockAllNow(closeRunningApps: true);
        _configService.LogSecurityEvent(
            SecurityEventType.LockTriggered,
            "KunciApp",
            "kunciapp.exe",
            "Semua aplikasi dikunci kembali melalui menu System Tray.");
        _notifyIcon?.ShowBalloonTip(
            2200,
            "KunciApp",
            "Semua aplikasi terkunci telah dikunci kembali.",
            WinForms.ToolTipIcon.Info);
    }

    private void ToggleProtectionFromTray()
    {
        if (_configService is null)
        {
            return;
        }

        bool currentlyActive = _configService.Current.IsProtectionEnabled;
        if (currentlyActive)
        {
            if (!PromptForPassword(PasswordPromptPurpose.DisableProtection, "KunciApp", "kunciapp.exe"))
            {
                return;
            }
        }

        bool nextState = !currentlyActive;
        _configService.UpdateConfig(cfg => cfg.IsProtectionEnabled = nextState);
        _configService.LogSecurityEvent(
            SecurityEventType.ProtectionToggled,
            "KunciApp",
            "kunciapp.exe",
            nextState
                ? "Proteksi diaktifkan kembali dari System Tray."
                : "Proteksi dijeda melalui System Tray.");
    }

    private void ExitFromTray()
    {
        if (!PromptForPassword(PasswordPromptPurpose.ExitApp, "KunciApp", "kunciapp.exe"))
        {
            return;
        }

        ExitApplicationCore();
    }

    private bool PromptForPassword(PasswordPromptPurpose purpose, string targetDisplayName, string targetExeName, ImageSource? icon)
    {
        if (_configService is null || _passwordService is null)
        {
            return false;
        }

        var vm = new PasswordPromptViewModel(
            _configService,
            _passwordService,
            purpose,
            targetDisplayName,
            targetExeName,
            icon);

        var prompt = new PasswordPromptWindow(vm);
        bool? result = prompt.ShowDialog();
        return result == true && prompt.IsAuthorized;
    }

    private bool PromptForPassword(PasswordPromptPurpose purpose, string targetDisplayName, string targetExeName)
        => PromptForPassword(purpose, targetDisplayName, targetExeName, icon: null);

    private void OnUnlockRequested(object? sender, UnlockRequestEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _pendingUnlockQueue.Enqueue(e);
            ProcessUnlockQueue();
        });
    }

    private void ProcessUnlockQueue()
    {
        if (_isPromptShowing || _pendingUnlockQueue.Count == 0 ||
            _processGuardService is null || _discoveryService is null)
        {
            return;
        }

        _isPromptShowing = true;
        try
        {
            while (_pendingUnlockQueue.Count > 0)
            {
                UnlockRequestEventArgs req = _pendingUnlockQueue.Dequeue();
                string iconSourcePath = !string.IsNullOrWhiteSpace(req.ExecutablePath)
                    ? req.ExecutablePath
                    : req.App.ExecutablePath;
                ImageSource? appIcon = _discoveryService.GetAppIcon(iconSourcePath);

                bool authorized = PromptForPassword(
                    PasswordPromptPurpose.UnlockApp,
                    req.App.DisplayName,
                    req.App.ExecutableName,
                    appIcon);

                if (authorized)
                {
                    _processGuardService.ApproveUnlock(req);
                }
                else
                {
                    _processGuardService.DenyUnlock(req);
                }
            }
        }
        finally
        {
            _isPromptShowing = false;
        }
    }

    private void ExitApplicationCore()
    {
        if (_mainWindow is not null)
        {
            _mainWindow.AllowFullClose = true;
            _mainWindow.Close();
            _mainWindow = null;
        }

        CleanupResources();
        Shutdown(0);
    }

    private void CleanupResources()
    {
        if (_configService is not null)
        {
            _configService.ConfigChanged -= OnConfigChanged;
        }

        if (_processGuardService is not null)
        {
            _processGuardService.UnlockRequested -= OnUnlockRequested;
            _processGuardService.Dispose();
            _processGuardService = null;
        }

        _mainViewModel?.Dispose();
        _mainViewModel = null;

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _wakeupRegistration?.Unregister(null);
        _wakeupRegistration = null;
        _wakeupEvent?.Dispose();
        _wakeupEvent = null;

        if (_singleInstanceMutex is not null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned by current thread.
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private void RegisterWakeupListener()
    {
        try
        {
            _wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeupEventName);
            _wakeupRegistration = ThreadPool.RegisterWaitForSingleObject(
                _wakeupEvent,
                (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    if (_configService is not null)
                    {
                        ShowDashboardWindow(requirePasswordCheck: _configService.Current.RequirePasswordToOpenSettings);
                    }
                }),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch
        {
            // Non-fatal if wakeup handle cannot be registered.
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var evt = EventWaitHandle.OpenExisting(WakeupEventName);
            evt.Set();
        }
        catch
        {
            // Existing instance might still be starting up.
        }
    }

    private bool TryHandleScreenshotMode(string[] args)
    {
        int idx = Array.FindIndex(args, a => string.Equals(a, "--capture-screenshots", StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || idx + 1 >= args.Length)
        {
            return false;
        }

        string outDir = Path.GetFullPath(args[idx + 1]);
        Directory.CreateDirectory(outDir);

        string tempRoot = Path.Combine(Path.GetTempPath(), $"KunciApp_Preview_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string tempConfigPath = Path.Combine(tempRoot, "config.json");
            var configService = new ConfigService(tempConfigPath);
            var passwordService = new PasswordService();
            var discoveryService = new AppDiscoveryService();
            var startupService = new StartupService(runKeySubPath: @"Software\KunciApp_Preview_Unused");
            var processGuardService = new ProcessGuardService(configService);

            // 1. SetupPasswordWindow screenshot
            var setupVm = new SetupPasswordViewModel(configService, passwordService)
            {
                Password = "Rahasia123!",
                ConfirmPassword = "Rahasia123!",
                PasswordHint = "Nama kucing kesayangan"
            };
            var setupWin = new SetupPasswordWindow(setupVm)
            {
                ShowInTaskbar = false
            };
            CaptureWindowScreenshot(setupWin, Path.Combine(outDir, "setup-password.png"));
            setupWin.Close();

            // Seed realistic config & sample logs
            var (hash, salt) = passwordService.HashPassword("Rahasia123!");
            configService.UpdateConfig(cfg =>
            {
                cfg.MasterPasswordHash = hash;
                cfg.MasterPasswordSalt = salt;
                cfg.PasswordHint = "Nama kucing kesayangan";
                cfg.IsProtectionEnabled = true;
                cfg.RequirePasswordToOpenSettings = true;
                cfg.ReLockAfterMinutes = 15;
            });

            string notepadPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
            string calcPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "calc.exe");
            string mspaintPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mspaint.exe");

            configService.AddLockedApp(new LockedAppEntry
            {
                DisplayName = "Roblox Player",
                ExecutableName = "robloxplayerbeta.exe",
                ExecutablePath = notepadPath,
                IsEnabled = true
            });
            configService.AddLockedApp(new LockedAppEntry
            {
                DisplayName = "Minecraft Launcher",
                ExecutableName = "minecraft.exe",
                ExecutablePath = calcPath,
                IsEnabled = true
            });
            configService.AddLockedApp(new LockedAppEntry
            {
                DisplayName = "Steam Client",
                ExecutableName = "steam.exe",
                ExecutablePath = mspaintPath,
                IsEnabled = false
            });

            processGuardService.GrantUnlock("minecraft.exe");

            configService.LogSecurityEvent(
                SecurityEventType.UnlockFailed,
                "Roblox Player",
                "robloxplayerbeta.exe",
                "Percobaan sandi salah untuk Roblox Player (ke-2).");
            configService.LogSecurityEvent(
                SecurityEventType.UnlockSucceeded,
                "Minecraft Launcher",
                "minecraft.exe",
                "Akses Minecraft Launcher dibuka untuk 15 menit.");
            configService.LogSecurityEvent(
                SecurityEventType.LockTriggered,
                "Roblox Player",
                "robloxplayerbeta.exe",
                "Aplikasi Roblox Player dijeda sambil menunggu sandi.");

            // 2. MainWindow screenshots across key tabs
            var mainVm = new MainViewModel(
                configService,
                passwordService,
                discoveryService,
                processGuardService,
                startupService,
                dispatcher: Dispatcher);

            mainVm.SeedPreviewDiscovery(
                running: new[]
                {
                    new DiscoveredApp
                    {
                        DisplayName = "Google Chrome",
                        ExecutableName = "chrome.exe",
                        ExecutablePath = notepadPath,
                        WindowTitle = "YouTube - Google Chrome",
                        Source = "Running",
                        IconPath = notepadPath
                    },
                    new DiscoveredApp
                    {
                        DisplayName = "Discord",
                        ExecutableName = "discord.exe",
                        ExecutablePath = mspaintPath,
                        WindowTitle = "Discord",
                        Source = "Running",
                        IconPath = mspaintPath
                    }
                },
                installed: new[]
                {
                    new DiscoveredApp
                    {
                        DisplayName = "Roblox Player",
                        ExecutableName = "robloxplayerbeta.exe",
                        ExecutablePath = notepadPath,
                        Source = "Desktop",
                        IconPath = notepadPath
                    },
                    new DiscoveredApp
                    {
                        DisplayName = "Minecraft Launcher",
                        ExecutableName = "minecraft.exe",
                        ExecutablePath = calcPath,
                        Source = "StartMenu",
                        IconPath = calcPath
                    },
                    new DiscoveredApp
                    {
                        DisplayName = "Valorant",
                        ExecutableName = "valorant.exe",
                        ExecutablePath = mspaintPath,
                        Source = "Desktop",
                        IconPath = mspaintPath
                    },
                    new DiscoveredApp
                    {
                        DisplayName = "Visual Studio Code",
                        ExecutableName = "code.exe",
                        ExecutablePath = notepadPath,
                        Source = "StartMenu",
                        IconPath = notepadPath
                    }
                });

            var mainWin = new MainWindow(mainVm)
            {
                AllowFullClose = true,
                ShowInTaskbar = false
            };

            mainVm.SelectedTab = DashboardTab.LockedApps;
            CaptureWindowScreenshot(mainWin, Path.Combine(outDir, "dashboard-locked-apps.png"));

            mainVm.SelectedTab = DashboardTab.AddApps;
            CaptureWindowScreenshot(mainWin, Path.Combine(outDir, "dashboard-add-apps.png"), hideAfter: false);

            mainVm.SelectedTab = DashboardTab.SecurityHistory;
            CaptureWindowScreenshot(mainWin, Path.Combine(outDir, "dashboard-history.png"), hideAfter: false);

            mainVm.SelectedTab = DashboardTab.Settings;
            CaptureWindowScreenshot(mainWin, Path.Combine(outDir, "dashboard-settings.png"));
            mainWin.Close();
            mainVm.Dispose();

            // 3. PasswordPromptWindow screenshot (with error + hint shown)
            var promptVm = new PasswordPromptViewModel(
                configService,
                passwordService,
                PasswordPromptPurpose.UnlockApp,
                "Roblox Player",
                "robloxplayerbeta.exe",
                discoveryService.GetAppIcon(notepadPath));
            promptVm.TriggerPreviewWrongAttempt("Sandi salah. Sisa 1 percobaan sebelum jeda keamanan.");

            var promptWin = new PasswordPromptWindow(promptVm)
            {
                ShowInTaskbar = false
            };
            CaptureWindowScreenshot(promptWin, Path.Combine(outDir, "password-prompt.png"));
            promptWin.Close();
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }

        Shutdown(0);
        return true;
    }

    private static void CaptureWindowScreenshot(Window window, string outputPath, bool hideAfter = true)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }

        // Pump dispatcher frames so layout, bindings, and styles finish rendering.
        PumpDispatcher();
        window.UpdateLayout();
        PumpDispatcher();

        var source = PresentationSource.FromVisual(window);
        double dpiScaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiScaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        int pixelWidth = Math.Max(1, (int)Math.Ceiling(window.ActualWidth * dpiScaleX));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(window.ActualHeight * dpiScaleY));

        var rtb = new RenderTargetBitmap(
            pixelWidth,
            pixelHeight,
            96.0 * dpiScaleX,
            96.0 * dpiScaleY,
            PixelFormats.Pbgra32);
        rtb.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
        encoder.Save(fs);

        if (hideAfter)
        {
            window.Hide();
        }
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }
}
