using System.IO;
using KunciApp.Models;
using KunciApp.Services;

namespace KunciApp.Tests;

public sealed class ConfigServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public ConfigServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KunciAppTests", Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void Constructor_WhenFileMissing_InitializesDefaults()
    {
        var configService = new ConfigService(_configPath);

        Assert.Equal(Path.GetFullPath(_configPath), configService.ConfigFilePath);
        Assert.False(configService.LastLoadWasCorrupted);
        Assert.False(configService.HasMasterPassword);
        Assert.True(configService.Current.IsProtectionEnabled);
        Assert.True(configService.Current.RequirePasswordToOpenSettings);
        Assert.False(configService.Current.AutoStartWithWindows);
        Assert.Equal(0, configService.Current.ReLockAfterMinutes);
        Assert.Empty(configService.Current.LockedApps);
        Assert.Empty(configService.Current.ActivityLogs);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllSettingsAndLeavesNoTempFiles()
    {
        var passwordService = new PasswordService();
        var (hash, salt) = passwordService.HashPassword("OrangTua123");

        var writer = new ConfigService(_configPath);
        writer.UpdateConfig(cfg =>
        {
            cfg.MasterPasswordHash = hash;
            cfg.MasterPasswordSalt = salt;
            cfg.PasswordHint = "Ulang tahun ibu";
            cfg.IsProtectionEnabled = false;
            cfg.RequirePasswordToOpenSettings = false;
            cfg.AutoStartWithWindows = true;
            cfg.ReLockAfterMinutes = 15;
        });

        writer.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Roblox",
            ExecutableName = "RobloxPlayerBeta.exe",
            ExecutablePath = @"C:\Games\Roblox\RobloxPlayerBeta.exe",
            IsEnabled = true
        });
        writer.LogSecurityEvent(SecurityEventType.UnlockSucceeded, "Roblox", "robloxplayerbeta.exe", "Test unlock");

        // Ensure atomic save cleaned up any .tmp files
        string[] tempFiles = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.Empty(tempFiles);

        var reader = new ConfigService(_configPath);

        Assert.False(reader.LastLoadWasCorrupted);
        Assert.True(reader.HasMasterPassword);
        Assert.Equal(hash, reader.Current.MasterPasswordHash);
        Assert.Equal(salt, reader.Current.MasterPasswordSalt);
        Assert.Equal("Ulang tahun ibu", reader.Current.PasswordHint);
        Assert.False(reader.Current.IsProtectionEnabled);
        Assert.False(reader.Current.RequirePasswordToOpenSettings);
        Assert.True(reader.Current.AutoStartWithWindows);
        Assert.Equal(15, reader.Current.ReLockAfterMinutes);

        var app = Assert.Single(reader.Current.LockedApps);
        Assert.Equal("Roblox", app.DisplayName);
        Assert.Equal("robloxplayerbeta.exe", app.ExecutableName);
        Assert.Equal(@"C:\Games\Roblox\RobloxPlayerBeta.exe", app.ExecutablePath);
        Assert.True(app.IsEnabled);

        Assert.Equal(2, reader.Current.ActivityLogs.Count);
        Assert.Equal(SecurityEventType.UnlockSucceeded, reader.Current.ActivityLogs[0].EventType);
        Assert.Equal(SecurityEventType.AppAdded, reader.Current.ActivityLogs[1].EventType);
    }

    [Theory]
    [InlineData("{ invalid json !!!")]
    [InlineData("null")]
    public void Load_WhenConfigCorrupted_FallsBackToDefaultAndCreatesBackup(string badJson)
    {
        File.WriteAllText(_configPath, badJson);

        var configService = new ConfigService(_configPath);

        Assert.True(configService.LastLoadWasCorrupted);
        Assert.False(configService.HasMasterPassword);
        Assert.True(configService.Current.IsProtectionEnabled);
        Assert.Empty(configService.Current.LockedApps);

        string[] backups = Directory.GetFiles(_tempDir, "config.json.corrupt.*");
        Assert.Single(backups);
    }

    [Fact]
    public void AddRemoveAndToggleLockedApps_HandlesNormalizationDuplicatesAndSystemProcesses()
    {
        var configService = new ConfigService(_configPath);
        int changeCount = 0;
        configService.ConfigChanged += (_, _) => changeCount++;

        // Protected Windows processes & KunciApp itself cannot be added
        Assert.False(configService.AddLockedApp(new LockedAppEntry { DisplayName = "Explorer", ExecutableName = "explorer.exe" }));
        Assert.False(configService.AddLockedApp(new LockedAppEntry { DisplayName = "Task Manager", ExecutableName = "TASKMGR" }));
        Assert.False(configService.AddLockedApp(new LockedAppEntry { DisplayName = "KunciApp", ExecutableName = @"C:\Apps\KunciApp.exe" }));
        Assert.Empty(configService.Current.LockedApps);

        // Add valid app using path/name without .exe
        Assert.True(configService.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Minecraft",
            ExecutableName = "Minecraft",
            ExecutablePath = @"C:\Games\Minecraft.exe"
        }));

        // Duplicate detection is case-insensitive and ignores .exe differences
        Assert.False(configService.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Minecraft Duplicate",
            ExecutableName = "MINECRAFT.EXE"
        }));
        Assert.False(configService.AddLockedApp(new LockedAppEntry
        {
            DisplayName = "Minecraft Path Duplicate",
            ExecutablePath = @"D:\Other\minecraft.exe"
        }));

        var added = Assert.Single(configService.Current.LockedApps);
        Assert.Equal("minecraft.exe", added.ExecutableName);

        // Toggle enabled state
        Assert.True(configService.SetLockedAppEnabled("MINECRAFT", false));
        Assert.False(configService.Current.LockedApps[0].IsEnabled);
        Assert.False(configService.SetLockedAppEnabled("nonexistent.exe", true));

        // Remove by executable name without .exe
        Assert.True(configService.RemoveLockedApp("minecraft"));
        Assert.Empty(configService.Current.LockedApps);
        Assert.False(configService.RemoveLockedApp("minecraft"));

        Assert.Equal(3, changeCount); // Add + Toggle + Remove
    }

    [Fact]
    public void ActivityLogs_AreCappedAtMaxActivityLogsAndCanBeCleared()
    {
        var configService = new ConfigService(_configPath);
        int totalEntries = ConfigService.MaxActivityLogs + 15;

        for (int i = 0; i < totalEntries; i++)
        {
            configService.LogSecurityEvent(
                SecurityEventType.LockTriggered,
                $"App {i}",
                $"app{i}.exe",
                $"Entry #{i}");
        }

        Assert.Equal(ConfigService.MaxActivityLogs, configService.Current.ActivityLogs.Count);
        // Most recent entry is inserted at index 0
        Assert.Equal($"Entry #{totalEntries - 1}", configService.Current.ActivityLogs[0].Details);
        Assert.Equal("Entry #15", configService.Current.ActivityLogs[^1].Details);

        // Reload from disk to verify persisted cap
        var reloaded = new ConfigService(_configPath);
        Assert.Equal(ConfigService.MaxActivityLogs, reloaded.Current.ActivityLogs.Count);

        configService.ClearActivityLogs();
        Assert.Empty(configService.Current.ActivityLogs);
    }
}
