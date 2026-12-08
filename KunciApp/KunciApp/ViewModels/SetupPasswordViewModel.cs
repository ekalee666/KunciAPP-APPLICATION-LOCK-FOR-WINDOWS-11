using System.Windows.Media;
using KunciApp.Models;
using KunciApp.Services;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace KunciApp.ViewModels;

/// <summary>
/// ViewModel for the first-run onboarding window where the parent sets up the master password.
/// </summary>
public sealed class SetupPasswordViewModel : ObservableObject
{
    private readonly ConfigService _configService;
    private readonly PasswordService _passwordService;

    private string _password = string.Empty;
    private string _confirmPassword = string.Empty;
    private string _passwordHint = string.Empty;
    private bool _isPasswordVisible;
    private string? _errorMessage;
    private string _strengthLabel = "Belum diisi";
    private double _strengthPercentage;
    private System.Windows.Media.Brush _strengthBrush = new SolidColorBrush(MediaColor.FromRgb(100, 116, 139));

    public SetupPasswordViewModel(ConfigService configService, PasswordService passwordService)
    {
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _passwordService = passwordService ?? throw new ArgumentNullException(nameof(passwordService));

        SaveCommand = new RelayCommand(ExecuteSave);
        TogglePasswordVisibilityCommand = new RelayCommand(() => IsPasswordVisible = !IsPasswordVisible);
    }

    public event Action<bool>? SetupCompleted;

    public string Password
    {
        get => _password;
        set
        {
            if (SetProperty(ref _password, value))
            {
                ErrorMessage = null;
                UpdatePasswordStrength();
            }
        }
    }

    public string ConfirmPassword
    {
        get => _confirmPassword;
        set
        {
            if (SetProperty(ref _confirmPassword, value))
            {
                ErrorMessage = null;
            }
        }
    }

    public string PasswordHint
    {
        get => _passwordHint;
        set => SetProperty(ref _passwordHint, value);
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

    public string StrengthLabel
    {
        get => _strengthLabel;
        private set => SetProperty(ref _strengthLabel, value);
    }

    public double StrengthPercentage
    {
        get => _strengthPercentage;
        private set => SetProperty(ref _strengthPercentage, value);
    }

    public System.Windows.Media.Brush StrengthBrush
    {
        get => _strengthBrush;
        private set => SetProperty(ref _strengthBrush, value);
    }

    public RelayCommand SaveCommand { get; }

    public RelayCommand TogglePasswordVisibilityCommand { get; }

    private void UpdatePasswordStrength()
    {
        if (string.IsNullOrEmpty(Password))
        {
            StrengthLabel = "Belum diisi";
            StrengthPercentage = 0;
            StrengthBrush = new SolidColorBrush(MediaColor.FromRgb(100, 116, 139));
            return;
        }

        PasswordValidationResult validation = _passwordService.ValidatePassword(Password);
        switch (validation.Strength)
        {
            case PasswordStrength.Invalid:
                StrengthLabel = "Terlalu pendek (min. 4 karakter)";
                StrengthPercentage = 20;
                StrengthBrush = new SolidColorBrush(MediaColor.FromRgb(239, 68, 68));
                break;
            case PasswordStrength.Weak:
                StrengthLabel = "Lemah";
                StrengthPercentage = 40;
                StrengthBrush = new SolidColorBrush(MediaColor.FromRgb(245, 158, 11));
                break;
            case PasswordStrength.Medium:
                StrengthLabel = "Sedang";
                StrengthPercentage = 72;
                StrengthBrush = new SolidColorBrush(MediaColor.FromRgb(99, 102, 241));
                break;
            case PasswordStrength.Strong:
                StrengthLabel = "Kuat";
                StrengthPercentage = 100;
                StrengthBrush = new SolidColorBrush(MediaColor.FromRgb(16, 185, 129));
                break;
        }
    }

    private void ExecuteSave()
    {
        PasswordValidationResult validation = _passwordService.ValidatePassword(Password);
        if (!validation.IsValid)
        {
            ErrorMessage = validation.ErrorMessage ?? "Sandi tidak valid.";
            return;
        }

        if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "Konfirmasi sandi tidak cocok. Periksa kembali.";
            return;
        }

        var (hash, salt) = _passwordService.HashPassword(Password);
        string? trimmedHint = string.IsNullOrWhiteSpace(PasswordHint) ? null : PasswordHint.Trim();

        _configService.UpdateConfig(cfg =>
        {
            cfg.MasterPasswordHash = hash;
            cfg.MasterPasswordSalt = salt;
            cfg.PasswordHint = trimmedHint;
            cfg.IsProtectionEnabled = true;
        });

        _configService.LogSecurityEvent(
            SecurityEventType.ConfigChanged,
            "KunciApp",
            "kunciapp.exe",
            "Sandi utama berhasil dibuat saat pengaturan awal.");

        SetupCompleted?.Invoke(true);
    }
}
