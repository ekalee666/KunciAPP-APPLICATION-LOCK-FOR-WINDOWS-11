using System.IO;
using System.Runtime.InteropServices;
using KunciApp.Models;
using KunciApp.Services;

namespace KunciApp.Tests;

public sealed class AppDiscoveryServiceTests : IDisposable
{
    private readonly string _tempDir;

    public AppDiscoveryServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KunciAppDiscoveryTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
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

    [Fact]
    public void GetRunningApps_FiltersOutSelfAndSystemProcessesAndDeduplicates()
    {
        var service = new AppDiscoveryService();

        IReadOnlyList<DiscoveredApp> running = service.GetRunningApps();

        // No protected system processes or self
        foreach (DiscoveredApp app in running)
        {
            Assert.False(ProcessGuardService.IsProtectedSystemProcess(app.ExecutableName));
            Assert.NotEqual(Environment.ProcessId, app.ProcessId);
            Assert.False(string.IsNullOrWhiteSpace(app.ExecutableName));
            Assert.Equal("Running", app.Source);
        }

        // Deduplicated by ExecutableName (case-insensitive)
        int distinctCount = running
            .Select(a => a.ExecutableName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        Assert.Equal(running.Count, distinctCount);
    }

    [Fact]
    public void GetInstalledApps_FiltersSystemAndUninstallersAndDeduplicatesShortcuts()
    {
        string targetDir = Path.Combine(_tempDir, "targets");
        string shortcutsDir = Path.Combine(_tempDir, "shortcuts");
        Directory.CreateDirectory(targetDir);
        Directory.CreateDirectory(shortcutsDir);

        string myGameExe = Path.Combine(targetDir, "MyCoolGame.exe");
        string uninsExe = Path.Combine(targetDir, "unins000.exe");
        string systemLikeExe = Path.Combine(targetDir, "explorer.exe");
        string selfLikeExe = Path.Combine(targetDir, "KunciApp.exe");
        string readmeTxt = Path.Combine(targetDir, "readme.txt");

        File.WriteAllBytes(myGameExe, Array.Empty<byte>());
        File.WriteAllBytes(uninsExe, Array.Empty<byte>());
        File.WriteAllBytes(systemLikeExe, Array.Empty<byte>());
        File.WriteAllBytes(selfLikeExe, Array.Empty<byte>());
        File.WriteAllText(readmeTxt, "not an exe");

        // Create two shortcuts pointing to the same MyCoolGame.exe to test deduplication
        CreateShortcut(Path.Combine(shortcutsDir, "My Cool Game.lnk"), myGameExe);
        string subDir = Path.Combine(shortcutsDir, "Games");
        Directory.CreateDirectory(subDir);
        CreateShortcut(Path.Combine(subDir, "My Cool Game Duplicate.lnk"), myGameExe);

        // Create shortcuts that must be filtered out
        CreateShortcut(Path.Combine(shortcutsDir, "Uninstall My Cool Game.lnk"), uninsExe);
        CreateShortcut(Path.Combine(shortcutsDir, "Windows Explorer.lnk"), systemLikeExe);
        CreateShortcut(Path.Combine(shortcutsDir, "KunciApp.lnk"), selfLikeExe);
        CreateShortcut(Path.Combine(shortcutsDir, "Readme.lnk"), readmeTxt);
        CreateShortcut(Path.Combine(shortcutsDir, "Missing Target.lnk"), Path.Combine(targetDir, "missing.exe"));

        var service = new AppDiscoveryService();
        IReadOnlyList<DiscoveredApp> discovered = service.GetInstalledApps(new[] { shortcutsDir, targetDir });

        var onlyApp = Assert.Single(discovered);
        Assert.Equal("mycoolgame.exe", onlyApp.ExecutableName);
        Assert.Equal(myGameExe, onlyApp.ExecutablePath, ignoreCase: true);
    }

    [Fact]
    public void GetFriendlyDisplayName_FallsBackToTitleOrFileName()
    {
        string missingExe = Path.Combine(_tempDir, "SampleGame.exe");

        Assert.Equal("Sample Window", AppDiscoveryService.GetFriendlyDisplayName(missingExe, "Sample Window"));
        Assert.Equal("SampleGame", AppDiscoveryService.GetFriendlyDisplayName(missingExe, null));
    }

    private static void CreateShortcut(string lnkPath, string targetPath)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell COM type not available.");

        dynamic shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Failed to instantiate WScript.Shell.");

        try
        {
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetPath;
            shortcut.Save();
        }
        finally
        {
            if (Marshal.IsComObject(shell))
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
