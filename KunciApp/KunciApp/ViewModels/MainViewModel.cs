using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using KunciApp.Assets;
using KunciApp.Models;
using KunciApp.Services;
using MediaColor = System.Windows.Media.Color;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace KunciApp.ViewModels;

public enum DashboardTab
{
    LockedApps,
    AddApps,
    SecurityHistory,
    Settings
}

public sealed record ReLockOption(int Minutes, string Label)
{
    public override string ToString() => Label;
}

public sealed class LockedAppItemViewModel : ObservableObject
{
    private readonly Action<LockedAppItemViewModel, bool> _onToggleEnabled;
    private bool _isEnabled;
    private bool _isCurrentlyUnlocked;
    private string _statusText = "Terkunci";
    private string _expiryDetail = string.Empty;

    public LockedAppItemViewModel(
        LockedAppEntry entry,
        ImageSource? icon,
        bool isCurrentlyUnlocked,
        DateTimeOffset? expiresAt,
        Action<LockedAppItemViewModel, bool> onToggleEnabled,
        Action<LockedAppItemViewModel> onRemove,
        Action<LockedAppItemViewModel> onLockNow)
    {
        Id = entry.Id;
        DisplayName = entry.DisplayName;
        ExecutableName = entry.ExecutableName;
        ExecutablePath = entry.ExecutablePath;
        Icon = icon ?? AppIconProvider.GetWindowIcon();
        _isEnabled = entry.IsEnabled;
        _isToggleSyncing = true;
        _onToggleEnabled = onToggleEnabled;

        RemoveCommand = new RelayCommand(() => onRemove(this));
        LockNowCommand = new RelayCommand(() => onLockNow(this));

        UpdateUnlockStatus(isCurrentlyUnlocked, expiresAt);
        _isToggleSyncing = false;
    }

    private bool _isToggleSyncing;

    public string Id { get; }
    public string DisplayName { get; }
    public string ExecutableName { get; }
    public string ExecutablePath { get; }
    public ImageSource Icon { get; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                RefreshStatusLabels(null);
                if (!_isToggleSyncing)
                {
                    _onToggleEnabled(this, value);
                }
            }
        }
    }

    public bool IsCurrentlyUnlocked
    {
        get => _isCurrentlyUnlocked;
        private set => SetProperty(ref _isCurrentlyUnlocked, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ExpiryDetail
    {
        get => _expiryDetail;
        private set => SetProperty(ref _expiryDetail, value);
    }

    public System.Windows.Media.Brush StatusBackground { get; private set; } =
        new SolidColorBrush(MediaColor.FromRgb(54, 24, 34));

    public System.Windows.Media.Brush StatusForeground { get; private set; } =
        new SolidColorBrush(MediaColor.FromRgb(252, 165, 165));

    public RelayCommand RemoveCommand { get; }
    public RelayCommand LockNowCommand { get; }

    public void UpdateUnlockStatus(bool isCurrentlyUnlocked, DateTimeOffset? expiresAt)
    {
        IsCurrentlyUnlocked = isCurrentlyUnlocked;
        RefreshStatusLabels(expiresAt);
    }

    private void RefreshStatusLabels(DateTimeOffset? expiresAt)
    {
        if (!IsEnabled)
        {
            StatusText = "Nonaktif";
            ExpiryDetail = "Kunci dijeda untuk aplikasi ini";
            StatusBackground = new SolidColorBrush(MediaColor.FromRgb(30, 41, 59));
            StatusForeground = new SolidColorBrush(MediaColor.FromRgb(148, 163, 184));
        }
        else if (IsCurrentlyUnlocked)
        {
            StatusText = "Sedang Dibuka";
            if (expiresAt is { } exp)
            {
                int mins = Math.Max(1, (int)Math.Ceiling((exp - DateTimeOffset.UtcNow).TotalMinutes));
                ExpiryDetail = $"Terkunci otomatis dalam ~{mins} menit";
            }
            else
            {
                ExpiryDetail = "Terbuka sampai aplikasi ditutup";
            }

            StatusBackground = new SolidColorBrush(MediaColor.FromRgb(16, 46, 41));
            StatusForeground = new SolidColorBrush(MediaColor.FromRgb(110, 231, 183));
        }
        else
        {
            StatusText = "Terkunci";
            ExpiryDetail = string.IsNullOrWhiteSpace(ExecutablePath) ? ExecutableName : ExecutablePath;
            StatusBackground = new SolidColorBrush(MediaColor.FromRgb(30, 35, 71));
            StatusForeground = new SolidColorBrush(MediaColor.FromRgb(165, 180, 252));
        }

        OnPropertyChanged(nameof(StatusBackground));
        OnPropertyChanged(nameof(StatusForeground));
    }
}

public sealed class DiscoveredAppItemViewModel : ObservableObject
{
    private bool _isAlreadyLocked;

    public DiscoveredAppItemViewModel(
        DiscoveredApp model,
        ImageSource? icon,
        bool isAlreadyLocked,
        Action<DiscoveredAppItemViewModel> onLock)
    {
        Model = model;
        DisplayName = model.DisplayName;
        ExecutableName = model.ExecutableName;
        ExecutablePath = model.ExecutablePath;
        WindowTitle = model.WindowTitle;
        SourceLabel = model.Source switch
        {
            "Running" => "Sedang Berjalan",
            "Desktop" => "Desktop",
            "StartMenu" => "Menu Mulai",
            _ => "Aplikasi"
        };
        Icon = icon ?? AppIconProvider.GetWindowIcon();
        _isAlreadyLocked = isAlreadyLocked;
        LockCommand = new RelayCommand(() => onLock(this), () => !IsAlreadyLocked);
    }

    public DiscoveredApp Model { get; }
    public string DisplayName { get; }
    public string ExecutableName { get; }
    public string ExecutablePath { get; }
    public string WindowTitle { get; }
    public string SourceLabel { get; }
    public ImageSource Icon { get; }

    public bool IsAlreadyLocked
    {
        get => _isAlreadyLocked;
        set
        {
            if (SetProperty(ref _isAlreadyLocked, value))
            {
                OnPropertyChanged(nameof(ButtonText));
                LockCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ButtonText => IsAlreadyLocked ? "Sudah Dikunci" : "+ Kunci";

    public RelayCommand LockCommand { get; }
}

public sealed class SecurityLogItemViewModel
{
    public SecurityLogItemViewModel(SecurityLogEntry entry)
    {
        TimestampText = entry.Timestamp.ToLocalTime().ToString("dd MMM yyyy, HH:mm:ss");
        AppName = string.IsNullOrWhiteSpace(entry.AppName) ? "KunciApp" : entry.AppName;
        Details = entry.Details;

        (BadgeText, BadgeBackground, BadgeForeground) = entry.EventType switch
        {
            SecurityEventType.LockTriggered => (
                "Dikunci",
                new SolidColorBrush(MediaColor.FromRgb(30, 35, 71)),
                new SolidColorBrush(MediaColor.FromRgb(165, 180, 252))),
            SecurityEventType.UnlockSucceeded => (
                "Dibuka",
                new SolidColorBrush(MediaColor.FromRgb(16, 46, 41)),
                new SolidColorBrush(MediaColor.FromRgb(110, 231, 183))),
            SecurityEventType.UnlockFailed => (
                "Sandi Salah",
                new SolidColorBrush(MediaColor.FromRgb(54, 24, 34)),
                new SolidColorBrush(MediaColor.FromRgb(252, 165, 165))),
            SecurityEventType.UnlockDenied => (
                "Dibatalkan",
                new SolidColorBrush(MediaColor.FromRgb(49, 36, 18)),
                new SolidColorBrush(MediaColor.FromRgb(252, 211, 77))),
            SecurityEventType.ProtectionToggled => (
                "Proteksi",
                new SolidColorBrush(MediaColor.FromRgb(30, 41, 59)),
                new SolidColorBrush(MediaColor.FromRgb(147, 197, 253))),
            SecurityEventType.AppAdded => (
                "Ditambahkan",
                new SolidColorBrush(MediaColor.FromRgb(16, 46, 41)),
                new SolidColorBrush(MediaColor.FromRgb(110, 231, 183))),
            SecurityEventType.AppRemoved => (
                "Dihapus",
                new SolidColorBrush(MediaColor.FromRgb(49, 36, 18)),
                new SolidColorBrush(MediaColor.FromRgb(252, 211, 77))),
            _ => (
                "Pengaturan",
                new SolidColorBrush(MediaColor.FromRgb(30, 41, 59)),
                new SolidColorBrush(MediaColor.FromRgb(203, 213, 225)))
        };
    }

    public string TimestampText { get; }
    public string AppName { get; }
    public string Details { get; }
    public string BadgeText { get; }
    public System.Windows.Media.Brush BadgeBackground { get; }
    public System.Windows.Media.Brush BadgeForeground { get; }
}

/// <summary>
/// Main ViewModel powering the KunciApp Dashboard (Locked Apps, Add Apps, Security History, Settings).
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _configService;
    private readonly PasswordService _passwordService;
    private readonly AppDiscoveryService _discoveryService;
    private readonly ProcessGuardService _processGuardService;
    private readonly StartupService _startupService;
    private readonly Dispatcher _dispatcher;

    private readonly Func<PasswordPromptPurpose, string, string, bool>? _confirmPassword;
    private readonly Action? _requestExit;

    private readonly List<DiscoveredApp> _allRunningApps = new();
    private readonly List<DiscoveredApp> _allInstalledApps = new();

    private DashboardTab _selectedTab = DashboardTab.LockedApps;
    private bool _isProtectionEnabled;
    private string _searchQuery = string.Empty;
    private bool _isScanningApps;
    private string? _bannerMessage;
    private bool _isBannerError;
    private bool _suppressProtectionConfirm;

    // Settings state
    private bool _autoStartWithWindows;
    private bool _requirePasswordToOpenSettings;
    private ReLockOption _selectedReLockOption;
    private string _currentPasswordInput = string.Empty;
    private string _newPasswordInput = string.Empty;
    private string _confirmNewPasswordInput = string.Empty;
    private string _passwordHintInput = string.Empty;
    private string? _settingsFeedback;
    private bool _isSettingsFeedbackError;

    public MainViewModel(
        ConfigService configService,
        PasswordService passwordService,
        AppDiscoveryService discoveryService,
        ProcessGuardService processGuardService,
        StartupService startupService,
        Func<PasswordPromptPurpose, string, string, bool>? confirmPassword = null,
        Action? requestExit = null,
        Dispatcher? dispatcher = null)
    {
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _passwordService = passwordService ?? throw new ArgumentNullException(nameof(passwordService));
        _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
        _processGuardService = processGuardService ?? throw new ArgumentNullException(nameof(processGuardService));
        _startupService = startupService ?? throw new ArgumentNullException(nameof(startupService));
        _confirmPassword = confirmPassword;
        _requestExit = requestExit;
        _dispatcher = dispatcher ?? System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        ReLockOptions = new List<ReLockOption>
        {
            new(0, "Sampai aplikasi ditutup"),
            new(5, "5 menit setelah dibuka"),
            new(15, "15 menit setelah dibuka"),
            new(30, "30 menit setelah dibuka"),
            new(60, "60 menit setelah dibuka")
        };

        _selectedReLockOption = ReLockOptions[0];

        LockAllNowCommand = new RelayCommand(ExecuteLockAllNow);
        RefreshDiscoveryCommand = new RelayCommand(() => _ = RefreshDiscoveredAppsAsync());
        BrowseExeCommand = new RelayCommand(ExecuteBrowseExe);
        ClearLogsCommand = new RelayCommand(ExecuteClearLogs);
        ChangePasswordCommand = new RelayCommand(ExecuteChangePassword);
        SaveHintCommand = new RelayCommand(ExecuteSaveHint);
        ClearHintCommand = new RelayCommand(ExecuteClearHint);
        ExitAppCommand = new RelayCommand(ExecuteExitApp);
        DismissBannerCommand = new RelayCommand(() => BannerMessage = null);

        _configService.ConfigChanged += OnConfigChanged;
        _processGuardService.UnlockStateChanged += OnUnlockStateChanged;

        SyncFromConfig();
    }

    public ObservableCollection<LockedAppItemViewModel> LockedApps { get; } = new();
    public ObservableCollection<DiscoveredAppItemViewModel> FilteredRunningApps { get; } = new();
    public ObservableCollection<DiscoveredAppItemViewModel> FilteredInstalledApps { get; } = new();
    public ObservableCollection<SecurityLogItemViewModel> ActivityLogs { get; } = new();
    public IReadOnlyList<ReLockOption> ReLockOptions { get; }

    public DashboardTab SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetProperty(ref _selectedTab, value) && value == DashboardTab.AddApps &&
                _allRunningApps.Count == 0 && _allInstalledApps.Count == 0)
            {
                _ = RefreshDiscoveredAppsAsync();
            }
        }
    }

    public bool IsProtectionEnabled
    {
        get => _isProtectionEnabled;
        set
        {
            if (_isProtectionEnabled == value)
            {
                return;
            }

            if (!_suppressProtectionConfirm && !value && _confirmPassword is not null)
            {
                bool allowed = _confirmPassword(
                    PasswordPromptPurpose.DisableProtection,
                    "KunciApp",
                    "kunciapp.exe");
                if (!allowed)
                {
                    OnPropertyChanged(nameof(IsProtectionEnabled));
                    return;
                }
            }

            SetProperty(ref _isProtectionEnabled, value);
            OnPropertyChanged(nameof(ProtectionStatusTitle));
            OnPropertyChanged(nameof(ProtectionStatusSubtitle));

            _configService.UpdateConfig(cfg => cfg.IsProtectionEnabled = value);
            _configService.LogSecurityEvent(
                SecurityEventType.ProtectionToggled,
                "KunciApp",
                "kunciapp.exe",
                value ? "Proteksi KunciApp diaktifkan." : "Proteksi KunciApp dijeda sementara.");

            ShowBanner(
                value ? "Proteksi aktif. Aplikasi terkunci diawasi." : "Proteksi dijeda sementara.",
                isError: false);
        }
    }

    public string ProtectionStatusTitle => IsProtectionEnabled ? "Proteksi Aktif" : "Proteksi Dijeda";

    public string ProtectionStatusSubtitle => IsProtectionEnabled
        ? "Aplikasi & game terkunci diawasi otomatis"
        : "Penguncian sementara dinonaktifkan";

    public int LockedAppsCount => LockedApps.Count;
    public int ActiveLockedCount => LockedApps.Count(a => a.IsEnabled);
    public int UnlockedNowCount => LockedApps.Count(a => a.IsCurrentlyUnlocked);
    public int TotalLogsCount => ActivityLogs.Count;
    public bool HasLockedApps => LockedApps.Count > 0;
    public bool HasRunningApps => FilteredRunningApps.Count > 0;
    public bool HasInstalledApps => FilteredInstalledApps.Count > 0;
    public bool HasActivityLogs => ActivityLogs.Count > 0;

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                ApplyDiscoveryFilter();
            }
        }
    }

    public bool IsScanningApps
    {
        get => _isScanningApps;
        private set => SetProperty(ref _isScanningApps, value);
    }

    public string? BannerMessage
    {
        get => _bannerMessage;
        private set => SetProperty(ref _bannerMessage, value);
    }

    public bool IsBannerError
    {
        get => _isBannerError;
        private set => SetProperty(ref _isBannerError, value);
    }

    public bool AutoStartWithWindows
    {
        get => _autoStartWithWindows;
        set
        {
            if (SetProperty(ref _autoStartWithWindows, value))
            {
                bool ok = _startupService.SetAutoStart(value);
                if (!ok)
                {
                    _autoStartWithWindows = !value;
                    OnPropertyChanged(nameof(AutoStartWithWindows));
                    ShowSettingsFeedback("Gagal mengubah pengaturan startup Windows.", isError: true);
                    return;
                }

                _configService.UpdateConfig(cfg => cfg.AutoStartWithWindows = value);
                _configService.LogSecurityEvent(
                    SecurityEventType.ConfigChanged,
                    "KunciApp",
                    "kunciapp.exe",
                    value
                        ? "Jalankan otomatis saat Windows nyala diaktifkan."
                        : "Jalankan otomatis saat Windows nyala dinonaktifkan.");
                ShowSettingsFeedback(
                    value ? "KunciApp akan berjalan otomatis saat Windows menyala." : "Auto-start Windows dinonaktifkan.",
                    isError: false);
            }
        }
    }

    public bool RequirePasswordToOpenSettings
    {
        get => _requirePasswordToOpenSettings;
        set
        {
            if (SetProperty(ref _requirePasswordToOpenSettings, value))
            {
                _configService.UpdateConfig(cfg => cfg.RequirePasswordToOpenSettings = value);
                _configService.LogSecurityEvent(
                    SecurityEventType.ConfigChanged,
                    "KunciApp",
                    "kunciapp.exe",
                    value
                        ? "Wajib sandi saat membuka Dashboard diaktifkan."
                        : "Wajib sandi saat membuka Dashboard dinonaktifkan.");
                ShowSettingsFeedback("Pengaturan keamanan Dashboard disimpan.", isError: false);
            }
        }
    }

    public ReLockOption SelectedReLockOption
    {
        get => _selectedReLockOption;
        set
        {
            if (value is not null && SetProperty(ref _selectedReLockOption, value))
            {
                _configService.UpdateConfig(cfg => cfg.ReLockAfterMinutes = value.Minutes);
                _configService.LogSecurityEvent(
                    SecurityEventType.ConfigChanged,
                    "KunciApp",
                    "kunciapp.exe",
                    $"Timer kunci ulang otomatis diubah ke: {value.Label}.");
                ShowSettingsFeedback($"Timer kunci ulang diatur: {value.Label}.", isError: false);
            }
        }
    }

    public string CurrentPasswordInput
    {
        get => _currentPasswordInput;
        set => SetProperty(ref _currentPasswordInput, value);
    }

    public string NewPasswordInput
    {
        get => _newPasswordInput;
        set => SetProperty(ref _newPasswordInput, value);
    }

    public string ConfirmNewPasswordInput
    {
        get => _confirmNewPasswordInput;
        set => SetProperty(ref _confirmNewPasswordInput, value);
    }

    public string PasswordHintInput
    {
        get => _passwordHintInput;
        set => SetProperty(ref _passwordHintInput, value);
    }

    public string? SettingsFeedback
    {
        get => _settingsFeedback;
        private set => SetProperty(ref _settingsFeedback, value);
    }

    public bool IsSettingsFeedbackError
    {
        get => _isSettingsFeedbackError;
        private set => SetProperty(ref _isSettingsFeedbackError, value);
    }

    public RelayCommand LockAllNowCommand { get; }
    public RelayCommand RefreshDiscoveryCommand { get; }
    public RelayCommand BrowseExeCommand { get; }
    public RelayCommand ClearLogsCommand { get; }
    public RelayCommand ChangePasswordCommand { get; }
    public RelayCommand SaveHintCommand { get; }
    public RelayCommand ClearHintCommand { get; }
    public RelayCommand ExitAppCommand { get; }
    public RelayCommand DismissBannerCommand { get; }

    /// <summary>
    /// Populates discovered apps directly for offline UI preview/screenshot verification.
    /// </summary>
    public void SeedPreviewDiscovery(IEnumerable<DiscoveredApp> running, IEnumerable<DiscoveredApp> installed)
    {
        _allRunningApps.Clear();
        _allRunningApps.AddRange(running);
        _allInstalledApps.Clear();
        _allInstalledApps.AddRange(installed);
        ApplyDiscoveryFilter();
    }

    public async Task RefreshDiscoveredAppsAsync()
    {
        if (IsScanningApps)
        {
            return;
        }

        IsScanningApps = true;
        try
        {
            var (running, installed) = await Task.Run(() =>
            {
                var r = _discoveryService.GetRunningApps();
                var i = _discoveryService.GetInstalledApps();
                return (r, i);
            });

            _allRunningApps.Clear();
            _allRunningApps.AddRange(running);
            _allInstalledApps.Clear();
            _allInstalledApps.AddRange(installed);

            ApplyDiscoveryFilter();
        }
        finally
        {
            IsScanningApps = false;
        }
    }

    private void OnConfigChanged(object? sender, AppConfig e)
    {
        _dispatcher.BeginInvoke(SyncFromConfig);
    }

    private void OnUnlockStateChanged(object? sender, EventArgs e)
    {
        _dispatcher.BeginInvoke(RefreshUnlockStatesOnly);
    }

    private void SyncFromConfig()
    {
        AppConfig cfg = _configService.Current;

        _suppressProtectionConfirm = true;
        try
        {
            if (_isProtectionEnabled != cfg.IsProtectionEnabled)
            {
                _isProtectionEnabled = cfg.IsProtectionEnabled;
                OnPropertyChanged(nameof(IsProtectionEnabled));
                OnPropertyChanged(nameof(ProtectionStatusTitle));
                OnPropertyChanged(nameof(ProtectionStatusSubtitle));
            }
        }
        finally
        {
            _suppressProtectionConfirm = false;
        }

        _autoStartWithWindows = cfg.AutoStartWithWindows || _startupService.IsAutoStartEnabled();
        OnPropertyChanged(nameof(AutoStartWithWindows));

        _requirePasswordToOpenSettings = cfg.RequirePasswordToOpenSettings;
        OnPropertyChanged(nameof(RequirePasswordToOpenSettings));

        _selectedReLockOption = ReLockOptions.FirstOrDefault(o => o.Minutes == cfg.ReLockAfterMinutes)
            ?? ReLockOptions[0];
        OnPropertyChanged(nameof(SelectedReLockOption));

        _passwordHintInput = cfg.PasswordHint ?? string.Empty;
        OnPropertyChanged(nameof(PasswordHintInput));

        var grants = _processGuardService.GetActiveUnlockGrants()
            .ToDictionary(g => g.ExecutableName, g => g, StringComparer.OrdinalIgnoreCase);

        LockedApps.Clear();
        foreach (LockedAppEntry entry in cfg.LockedApps.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            string norm = LockedAppEntry.NormalizeExecutableName(entry.ExecutableName);
            bool unlocked = grants.TryGetValue(norm, out UnlockGrantInfo? grant);
            ImageSource? icon = _discoveryService.GetAppIcon(entry.ExecutablePath);

            LockedApps.Add(new LockedAppItemViewModel(
                entry,
                icon,
                unlocked,
                grant?.ExpiresAt,
                OnToggleLockedApp,
                OnRemoveLockedApp,
                OnLockSingleAppNow));
        }

        ActivityLogs.Clear();
        foreach (SecurityLogEntry log in cfg.ActivityLogs)
        {
            ActivityLogs.Add(new SecurityLogItemViewModel(log));
        }

        UpdateLockedFlagsInDiscovery();
        RaiseCountProperties();
    }

    private void RefreshUnlockStatesOnly()
    {
        var grants = _processGuardService.GetActiveUnlockGrants()
            .ToDictionary(g => g.ExecutableName, g => g, StringComparer.OrdinalIgnoreCase);

        foreach (LockedAppItemViewModel item in LockedApps)
        {
            string norm = LockedAppEntry.NormalizeExecutableName(item.ExecutableName);
            bool unlocked = grants.TryGetValue(norm, out UnlockGrantInfo? grant);
            item.UpdateUnlockStatus(unlocked, grant?.ExpiresAt);
        }

        RaiseCountProperties();
    }

    private void ApplyDiscoveryFilter()
    {
        string query = SearchQuery?.Trim() ?? string.Empty;
        var lockedExeSet = _configService.Current.LockedApps
            .Select(a => LockedAppEntry.NormalizeExecutableName(a.ExecutableName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        FilteredRunningApps.Clear();
        foreach (DiscoveredApp app in _allRunningApps)
        {
            if (MatchesQuery(app, query))
            {
                bool isLocked = lockedExeSet.Contains(LockedAppEntry.NormalizeExecutableName(app.ExecutableName));
                FilteredRunningApps.Add(new DiscoveredAppItemViewModel(
                    app,
                    _discoveryService.GetAppIcon(app.IconPath ?? app.ExecutablePath),
                    isLocked,
                    OnLockDiscoveredApp));
            }
        }

        FilteredInstalledApps.Clear();
        foreach (DiscoveredApp app in _allInstalledApps)
        {
            if (MatchesQuery(app, query))
            {
                bool isLocked = lockedExeSet.Contains(LockedAppEntry.NormalizeExecutableName(app.ExecutableName));
                FilteredInstalledApps.Add(new DiscoveredAppItemViewModel(
                    app,
                    _discoveryService.GetAppIcon(app.IconPath ?? app.ExecutablePath),
                    isLocked,
                    OnLockDiscoveredApp));
            }
        }

        OnPropertyChanged(nameof(HasRunningApps));
        OnPropertyChanged(nameof(HasInstalledApps));
    }

    private void UpdateLockedFlagsInDiscovery()
    {
        var lockedExeSet = _configService.Current.LockedApps
            .Select(a => LockedAppEntry.NormalizeExecutableName(a.ExecutableName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (DiscoveredAppItemViewModel item in FilteredRunningApps)
        {
            item.IsAlreadyLocked = lockedExeSet.Contains(LockedAppEntry.NormalizeExecutableName(item.ExecutableName));
        }

        foreach (DiscoveredAppItemViewModel item in FilteredInstalledApps)
        {
            item.IsAlreadyLocked = lockedExeSet.Contains(LockedAppEntry.NormalizeExecutableName(item.ExecutableName));
        }
    }

    private static bool MatchesQuery(DiscoveredApp app, string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        return app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               app.ExecutableName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               app.WindowTitle.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void OnToggleLockedApp(LockedAppItemViewModel item, bool isEnabled)
    {
        _configService.SetLockedAppEnabled(item.Id, isEnabled);
        if (!isEnabled)
        {
            _processGuardService.LockAppNow(item.ExecutableName, closeRunningApp: false);
        }

        ShowBanner(
            isEnabled
                ? $"Kunci untuk {item.DisplayName} diaktifkan."
                : $"Kunci untuk {item.DisplayName} dijeda.",
            isError: false);
    }

    private void OnRemoveLockedApp(LockedAppItemViewModel item)
    {
        _processGuardService.LockAppNow(item.ExecutableName, closeRunningApp: false);
        if (_configService.RemoveLockedApp(item.Id))
        {
            ShowBanner($"{item.DisplayName} dihapus dari daftar kunci.", isError: false);
        }
    }

    private void OnLockSingleAppNow(LockedAppItemViewModel item)
    {
        _processGuardService.LockAppNow(item.ExecutableName, closeRunningApp: true);
        _configService.LogSecurityEvent(
            SecurityEventType.LockTriggered,
            item.DisplayName,
            item.ExecutableName,
            $"{item.DisplayName} dikunci kembali secara manual.");
        ShowBanner($"{item.DisplayName} dikunci kembali.", isError: false);
    }

    private void OnLockDiscoveredApp(DiscoveredAppItemViewModel item)
    {
        AddLockedAppCore(item.DisplayName, item.ExecutableName, item.ExecutablePath);
    }

    private void ExecuteBrowseExe()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Pilih File Aplikasi atau Game (.exe)",
            Filter = "Aplikasi Windows (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        string filePath = dialog.FileName;
        string normalized = LockedAppEntry.NormalizeExecutableName(filePath);
        if (ProcessGuardService.IsProtectedSystemProcess(normalized))
        {
            ShowBanner(
                $"'{Path.GetFileName(filePath)}' adalah proses sistem Windows penting dan tidak boleh dikunci.",
                isError: true);
            return;
        }

        string displayName = AppDiscoveryService.GetFriendlyDisplayName(filePath);
        AddLockedAppCore(displayName, normalized, filePath);
    }

    private void AddLockedAppCore(string displayName, string executableName, string executablePath)
    {
        string normalized = LockedAppEntry.NormalizeExecutableName(
            string.IsNullOrWhiteSpace(executableName) ? executablePath : executableName);

        if (ProcessGuardService.IsProtectedSystemProcess(normalized))
        {
            ShowBanner("Proses sistem Windows tidak dapat dikunci demi stabilitas sistem.", isError: true);
            return;
        }

        bool added = _configService.AddLockedApp(new LockedAppEntry
        {
            DisplayName = displayName,
            ExecutableName = normalized,
            ExecutablePath = executablePath,
            IsEnabled = true
        });

        if (added)
        {
            ShowBanner($"{displayName} ({normalized}) berhasil ditambahkan ke daftar kunci.", isError: false);
        }
        else
        {
            ShowBanner($"{displayName} ({normalized}) sudah ada di daftar kunci.", isError: true);
        }
    }

    private void ExecuteLockAllNow()
    {
        _processGuardService.LockAllNow(closeRunningApps: true);
        _configService.LogSecurityEvent(
            SecurityEventType.LockTriggered,
            "KunciApp",
            "kunciapp.exe",
            "Semua aplikasi dikunci kembali secara manual.");
        ShowBanner("Semua aplikasi terkunci telah dikunci kembali.", isError: false);
    }

    private void ExecuteClearLogs()
    {
        _configService.ClearActivityLogs();
        ShowBanner("Riwayat keamanan dibersihkan.", isError: false);
    }

    private void ExecuteChangePassword()
    {
        AppConfig cfg = _configService.Current;
        if (!_passwordService.VerifyPassword(CurrentPasswordInput, cfg.MasterPasswordHash, cfg.MasterPasswordSalt))
        {
            ShowSettingsFeedback("Sandi saat ini salah.", isError: true);
            return;
        }

        PasswordValidationResult validation = _passwordService.ValidatePassword(NewPasswordInput);
        if (!validation.IsValid)
        {
            ShowSettingsFeedback(validation.ErrorMessage ?? "Sandi baru tidak valid.", isError: true);
            return;
        }

        if (!string.Equals(NewPasswordInput, ConfirmNewPasswordInput, StringComparison.Ordinal))
        {
            ShowSettingsFeedback("Konfirmasi sandi baru tidak cocok.", isError: true);
            return;
        }

        var (hash, salt) = _passwordService.HashPassword(NewPasswordInput);
        string? hint = string.IsNullOrWhiteSpace(PasswordHintInput) ? null : PasswordHintInput.Trim();

        _configService.UpdateConfig(c =>
        {
            c.MasterPasswordHash = hash;
            c.MasterPasswordSalt = salt;
            c.PasswordHint = hint;
        });

        _configService.LogSecurityEvent(
            SecurityEventType.ConfigChanged,
            "KunciApp",
            "kunciapp.exe",
            "Sandi utama berhasil diperbarui.");

        CurrentPasswordInput = string.Empty;
        NewPasswordInput = string.Empty;
        ConfirmNewPasswordInput = string.Empty;
        ShowSettingsFeedback("Sandi utama berhasil diperbarui.", isError: false);
    }

    private void ExecuteSaveHint()
    {
        string? hint = string.IsNullOrWhiteSpace(PasswordHintInput) ? null : PasswordHintInput.Trim();
        _configService.UpdateConfig(c => c.PasswordHint = hint);
        _configService.LogSecurityEvent(
            SecurityEventType.ConfigChanged,
            "KunciApp",
            "kunciapp.exe",
            hint is null ? "Petunjuk sandi dihapus." : "Petunjuk sandi diperbarui.");
        ShowSettingsFeedback(
            hint is null ? "Petunjuk sandi dihapus." : "Petunjuk sandi berhasil disimpan.",
            isError: false);
    }

    private void ExecuteClearHint()
    {
        PasswordHintInput = string.Empty;
        ExecuteSaveHint();
    }

    private void ExecuteExitApp()
    {
        if (_confirmPassword is not null &&
            !_confirmPassword(PasswordPromptPurpose.ExitApp, "KunciApp", "kunciapp.exe"))
        {
            return;
        }

        _requestExit?.Invoke();
    }

    private void ShowBanner(string message, bool isError)
    {
        IsBannerError = isError;
        BannerMessage = message;
    }

    private void ShowSettingsFeedback(string message, bool isError)
    {
        IsSettingsFeedbackError = isError;
        SettingsFeedback = message;
    }

    private void RaiseCountProperties()
    {
        OnPropertyChanged(nameof(LockedAppsCount));
        OnPropertyChanged(nameof(ActiveLockedCount));
        OnPropertyChanged(nameof(UnlockedNowCount));
        OnPropertyChanged(nameof(TotalLogsCount));
        OnPropertyChanged(nameof(HasLockedApps));
        OnPropertyChanged(nameof(HasActivityLogs));
    }

    public void Dispose()
    {
        _configService.ConfigChanged -= OnConfigChanged;
        _processGuardService.UnlockStateChanged -= OnUnlockStateChanged;
    }
}
