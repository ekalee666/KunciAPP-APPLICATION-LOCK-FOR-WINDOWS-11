namespace KunciApp.Models;

/// <summary>
/// Snapshot describing an active temporary unlock session for a locked application.
/// </summary>
public sealed class UnlockGrantInfo
{
    public string ExecutableName { get; init; } = string.Empty;

    public IReadOnlyCollection<int> GrantedProcessIds { get; init; } = Array.Empty<int>();

    public DateTimeOffset GrantedAt { get; init; }

    /// <summary>
    /// Null when the unlock lasts until the application exits or is manually re-locked.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
