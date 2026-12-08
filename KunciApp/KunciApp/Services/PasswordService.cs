using System.Security.Cryptography;

namespace KunciApp.Services;

public enum PasswordStrength
{
    Invalid,
    Weak,
    Medium,
    Strong
}

public sealed record PasswordValidationResult(
    bool IsValid,
    string? ErrorMessage,
    PasswordStrength Strength);

/// <summary>
/// Provides PBKDF2-SHA256 password hashing, constant-time verification,
/// password strength validation, and exponential failed-attempt cooldown tracking.
/// </summary>
public sealed class PasswordService
{
    public const int SaltSizeBytes = 16;
    public const int KeySizeBytes = 32;
    public const int Iterations = 120_000;
    public const int MinPasswordLength = 4;
    public const int CooldownThreshold = 3;

    private static readonly TimeSpan BaseCooldown = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxCooldown = TimeSpan.FromSeconds(300);

    private readonly TimeProvider _timeProvider;
    private readonly object _lock = new();

    private int _failedAttempts;
    private DateTimeOffset? _cooldownUntil;

    public PasswordService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int FailedAttempts
    {
        get
        {
            lock (_lock)
            {
                return _failedAttempts;
            }
        }
    }

    public DateTimeOffset? CooldownUntil
    {
        get
        {
            lock (_lock)
            {
                return _cooldownUntil;
            }
        }
    }

    public bool IsInCooldown
    {
        get
        {
            lock (_lock)
            {
                return _cooldownUntil is { } until && _timeProvider.GetUtcNow() < until;
            }
        }
    }

    public TimeSpan RemainingCooldown
    {
        get
        {
            lock (_lock)
            {
                if (_cooldownUntil is not { } until)
                {
                    return TimeSpan.Zero;
                }

                var remaining = until - _timeProvider.GetUtcNow();
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }
    }

    /// <summary>
    /// Hashes a password with a freshly generated 16-byte random salt using PBKDF2-SHA256.
    /// </summary>
    public (string HashBase64, string SaltBase64) HashPassword(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            KeySizeBytes);

        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    /// <summary>
    /// Verifies a candidate password against a stored Base64 hash and salt in constant time.
    /// </summary>
    public bool VerifyPassword(string? password, string? storedHashBase64, string? storedSaltBase64)
    {
        if (string.IsNullOrEmpty(password) ||
            string.IsNullOrWhiteSpace(storedHashBase64) ||
            string.IsNullOrWhiteSpace(storedSaltBase64))
        {
            return false;
        }

        byte[] storedHash;
        byte[] salt;
        try
        {
            storedHash = Convert.FromBase64String(storedHashBase64);
            salt = Convert.FromBase64String(storedSaltBase64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (storedHash.Length == 0 || salt.Length == 0)
        {
            return false;
        }

        byte[] candidateHash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            storedHash.Length);

        return CryptographicOperations.FixedTimeEquals(candidateHash, storedHash);
    }

    /// <summary>
    /// Verifies the password while respecting and updating the failed-attempt cooldown tracker.
    /// Returns false without checking if currently in cooldown.
    /// </summary>
    public bool VerifyAndTrackAttempt(string? password, string? storedHashBase64, string? storedSaltBase64)
    {
        lock (_lock)
        {
            if (_cooldownUntil is { } until && _timeProvider.GetUtcNow() < until)
            {
                return false;
            }
        }

        bool isValid = VerifyPassword(password, storedHashBase64, storedSaltBase64);
        if (isValid)
        {
            ResetFailedAttempts();
            return true;
        }

        RecordFailedAttempt();
        return false;
    }

    /// <summary>
    /// Records a failed password attempt and activates an escalating cooldown once 3+ attempts fail.
    /// </summary>
    public TimeSpan RecordFailedAttempt()
    {
        lock (_lock)
        {
            _failedAttempts++;
            if (_failedAttempts < CooldownThreshold)
            {
                return TimeSpan.Zero;
            }

            int exponent = Math.Min(_failedAttempts - CooldownThreshold, 5);
            double seconds = Math.Min(BaseCooldown.TotalSeconds * Math.Pow(2, exponent), MaxCooldown.TotalSeconds);
            var duration = TimeSpan.FromSeconds(seconds);
            _cooldownUntil = _timeProvider.GetUtcNow() + duration;
            return duration;
        }
    }

    /// <summary>
    /// Resets the consecutive failed-attempt counter and clears any active cooldown.
    /// </summary>
    public void ResetFailedAttempts()
    {
        lock (_lock)
        {
            _failedAttempts = 0;
            _cooldownUntil = null;
        }
    }

    /// <summary>
    /// Validates password length and evaluates strength.
    /// </summary>
    public PasswordValidationResult ValidatePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return new PasswordValidationResult(
                false,
                "Sandi tidak boleh kosong.",
                PasswordStrength.Invalid);
        }

        if (password.Length < MinPasswordLength)
        {
            return new PasswordValidationResult(
                false,
                $"Sandi minimal {MinPasswordLength} karakter.",
                PasswordStrength.Invalid);
        }

        bool hasUpper = password.Any(char.IsUpper);
        bool hasLower = password.Any(char.IsLower);
        bool hasDigit = password.Any(char.IsDigit);
        bool hasSymbol = password.Any(c => !char.IsLetterOrDigit(c));
        int categories = (hasUpper ? 1 : 0) + (hasLower ? 1 : 0) + (hasDigit ? 1 : 0) + (hasSymbol ? 1 : 0);

        PasswordStrength strength = (password.Length, categories) switch
        {
            ( >= 10, >= 3) => PasswordStrength.Strong,
            ( >= 8, >= 2) => PasswordStrength.Medium,
            ( >= 6, >= 2) => PasswordStrength.Medium,
            _ => PasswordStrength.Weak
        };

        return new PasswordValidationResult(true, null, strength);
    }

    public bool IsValidPassword(string? password, out string? errorMessage)
    {
        var result = ValidatePassword(password);
        errorMessage = result.ErrorMessage;
        return result.IsValid;
    }
}
