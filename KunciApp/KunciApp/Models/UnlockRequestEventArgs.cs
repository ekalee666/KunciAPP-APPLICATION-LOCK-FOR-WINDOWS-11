namespace KunciApp.Models;

/// <summary>
/// Event arguments raised by <see cref="Services.ProcessGuardService"/> when a locked app starts
/// and requires password authorization.
/// </summary>
public sealed class UnlockRequestEventArgs : EventArgs
{
    public UnlockRequestEventArgs(
        string requestId,
        LockedAppEntry app,
        int processId,
        string executablePath,
        bool wasTerminated,
        DateTime requestedAt)
    {
        RequestId = requestId;
        App = app;
        ProcessId = processId;
        ExecutablePath = executablePath;
        WasTerminated = wasTerminated;
        RequestedAt = requestedAt;
    }

    public string RequestId { get; }

    public LockedAppEntry App { get; }

    public int ProcessId { get; }

    public string ExecutablePath { get; }

    /// <summary>
    /// True if the process could not be suspended and had to be terminated prior to prompting.
    /// False if the process was suspended and is waiting to be resumed or killed.
    /// </summary>
    public bool WasTerminated { get; }

    public bool WasSuspended => !WasTerminated;

    public DateTime RequestedAt { get; }
}
