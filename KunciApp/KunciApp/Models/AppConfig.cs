namespace KunciApp.Models;

/// <summary>
/// Persisted application configuration stored in %LocalAppData%\KunciApp\config.json.
/// </summary>
public sealed class AppConfig
{
    public string MasterPasswordHash { get; set; } = string.Empty;

    public string MasterPasswordSalt { get; set; } = string.Empty;

    public string? PasswordHint { get; set; }

    public bool IsProtectionEnabled { get; set; } = true;

    public bool RequirePasswordToOpenSettings { get; set; } = true;

    public bool AutoStartWithWindows { get; set; } = false;

    /// <summary>
    /// Auto re-lock duration in minutes after an app is unlocked.
    /// 0 means the app remains unlocked until it closes or a manual lock is triggered.
    /// </summary>
    public int ReLockAfterMinutes { get; set; } = 0;

    public List<LockedAppEntry> LockedApps { get; set; } = new();

    public List<SecurityLogEntry> ActivityLogs { get; set; } = new();
}
