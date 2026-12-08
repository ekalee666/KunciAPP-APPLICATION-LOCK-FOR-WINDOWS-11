using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using KunciApp.Models;

namespace KunciApp.Services;

/// <summary>
/// Lightweight snapshot of a running OS process used by <see cref="ProcessGuardService"/>.
/// </summary>
public sealed record ProcessSnapshot(
    int ProcessId,
    string ProcessName,
    string ExecutablePath,
    IntPtr MainWindowHandle,
    string MainWindowTitle);

/// <summary>
/// Abstracts low-level OS process inspection, suspension, resumption, termination, and relaunch
/// so <see cref="ProcessGuardService"/> can run against Windows or deterministic test doubles.
/// </summary>
public interface IProcessController
{
    IReadOnlyList<ProcessSnapshot> GetRunningProcesses();

    bool TrySuspendAndMinimize(int processId, IntPtr mainWindowHandle);

    bool TryResumeAndRestore(int processId, IntPtr mainWindowHandle);

    bool TryKillProcessTree(int processId);

    int? LaunchProcess(string executablePath);

    bool IsProcessAlive(int processId);
}

/// <summary>
/// Default Win32/NT implementation of <see cref="IProcessController"/> using NtSuspendProcess/NtResumeProcess.
/// </summary>
public sealed class WindowsProcessController : IProcessController
{
    private const uint ProcessSuspendResume = 0x0800;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int SwMinimize = 6;
    private const int SwRestore = 9;

    public IReadOnlyList<ProcessSnapshot> GetRunningProcesses()
    {
        var snapshots = new List<ProcessSnapshot>();
        int selfPid = Environment.ProcessId;

        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == selfPid)
                    {
                        continue;
                    }

                    string name = process.ProcessName;
                    string path = TryGetProcessPath(process);
                    IntPtr hwnd = process.MainWindowHandle;
                    string title = string.Empty;
                    try
                    {
                        title = process.MainWindowTitle ?? string.Empty;
                    }
                    catch
                    {
                        // Ignore inaccessible window title.
                    }

                    snapshots.Add(new ProcessSnapshot(process.Id, name, path, hwnd, title));
                }
                catch
                {
                    // Process exited or access denied.
                }
            }
        }

        return snapshots;
    }

    public bool TrySuspendAndMinimize(int processId, IntPtr mainWindowHandle)
    {
        if (mainWindowHandle != IntPtr.Zero)
        {
            // Minimize asynchronously BEFORE NtSuspendProcess so we never deadlock on a frozen UI thread.
            ShowWindowAsync(mainWindowHandle, SwMinimize);
        }

        IntPtr handle = OpenProcess(ProcessSuspendResume, false, processId);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            int status = NtSuspendProcess(handle);
            return status == 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public bool TryResumeAndRestore(int processId, IntPtr mainWindowHandle)
    {
        IntPtr handle = OpenProcess(ProcessSuspendResume, false, processId);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        bool resumed;
        try
        {
            resumed = NtResumeProcess(handle) == 0;
        }
        finally
        {
            CloseHandle(handle);
        }

        if (resumed && mainWindowHandle != IntPtr.Zero)
        {
            ShowWindowAsync(mainWindowHandle, SwRestore);
            SetForegroundWindow(mainWindowHandle);
        }

        return resumed;
    }

    public bool TryKillProcessTree(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public int? LaunchProcess(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return null;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
                UseShellExecute = true
            };

            using Process? started = Process.Start(startInfo);
            return started?.Id;
        }
        catch
        {
            return null;
        }
    }

    public bool IsProcessAlive(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static string TryGetProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName ?? string.Empty;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return TryQueryFullProcessImageName(process.Id) ?? string.Empty;
        }
    }

    private static string? TryQueryFullProcessImageName(int processId)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            int capacity = 1024;
            char[] buffer = new char[capacity];
            return QueryFullProcessImageName(handle, 0, buffer, ref capacity)
                ? new string(buffer, 0, capacity)
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        int dwFlags,
        char[] lpExeName,
        ref int lpdwSize);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}

/// <summary>
/// Monitors running processes and enforces password locks on configured applications/games
/// while protecting critical Windows system processes and KunciApp itself.
/// </summary>
public sealed class ProcessGuardService : IDisposable
{
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan RelaunchGracePeriod = TimeSpan.FromSeconds(5);

    private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "csrss",
        "winlogon",
        "dwm",
        "lsass",
        "services",
        "smss",
        "svchost",
        "taskmgr",
        "system",
        "idle",
        "fontdrvhost",
        "sihost",
        "ctfmon",
        "conhost",
        "kunciapp",
        "kunciapp.vshost",
        "wininit",
        "audiodg",
        "spoolsv",
        "searchindexer",
        "runtimebroker",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "textinputhost",
        "lockapp",
        "securityhealthsystray",
        "msmpeng",
        "nissrv",
        "wlanext",
        "dllhost",
        "taskhostw",
        "userinit",
        "logonui",
        "werfault",
        "vssvc",
        "dashost",
        "registry",
        "memory compression",
        "secure system",
        "applicationframehost",
        "systemsettings",
        "searchhost"
    };

    private sealed class ActiveGrant
    {
        public required string ExecutableName { get; init; }
        public HashSet<int> ProcessIds { get; } = new();
        public DateTimeOffset GrantedAt { get; init; }
        public DateTimeOffset? ExpiresAt { get; init; }
    }

    private sealed class PendingRequest
    {
        public required UnlockRequestEventArgs EventArgs { get; init; }
        public required string NormalizedExecutableName { get; init; }
        public HashSet<int> TrackedProcessIds { get; } = new();
        public List<(int ProcessId, IntPtr MainWindowHandle, bool WasTerminated)> AffectedProcesses { get; } = new();
    }

    private readonly ConfigService _configService;
    private readonly IProcessController _processController;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pollInterval;
    private readonly object _stateLock = new();

    private readonly Dictionary<string, ActiveGrant> _activeGrants = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingRequest> _pendingByExe = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingRequest> _pendingById = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private int _scanInProgress;

    public ProcessGuardService(
        ConfigService configService,
        IProcessController? processController = null,
        TimeProvider? timeProvider = null,
        TimeSpan? pollInterval = null)
    {
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _processController = processController ?? new WindowsProcessController();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;
    }

    public bool IsMonitoring
    {
        get
        {
            lock (_stateLock)
            {
                return _monitorTask is { IsCompleted: false };
            }
        }
    }

    /// <summary>
    /// Raised when a locked application is launched without an active unlock grant.
    /// Handlers must resolve the request via <see cref="ApproveUnlock(string)"/> or <see cref="DenyUnlock(string)"/>.
    /// </summary>
    public event EventHandler<UnlockRequestEventArgs>? UnlockRequested;

    /// <summary>
    /// Raised whenever active unlock grants change (unlock approved, expired, or manually locked).
    /// </summary>
    public event EventHandler? UnlockStateChanged;

    /// <summary>
    /// Returns true if the given process name or path belongs to a critical Windows system process or KunciApp itself.
    /// </summary>
    public static bool IsProtectedSystemProcess(string? processNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(processNameOrPath))
        {
            return true;
        }

        string fileName = Path.GetFileName(processNameOrPath.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return true;
        }

        string baseName = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4]
            : fileName;

        return ProtectedSystemProcesses.Contains(baseName);
    }

    public static string NormalizeExecutableName(string? executableNameOrPath)
        => LockedAppEntry.NormalizeExecutableName(executableNameOrPath);

    public void Start()
    {
        lock (_stateLock)
        {
            if (_monitorTask is { IsCompleted: false })
            {
                return;
            }

            _monitorCts = new CancellationTokenSource();
            CancellationToken token = _monitorCts.Token;
            _monitorTask = Task.Run(() => MonitorLoopAsync(token), token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? task;

        lock (_stateLock)
        {
            cts = _monitorCts;
            task = _monitorTask;
            _monitorCts = null;
            _monitorTask = null;
        }

        if (cts is not null)
        {
            cts.Cancel();
            try
            {
                task?.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore task cancellation exceptions.
            }

            cts.Dispose();
        }
    }

    /// <summary>
    /// Performs a single process scan pass synchronously. Useful for deterministic testing or immediate re-evaluation.
    /// </summary>
    public void ScanOnce()
    {
        if (Interlocked.Exchange(ref _scanInProgress, 1) == 1)
        {
            return;
        }

        try
        {
            AppConfig config = _configService.Current;
            if (!config.IsProtectionEnabled)
            {
                return;
            }

            var enabledLockedApps = new Dictionary<string, LockedAppEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (LockedAppEntry entry in config.LockedApps)
            {
                if (!entry.IsEnabled)
                {
                    continue;
                }

                string normalized = NormalizeExecutableName(
                    string.IsNullOrWhiteSpace(entry.ExecutableName) ? entry.ExecutablePath : entry.ExecutableName);

                if (string.IsNullOrEmpty(normalized) || IsProtectedSystemProcess(normalized))
                {
                    continue;
                }

                enabledLockedApps.TryAdd(normalized, entry);
            }

            if (enabledLockedApps.Count == 0)
            {
                PruneExpiredGrants(runningByExe: null);
                return;
            }

            IReadOnlyList<ProcessSnapshot> running = _processController.GetRunningProcesses();
            var runningByExe = new Dictionary<string, List<ProcessSnapshot>>(StringComparer.OrdinalIgnoreCase);

            foreach (ProcessSnapshot proc in running)
            {
                string normalizedProc = NormalizeExecutableName(
                    string.IsNullOrWhiteSpace(proc.ExecutablePath) ? proc.ProcessName : proc.ExecutablePath);

                if (string.IsNullOrEmpty(normalizedProc) || IsProtectedSystemProcess(normalizedProc))
                {
                    continue;
                }

                if (!runningByExe.TryGetValue(normalizedProc, out var list))
                {
                    list = new List<ProcessSnapshot>();
                    runningByExe[normalizedProc] = list;
                }

                list.Add(proc);
            }

            bool grantsChanged = PruneExpiredGrants(runningByExe);
            var requestsToRaise = new List<UnlockRequestEventArgs>();

            foreach (var (normalizedExe, entry) in enabledLockedApps)
            {
                if (!runningByExe.TryGetValue(normalizedExe, out var matchingProcs) || matchingProcs.Count == 0)
                {
                    continue;
                }

                foreach (ProcessSnapshot proc in matchingProcs)
                {
                    if (HasActiveUnlockGrantInternal(normalizedExe, proc.ProcessId))
                    {
                        continue;
                    }

                    lock (_stateLock)
                    {
                        if (_pendingByExe.TryGetValue(normalizedExe, out PendingRequest? pendingCheck) &&
                            pendingCheck.TrackedProcessIds.Contains(proc.ProcessId))
                        {
                            continue;
                        }
                    }

                    // Capture path if the configured entry didn't store one yet.
                    string effectivePath = !string.IsNullOrWhiteSpace(proc.ExecutablePath)
                        ? proc.ExecutablePath
                        : entry.ExecutablePath;

                    bool suspended = _processController.TrySuspendAndMinimize(proc.ProcessId, proc.MainWindowHandle);
                    bool terminated = false;
                    if (!suspended)
                    {
                        _processController.TryKillProcessTree(proc.ProcessId);
                        terminated = true;
                    }

                    // Re-check whether an unlock was approved concurrently while suspending.
                    if (!terminated && HasActiveUnlockGrantInternal(normalizedExe, proc.ProcessId))
                    {
                        _processController.TryResumeAndRestore(proc.ProcessId, proc.MainWindowHandle);
                        continue;
                    }

                    lock (_stateLock)
                    {
                        if (_pendingByExe.TryGetValue(normalizedExe, out PendingRequest? existingPending))
                        {
                            if (existingPending.TrackedProcessIds.Add(proc.ProcessId))
                            {
                                existingPending.AffectedProcesses.Add((proc.ProcessId, proc.MainWindowHandle, terminated));
                            }
                            continue;
                        }

                        string requestId = Guid.NewGuid().ToString("N");
                        var args = new UnlockRequestEventArgs(
                            requestId,
                            entry,
                            proc.ProcessId,
                            effectivePath,
                            terminated,
                            _timeProvider.GetUtcNow().UtcDateTime);

                        var pending = new PendingRequest
                        {
                            EventArgs = args,
                            NormalizedExecutableName = normalizedExe
                        };
                        pending.TrackedProcessIds.Add(proc.ProcessId);
                        pending.AffectedProcesses.Add((proc.ProcessId, proc.MainWindowHandle, terminated));

                        _pendingByExe[normalizedExe] = pending;
                        _pendingById[requestId] = pending;
                        requestsToRaise.Add(args);
                    }
                }
            }

            if (grantsChanged)
            {
                UnlockStateChanged?.Invoke(this, EventArgs.Empty);
            }

            foreach (UnlockRequestEventArgs request in requestsToRaise)
            {
                _configService.LogSecurityEvent(
                    SecurityEventType.LockTriggered,
                    request.App.DisplayName,
                    request.App.ExecutableName,
                    request.WasTerminated
                        ? $"Aplikasi {request.App.DisplayName} dihentikan sementara sambil menunggu sandi."
                        : $"Aplikasi {request.App.DisplayName} dijeda sambil menunggu sandi.");

                UnlockRequested?.Invoke(this, request);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _scanInProgress, 0);
        }
    }

    public bool ApproveUnlock(UnlockRequestEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ApproveUnlock(request.RequestId);
    }

    public bool ApproveUnlock(string requestId)
    {
        PendingRequest? pending;
        lock (_stateLock)
        {
            if (!_pendingById.Remove(requestId, out pending))
            {
                return false;
            }

            _pendingByExe.Remove(pending.NormalizedExecutableName);
        }

        var grantedPids = new HashSet<int>();
        bool needsRelaunch = false;

        foreach (var (pid, hwnd, wasTerminated) in pending.AffectedProcesses)
        {
            if (wasTerminated)
            {
                needsRelaunch = true;
                continue;
            }

            if (_processController.TryResumeAndRestore(pid, hwnd))
            {
                grantedPids.Add(pid);
            }
            else if (!_processController.IsProcessAlive(pid))
            {
                needsRelaunch = true;
            }
        }

        if (grantedPids.Count == 0 && needsRelaunch && !string.IsNullOrWhiteSpace(pending.EventArgs.ExecutablePath))
        {
            int? relaunchedPid = _processController.LaunchProcess(pending.EventArgs.ExecutablePath);
            if (relaunchedPid.HasValue)
            {
                grantedPids.Add(relaunchedPid.Value);
            }
        }

        GrantUnlockInternal(pending.NormalizedExecutableName, grantedPids);

        _configService.LogSecurityEvent(
            SecurityEventType.UnlockSucceeded,
            pending.EventArgs.App.DisplayName,
            pending.EventArgs.App.ExecutableName,
            $"Akses {pending.EventArgs.App.DisplayName} dibuka.");

        UnlockStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool DenyUnlock(UnlockRequestEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return DenyUnlock(request.RequestId);
    }

    public bool DenyUnlock(string requestId)
    {
        PendingRequest? pending;
        lock (_stateLock)
        {
            if (!_pendingById.Remove(requestId, out pending))
            {
                return false;
            }

            _pendingByExe.Remove(pending.NormalizedExecutableName);
        }

        foreach (var (pid, _, wasTerminated) in pending.AffectedProcesses)
        {
            if (!wasTerminated)
            {
                _processController.TryKillProcessTree(pid);
            }
        }

        _configService.LogSecurityEvent(
            SecurityEventType.UnlockDenied,
            pending.EventArgs.App.DisplayName,
            pending.EventArgs.App.ExecutableName,
            $"Pembukaan {pending.EventArgs.App.DisplayName} dibatalkan/ditolak.");

        return true;
    }

    /// <summary>
    /// Grants an unlock session directly for an executable (and optional PID) using the configured ReLockAfterMinutes.
    /// </summary>
    public void GrantUnlock(string executableName, int? processId = null)
    {
        string normalized = NormalizeExecutableName(executableName);
        if (string.IsNullOrEmpty(normalized) || IsProtectedSystemProcess(normalized))
        {
            return;
        }

        var pids = new HashSet<int>();
        if (processId.HasValue)
        {
            pids.Add(processId.Value);
        }

        GrantUnlockInternal(normalized, pids);
        UnlockStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Checks whether an executable (and optional specific PID) currently holds a valid, unexpired unlock grant.
    /// </summary>
    public bool HasActiveUnlockGrant(string executableName, int? processId = null)
    {
        string normalized = NormalizeExecutableName(executableName);
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        return HasActiveUnlockGrantInternal(normalized, processId);
    }

    public bool IsAppCurrentlyUnlocked(string executableName)
        => HasActiveUnlockGrant(executableName, processId: null);

    public IReadOnlyList<UnlockGrantInfo> GetActiveUnlockGrants()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            var result = new List<UnlockGrantInfo>();
            foreach (ActiveGrant grant in _activeGrants.Values)
            {
                if (grant.ExpiresAt is { } expiresAt && now >= expiresAt)
                {
                    continue;
                }

                result.Add(new UnlockGrantInfo
                {
                    ExecutableName = grant.ExecutableName,
                    GrantedProcessIds = grant.ProcessIds.ToArray(),
                    GrantedAt = grant.GrantedAt,
                    ExpiresAt = grant.ExpiresAt
                });
            }

            return result;
        }
    }

    /// <summary>
    /// Clears all active unlock grants and optionally terminates currently running locked applications.
    /// </summary>
    public void LockAllNow(bool closeRunningApps = false)
    {
        List<string> previouslyGranted;
        lock (_stateLock)
        {
            previouslyGranted = _activeGrants.Keys.ToList();
            _activeGrants.Clear();
        }

        if (closeRunningApps)
        {
            var lockedSet = _configService.Current.LockedApps
                .Where(a => a.IsEnabled)
                .Select(a => NormalizeExecutableName(a.ExecutableName))
                .Where(n => !string.IsNullOrEmpty(n) && !IsProtectedSystemProcess(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (lockedSet.Count > 0)
            {
                foreach (ProcessSnapshot proc in _processController.GetRunningProcesses())
                {
                    string norm = NormalizeExecutableName(
                        string.IsNullOrWhiteSpace(proc.ExecutablePath) ? proc.ProcessName : proc.ExecutablePath);
                    if (lockedSet.Contains(norm))
                    {
                        _processController.TryKillProcessTree(proc.ProcessId);
                    }
                }
            }
        }

        if (previouslyGranted.Count > 0 || closeRunningApps)
        {
            UnlockStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Clears any active unlock grant for a specific executable and optionally closes its running processes.
    /// </summary>
    public void LockAppNow(string executableName, bool closeRunningApp = false)
    {
        string normalized = NormalizeExecutableName(executableName);
        if (string.IsNullOrEmpty(normalized))
        {
            return;
        }

        bool removed;
        lock (_stateLock)
        {
            removed = _activeGrants.Remove(normalized);
        }

        if (closeRunningApp && !IsProtectedSystemProcess(normalized))
        {
            foreach (ProcessSnapshot proc in _processController.GetRunningProcesses())
            {
                string norm = NormalizeExecutableName(
                    string.IsNullOrWhiteSpace(proc.ExecutablePath) ? proc.ProcessName : proc.ExecutablePath);
                if (string.Equals(norm, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    _processController.TryKillProcessTree(proc.ProcessId);
                }
            }
        }

        if (removed || closeRunningApp)
        {
            UnlockStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private async Task MonitorLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            ScanOnce();
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                ScanOnce();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private void GrantUnlockInternal(string normalizedExe, IEnumerable<int> processIds)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        int reLockMinutes = _configService.Current.ReLockAfterMinutes;
        DateTimeOffset? expiresAt = reLockMinutes > 0
            ? now.AddMinutes(reLockMinutes)
            : null;

        lock (_stateLock)
        {
            var grant = new ActiveGrant
            {
                ExecutableName = normalizedExe,
                GrantedAt = now,
                ExpiresAt = expiresAt
            };

            foreach (int pid in processIds)
            {
                grant.ProcessIds.Add(pid);
            }

            _activeGrants[normalizedExe] = grant;
        }
    }

    private bool HasActiveUnlockGrantInternal(string normalizedExe, int? processId)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        bool expiredRemoved = false;

        lock (_stateLock)
        {
            if (!_activeGrants.TryGetValue(normalizedExe, out ActiveGrant? grant))
            {
                return false;
            }

            if (grant.ExpiresAt is { } expiresAt && now >= expiresAt)
            {
                _activeGrants.Remove(normalizedExe);
                expiredRemoved = true;
            }
            else
            {
                if (processId.HasValue)
                {
                    // Allow sibling/child processes of the same executable during an active session.
                    grant.ProcessIds.Add(processId.Value);
                }

                return true;
            }
        }

        if (expiredRemoved)
        {
            UnlockStateChanged?.Invoke(this, EventArgs.Empty);
        }

        return false;
    }

    private bool PruneExpiredGrants(Dictionary<string, List<ProcessSnapshot>>? runningByExe)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        bool changed = false;

        lock (_stateLock)
        {
            var toRemove = new List<string>();

            foreach (var (exe, grant) in _activeGrants)
            {
                if (grant.ExpiresAt is { } expiresAt && now >= expiresAt)
                {
                    toRemove.Add(exe);
                    continue;
                }

                // For "until app closes" (ExpiresAt == null), revoke once all instances of the app exit
                // (after a short grace period for relaunched executables).
                if (grant.ExpiresAt is null &&
                    runningByExe is not null &&
                    now - grant.GrantedAt >= RelaunchGracePeriod &&
                    (!runningByExe.TryGetValue(exe, out var procs) || procs.Count == 0))
                {
                    toRemove.Add(exe);
                }
            }

            foreach (string exe in toRemove)
            {
                _activeGrants.Remove(exe);
                changed = true;
            }
        }

        return changed;
    }
}
