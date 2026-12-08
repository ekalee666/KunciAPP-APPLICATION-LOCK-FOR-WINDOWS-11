using System.Windows.Media;
using System.Windows.Threading;
using KunciApp.Assets;
using KunciApp.Models;
using KunciApp.Services;

namespace KunciApp.ViewModels;

public enum PasswordPromptPurpose
{
    UnlockApp,
    OpenDashboard,
    DisableProtection,
    ExitApp
}

/// <summary>
/// ViewModel for the modal password lock overlay window.
/// </summary>
public sealed class PasswordPromptViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _configService;
    private readonly PasswordService _passwordService;
    private readonly DispatcherTimer _cooldownTimer;

    private string _password = string.Empty;
    private bool _isPasswordVisible;
    private string? _errorMessage;
    private bool _showHint;
    private bool _isInCooldown;
    private int _cooldownSecondsRemaining;

    public PasswordPromptViewModel(
        ConfigService configService,
        PasswordService passwordService,
        PasswordPromptPurpose purpose,
        string targetDisplayName,
        string targetExecutableName,
        ImageSource? targetIcon = null)
    {
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _passwordService = passwordService ?? throw new ArgumentNullException(nameof(passwordService));
        Purpose = purpose;

        TargetDisplayName = string.IsNullOrWhiteSpace(targetDisplayName) ? "Aplikasi" : targetDisplayName;
        TargetExecutableName = targetExecutableName ?? string.Empty;
        TargetIcon = targetIcon ?? AppIconProvider.GetWindowIcon();

        switch (purpose)
        {
            case PasswordPromptPurpose.UnlockApp:
                HeaderTitle = $"Aplikasi Dikunci: {TargetDisplayName}";
                ActionDescription = "Masukkan sandi utama untuk membuka akses aplikasi ini.";
                ConfirmButtonText = "Buka Kunci";
                CancelButtonText = "Batal & Tutup Aplikasi";
                break;
            case PasswordPromptPurpose.OpenDashboard:
                HeaderTitle = "Buka Dashboard KunciApp";
                ActionDescription = "Masukkan sandi utama orang tua untuk membuka pengaturan KunciApp.";
                ConfirmButtonText = "Buka Dashboard";
                CancelButtonText = "Batal";
                break;
            case PasswordPromptPurpose.DisableProtection:
                HeaderTitle = "Jeda Proteksi KunciApp";
                ActionDescription = "Masukkan sandi utama untuk menjeda penguncian aplikasi.";
                ConfirmButtonText = "Jeda Proteksi";
                CancelButtonText = "Batal";
                break;
            case PasswordPromptPurpose.ExitApp:
                HeaderTitle = "Keluar dari KunciApp";
                ActionDescription = "Semua proteksi akan berhenti jika KunciApp ditutup. Masukkan sandi utama untuk melanjutkan.";
                ConfirmButtonText = "Keluar Aplikasi";
                CancelButtonText = "Batal";
                break;
            default:
                HeaderTitle = "Verifikasi Sandi";
                ActionDescription = "Masukkan sandi utama untuk melanjutkan.";
                ConfirmButtonText = "Lanjutkan";
                CancelButtonText = "Batal";
                break;
        }

        UnlockCommand = new RelayCommand(ExecuteUnlock, () => !IsInCooldown);
        CancelCommand = new RelayCommand(ExecuteCancel);
        TogglePasswordVisibilityCommand = new RelayCommand(() => IsPasswordVisible = !IsPasswordVisible);

        _cooldownTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _cooldownTimer.Tick += (_, _) => RefreshCooldownState();

        RefreshCooldownState();
        if (IsInCooldown)
        {
            _cooldownTimer.Start();
        }
    }

    public event Action<bool>? Completed;
    public event EventHandler? ShakeRequested;

    public PasswordPromptPurpose Purpose { get; }
    public string TargetDisplayName { get; }
    public string TargetExecutableName { get; }
    public ImageSource TargetIcon { get; }
    public string HeaderTitle { get; }
    public string ActionDescription { get; }
    public string ConfirmButtonText { get; }
    public string CancelButtonText { get; }

    public string? HintText => string.IsNullOrWhiteSpace(_configService.Current.PasswordHint)
        ? null
        : _configService.Current.PasswordHint;

    public bool HasHint => !string.IsNullOrWhiteSpace(HintText);

    public string Password
    {
        get => _password;
        set
        {
            if (SetProperty(ref _password, value))
            {
                if (!IsInCooldown)
                {
                    ErrorMessage = null;
                }
            }
        }
    }

    public bool IsPasswordVisible
    {
        get => _isPasswordVisible;
        set => SetProperty(ref _isPasswordVisible, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public bool ShowHint
    {
        get => _showHint;
        private set => SetProperty(ref _showHint, value);
    }

    public bool IsInCooldown
    {
        get => _isInCooldown;
        private set
        {
            if (SetProperty(ref _isInCooldown, value))
            {
                UnlockCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(CooldownBannerText));
            }
        }
    }

    public int CooldownSecondsRemaining
    {
        get => _cooldownSecondsRemaining;
        private set
        {
            if (SetProperty(ref _cooldownSecondsRemaining, value))
            {
                OnPropertyChanged(nameof(CooldownBannerText));
            }
        }
    }

    public string CooldownBannerText => IsInCooldown
        ? $"Terlalu banyak percobaan salah. Tunggu {CooldownSecondsRemaining} detik sebelum mencoba lagi."
        : string.Empty;

    public RelayCommand UnlockCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand TogglePasswordVisibilityCommand { get; }

    public void TriggerPreviewWrongAttempt(string errorText, bool showCooldown = false, int cooldownSeconds = 15)
    {
        ErrorMessage = errorText;
        if (HasHint)
        {
            ShowHint = true;
        }

        if (showCooldown)
        {
            IsInCooldown = true;
            CooldownSecondsRemaining = cooldownSeconds;
        }
    }

    private void ExecuteUnlock()
    {
        RefreshCooldownState();
        if (IsInCooldown)
        {
            ShakeRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "Masukkan sandi terlebih dahulu.";
            ShakeRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        AppConfig cfg = _configService.Current;
        bool ok = _passwordService.VerifyAndTrackAttempt(Password, cfg.MasterPasswordHash, cfg.MasterPasswordSalt);
        if (ok)
        {
            _cooldownTimer.Stop();
            ErrorMessage = null;
            Completed?.Invoke(true);
            return;
        }

        _configService.LogSecurityEvent(
            SecurityEventType.UnlockFailed,
            TargetDisplayName,
            TargetExecutableName,
            $"Percobaan sandi salah untuk {TargetDisplayName} (ke-{_passwordService.FailedAttempts}).");

        if (HasHint)
        {
            ShowHint = true;
        }

        RefreshCooldownState();
        if (IsInCooldown)
        {
            _cooldownTimer.Start();
            ErrorMessage = $"Sandi salah. Terkunci sementara selama {CooldownSecondsRemaining} detik.";
        }
        else
        {
            int attemptsLeft = Math.Max(0, PasswordService.CooldownThreshold - _passwordService.FailedAttempts);
            ErrorMessage = attemptsLeft > 0
                ? $"Sandi salah. Sisa {attemptsLeft} percobaan sebelum jeda keamanan."
                : "Sandi salah. Silakan coba lagi.";
        }

        Password = string.Empty;
        ShakeRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ExecuteCancel()
    {
        _cooldownTimer.Stop();
        Completed?.Invoke(false);
    }

    private void RefreshCooldownState()
    {
        bool inCooldown = _passwordService.IsInCooldown;
        if (inCooldown)
        {
            int secs = Math.Max(1, (int)Math.Ceiling(_passwordService.RemainingCooldown.TotalSeconds));
            CooldownSecondsRemaining = secs;
            IsInCooldown = true;
        }
        else
        {
            bool wasInCooldown = IsInCooldown;
            CooldownSecondsRemaining = 0;
            IsInCooldown = false;
            _cooldownTimer.Stop();
            if (wasInCooldown)
            {
                ErrorMessage = null;
            }
        }
    }

    public void Dispose()
    {
        _cooldownTimer.Stop();
    }
}
