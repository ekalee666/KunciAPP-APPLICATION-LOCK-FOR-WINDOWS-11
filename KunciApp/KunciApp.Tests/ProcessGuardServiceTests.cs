using System.Diagnostics;
using System.IO;
using KunciApp.Models;
using KunciApp.Services;
using KunciApp.Tests.TestHelpers;

namespace KunciApp.Tests;

public sealed class ProcessGuardServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public ProcessGuardServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KunciAppProcessTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "config.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private sealed class FakeProcessController : IProcessController
    {
        public List<ProcessSnapshot> RunningProcesses { get; } = new();
        public List<int> SuspendedPids { get; } = new();
        public List<int> ResumedPids { get; } = new();
        public List<int> KilledPids { get; } = new();
        public List<string> LaunchedPaths { get; } = new();
        public bool SuspendShouldSucceed { get; set; } = true;
        public int NextRelaunchPid { get; set; } = 9001;

        public IReadOnlyList<ProcessSnapshot> GetRunningProcesses() => RunningProcesses.ToList();

        public bool TrySuspendAndMinimize(int processId, IntPtr mainWindowHandle)
        {
            if (!SuspendShouldSucceed)
            {
                return false;
            }

            SuspendedPids.Add(processId);
            return true;
        }

        public bool TryResumeAndRestore(int processId, IntPtr mainWindowHandle)
        {
            ResumedPids.Add(processId);
            return true;
        }

        public bool TryKillProcessTree(int processId)
        {
            KilledPids.Add(processId);
            RunningProcesses.RemoveAll(p => p.ProcessId == processId);
            return true;
        }

        public int? LaunchProcess(string executablePath)
        {
            LaunchedPaths.Add(executablePath);
            int pid = NextRelaunchPid++;
            RunningProcesses.Add(new ProcessSnapshot(
                pid,
                Path.GetFileNameWithoutExtension(executablePath),
                executablePath,
                IntPtr.Zero,
                string.Empty));
            return pid;
        }

        public bool IsProcessAlive(int processId)
            => RunningProcesses.Any(p => p.ProcessId == processId);
    }

    [Theory]
    [InlineData("explorer.exe", true)]
    [InlineData("explorer", true)]
    [InlineData(@"C:\Windows\EXPLORER.EXE", true)]
    [InlineData("taskmgr.exe", true)]
    [InlineData("svchost.exe", true)]
    [InlineData("csrss.exe", true)]
    [InlineData("winlogon.exe", true)]
    [InlineData("dwm.exe", true)]
    [InlineData("lsass.exe", true)]
    [InlineData("kunciapp.exe", true)]
    [InlineData("KunciApp", true)]
    [InlineData(null, true)]
    [InlineData("   ", true)]
    [InlineData("notepad.exe", false)]
    [InlineData("RobloxPlayerBeta.exe", false)]
    [InlineData("steam", false)]
    public void IsProtectedSystemProcess_ProtectsCriticalWindowsAndSelfProcesses(string? processName, bool expectedProtected)
    {
        Assert.Equal(expectedProtected, ProcessGuardService.IsProtectedSystemProcess(processName));
    }

    [Fact]
    public void ScanOnce_IgnoresProtectedProcessesEvenIfInjectedInConfig()
    {
        var config = new ConfigService(_configPath);
        config.UpdateConfig(cfg =>
        {
            cfg.IsProtectionEnabled = true;
            cfg.LockedApps.Add(new LockedAppEntry { DisplayName = "Explorer", ExecutableName = "explorer.exe", IsEnabled = true });
            cfg.LockedApps.Add(new LockedAppEntry { DisplayName = "TaskMgr", ExecutableName = "taskmgr.exe", IsEnabled = true });
            cfg.LockedApps.Add(new LockedAppEntry { DisplayName = "Svchost", ExecutableName = "svchost.exe", IsEnabled = true });
            cfg.LockedApps.Add(new LockedAppEntry { DisplayName = "KunciApp", ExecutableName = "kunciapp.exe", IsEnabled = true });
        });

        var controller = new FakeProcessController();
        controller.RunningProcesses.Add(new ProcessSnapshot(101, "explorer", @"C:\Windows\explorer.exe", new IntPtr(1), "Explorer"));
        controller.RunningProcesses.Add(new ProcessSnapshot(102, "Taskmgr", @"C:\Windows\System32\Taskmgr.exe", new IntPtr(2), "Task Manager"));
        controller.RunningProcesses.Add(new ProcessSnapshot(103, "svchost", @"C:\Windows\System32\svchost.exe", IntPtr.Zero, ""));
        controller.RunningProcesses.Add(new ProcessSnapshot(104, "KunciApp", @"C:\Apps\KunciApp.exe", new IntPtr(3), "KunciApp"));

        using var guard = new ProcessGuardService(config, controller);
        int unlockRequests = 0;
        guard.UnlockRequested += (_, _) => unlockRequests++;

        guard.ScanOnce();

        Assert.Equal(0, unlockRequests);
        Assert.Empty(controller.SuspendedPids);
        Assert.Empty(controller.KilledPids);
    }

    [Fact]
    public void ScanOnce_MatchesCaseInsensitivelyWithOrWithoutExeAndSuspendsThenApproves()
    {
        var config = new ConfigService(_configPath);
        config.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "My Game",
            ExecutableName = "MyGame", // Stored normalized as mygame.exe
            ExecutablePath = @"C:\Games\MyGame.exe",
            IsEnabled = true
        });

        var controller = new FakeProcessController();
        controller.RunningProcesses.Add(new ProcessSnapshot(
            2001,
            "MYGAME", // without .exe and uppercase
            @"C:\Games\MYGAME.EXE",
            new IntPtr(42),
            "My Game"));

        var time = new MutableTimeProvider();
        using var guard = new ProcessGuardService(config, controller, time);

        UnlockRequestEventArgs? receivedRequest = null;
        int requestCount = 0;
        guard.UnlockRequested += (_, args) =>
        {
            requestCount++;
            receivedRequest = args;
        };

        // First scan suspends process and raises UnlockRequested
        guard.ScanOnce();

        Assert.Equal(1, requestCount);
        Assert.NotNull(receivedRequest);
        Assert.True(receivedRequest!.WasSuspended);
        Assert.False(receivedRequest.WasTerminated);
        Assert.Equal(2001, receivedRequest.ProcessId);
        Assert.Equal(new[] { 2001 }, controller.SuspendedPids);

        // Second scan while pending must NOT raise duplicate prompt
        guard.ScanOnce();
        Assert.Equal(1, requestCount);

        // Approve unlock resumes process and creates active grant
        Assert.True(guard.ApproveUnlock(receivedRequest));
        Assert.Equal(new[] { 2001 }, controller.ResumedPids);
        Assert.True(guard.HasActiveUnlockGrant("MYGAME"));
        Assert.True(guard.HasActiveUnlockGrant("mygame.exe", 2001));
        Assert.True(guard.IsAppCurrentlyUnlocked("MyGame"));

        // Further scans do not re-suspend the unlocked process (or a sibling process)
        controller.RunningProcesses.Add(new ProcessSnapshot(2002, "mygame", @"C:\Games\MyGame.exe", IntPtr.Zero, ""));
        guard.ScanOnce();
        Assert.Equal(1, requestCount);
        Assert.Single(controller.SuspendedPids);
    }

    [Fact]
    public void ScanOnce_WhenSuspendFails_TerminatesAndRelaunchesOnApprove()
    {
        var config = new ConfigService(_configPath);
        config.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Protected Game",
            ExecutableName = "game.exe",
            ExecutablePath = @"C:\Games\game.exe",
            IsEnabled = true
        });

        var controller = new FakeProcessController { SuspendShouldSucceed = false };
        controller.RunningProcesses.Add(new ProcessSnapshot(3001, "game", @"C:\Games\game.exe", IntPtr.Zero, ""));

        using var guard = new ProcessGuardService(config, controller);
        UnlockRequestEventArgs? request = null;
        guard.UnlockRequested += (_, args) => request = args;

        guard.ScanOnce();

        Assert.NotNull(request);
        Assert.True(request!.WasTerminated);
        Assert.False(request.WasSuspended);
        Assert.Equal(new[] { 3001 }, controller.KilledPids);

        Assert.True(guard.ApproveUnlock(request));
        Assert.Equal(new[] { @"C:\Games\game.exe" }, controller.LaunchedPaths);
        Assert.True(guard.HasActiveUnlockGrant("game.exe", 9001));
    }

    [Fact]
    public void DenyUnlock_KillsSuspendedProcessAndAllowsRepromptOnNextLaunch()
    {
        var config = new ConfigService(_configPath);
        config.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Notepad",
            ExecutableName = "notepad.exe",
            IsEnabled = true
        });

        var controller = new FakeProcessController();
        controller.RunningProcesses.Add(new ProcessSnapshot(4001, "notepad", @"C:\Windows\notepad.exe", IntPtr.Zero, "Untitled"));

        using var guard = new ProcessGuardService(config, controller);
        var requests = new List<UnlockRequestEventArgs>();
        guard.UnlockRequested += (_, args) => requests.Add(args);

        guard.ScanOnce();
        Assert.Single(requests);

        Assert.True(guard.DenyUnlock(requests[0]));
        Assert.Equal(new[] { 4001 }, controller.KilledPids);
        Assert.False(guard.HasActiveUnlockGrant("notepad"));

        // Launching again triggers a fresh prompt
        controller.RunningProcesses.Add(new ProcessSnapshot(4002, "notepad", @"C:\Windows\notepad.exe", IntPtr.Zero, "Untitled"));
        guard.ScanOnce();
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public void UnlockGrant_ExpiresAfterReLockMinutesAndReLocksOnNextScan()
    {
        var config = new ConfigService(_configPath);
        config.UpdateConfig(cfg => cfg.ReLockAfterMinutes = 5);
        config.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Steam",
            ExecutableName = "steam.exe",
            IsEnabled = true
        });

        var controller = new FakeProcessController();
        controller.RunningProcesses.Add(new ProcessSnapshot(5001, "steam", @"C:\Steam\steam.exe", IntPtr.Zero, "Steam"));

        var time = new MutableTimeProvider();
        using var guard = new ProcessGuardService(config, controller, time);
        int requestCount = 0;
        guard.UnlockRequested += (_, _) => requestCount++;

        guard.GrantUnlock("steam", 5001);
        Assert.True(guard.HasActiveUnlockGrant("steam.exe", 5001));

        // After 4 minutes, still unlocked
        time.Advance(TimeSpan.FromMinutes(4));
        guard.ScanOnce();
        Assert.True(guard.HasActiveUnlockGrant("steam.exe"));
        Assert.Equal(0, requestCount);

        // At 5 minutes, grant expires and ScanOnce re-locks
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(guard.HasActiveUnlockGrant("steam.exe"));

        guard.ScanOnce();
        Assert.Equal(1, requestCount);
        Assert.Equal(new[] { 5001 }, controller.SuspendedPids);
    }

    [Fact]
    public void UnlockGrant_WhenReLockZero_RevokesOnlyAfterProcessExitsPastGracePeriod()
    {
        var config = new ConfigService(_configPath);
        config.UpdateConfig(cfg => cfg.ReLockAfterMinutes = 0);
        config.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Discord",
            ExecutableName = "discord.exe",
            IsEnabled = true
        });

        var controller = new FakeProcessController();
        controller.RunningProcesses.Add(new ProcessSnapshot(6001, "discord", @"C:\Apps\discord.exe", IntPtr.Zero, "Discord"));

        var time = new MutableTimeProvider();
        using var guard = new ProcessGuardService(config, controller, time);

        guard.GrantUnlock("discord.exe", 6001);

        // Even 2 hours later, while process is still running, grant stays active
        time.Advance(TimeSpan.FromHours(2));
        guard.ScanOnce();
        Assert.True(guard.HasActiveUnlockGrant("discord"));

        // Process closes -> after grace period, ScanOnce prunes grant
        controller.RunningProcesses.Clear();
        guard.ScanOnce();
        Assert.False(guard.HasActiveUnlockGrant("discord"));
    }

    [Fact]
    public void LockAllNow_And_LockAppNow_ClearGrantsAndOptionallyCloseProcesses()
    {
        var config = new ConfigService(_configPath);
        config.AddLockedApp(new LockedAppEntry { DisplayName = "AppA", ExecutableName = "appa.exe", IsEnabled = true });
        config.AddLockedApp(new LockedAppEntry { DisplayName = "AppB", ExecutableName = "appb.exe", IsEnabled = true });

        var controller = new FakeProcessController();
        controller.RunningProcesses.Add(new ProcessSnapshot(7001, "appa", @"C:\appa.exe", IntPtr.Zero, ""));
        controller.RunningProcesses.Add(new ProcessSnapshot(7002, "appb", @"C:\appb.exe", IntPtr.Zero, ""));

        using var guard = new ProcessGuardService(config, controller);
        int stateChangedCount = 0;
        guard.UnlockStateChanged += (_, _) => stateChangedCount++;

        guard.GrantUnlock("appa.exe", 7001);
        guard.GrantUnlock("appb.exe", 7002);
        Assert.Equal(2, guard.GetActiveUnlockGrants().Count);

        // LockAppNow only revokes AppA
        guard.LockAppNow("APPA", closeRunningApp: false);
        Assert.False(guard.HasActiveUnlockGrant("appa.exe"));
        Assert.True(guard.HasActiveUnlockGrant("appb.exe"));
        Assert.Empty(controller.KilledPids);

        // LockAllNow(closeRunningApps: true) revokes remaining grants and terminates running locked apps
        guard.LockAllNow(closeRunningApps: true);
        Assert.Empty(guard.GetActiveUnlockGrants());
        Assert.False(guard.HasActiveUnlockGrant("appb.exe"));
        Assert.Contains(7001, controller.KilledPids);
        Assert.Contains(7002, controller.KilledPids);
        Assert.True(stateChangedCount >= 4);
    }

    [Fact]
    public void ScanOnce_DoesNothingWhenProtectionDisabledOrAppDisabled()
    {
        var config = new ConfigService(_configPath);
        config.AddLockedApp(new LockedAppEntry { DisplayName = "AppA", ExecutableName = "appa.exe", IsEnabled = true });
        config.UpdateConfig(cfg => cfg.IsProtectionEnabled = false);

        var controller = new FakeProcessController();
        controller.RunningProcesses.Add(new ProcessSnapshot(8001, "appa", @"C:\appa.exe", IntPtr.Zero, ""));

        using var guard = new ProcessGuardService(config, controller);
        int requestCount = 0;
        guard.UnlockRequested += (_, _) => requestCount++;

        guard.ScanOnce();
        Assert.Equal(0, requestCount);

        // Enable protection, disable the specific app
        config.UpdateConfig(cfg => cfg.IsProtectionEnabled = true);
        config.SetLockedAppEnabled("appa.exe", false);
        guard.ScanOnce();
        Assert.Equal(0, requestCount);
    }

    [Fact]
    public void RealProcessIntegration_SuspendsResumesAndTerminatesBenignProcess()
    {
        var config = new ConfigService(_configPath);
        config.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Ping Test",
            ExecutableName = "ping.exe",
            IsEnabled = true
        });

        var controller = new WindowsProcessController();
        using var guard = new ProcessGuardService(config, controller);
        UnlockRequestEventArgs? request = null;
        guard.UnlockRequested += (_, args) => request = args;

        using Process? proc = Process.Start(new ProcessStartInfo
        {
            FileName = "ping.exe",
            Arguments = "-n 30 127.0.0.1",
            CreateNoWindow = true,
            UseShellExecute = false
        });

        Assert.NotNull(proc);
        int pid = proc!.Id;

        try
        {
            Assert.True(controller.IsProcessAlive(pid));

            guard.ScanOnce();

            Assert.NotNull(request);
            Assert.Equal("ping.exe", request!.App.ExecutableName);
            Assert.True(request.WasSuspended);
            Assert.True(controller.IsProcessAlive(pid));

            Assert.True(guard.ApproveUnlock(request));
            Assert.True(guard.HasActiveUnlockGrant("ping.exe", pid));
            Assert.True(controller.IsProcessAlive(pid));

            guard.LockAllNow(closeRunningApps: true);
            Assert.False(guard.HasActiveUnlockGrant("ping.exe"));

            bool exited = proc.WaitForExit(3000);
            Assert.True(exited);
            Assert.False(controller.IsProcessAlive(pid));
        }
        finally
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
            }
            catch
            {
                // Ignore cleanup failure if already exited.
            }
        }
    }
}
