namespace KunciApp.Models;

/// <summary>
/// Categorizes security and lock events recorded in the activity log.
/// </summary>
public enum SecurityEventType
{
    LockTriggered,
    UnlockSucceeded,
    UnlockFailed,
    UnlockDenied,
    ProtectionToggled,
    ConfigChanged,
    AppAdded,
    AppRemoved
}

/// <summary>
/// Represents a single entry in KunciApp's security activity log.
/// </summary>
public sealed class SecurityLogEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    public SecurityEventType EventType { get; set; }

    public string AppName { get; set; } = string.Empty;

    public string ExecutableName { get; set; } = string.Empty;

    public string Details { get; set; } = string.Empty;
}
