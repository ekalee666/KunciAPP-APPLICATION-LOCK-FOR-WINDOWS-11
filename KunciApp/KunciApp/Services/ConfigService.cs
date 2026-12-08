using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using KunciApp.Models;

namespace KunciApp.Services;

/// <summary>
/// Persists <see cref="AppConfig"/> atomically to %LocalAppData%\KunciApp\config.json
/// (or a custom injected path for testing) with thread-safe mutation helpers.
/// </summary>
public sealed class ConfigService
{
    public const int MaxActivityLogs = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _lock = new();

    public ConfigService(string? configFilePath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigPath()
            : Path.GetFullPath(configFilePath);

        Current = new AppConfig();
        Load();
    }

    public string ConfigFilePath { get; }

    public AppConfig Current { get; private set; }

    public bool LastLoadWasCorrupted { get; private set; }

    public bool HasMasterPassword
    {
        get
        {
            lock (_lock)
            {
                return !string.IsNullOrWhiteSpace(Current.MasterPasswordHash) &&
                       !string.IsNullOrWhiteSpace(Current.MasterPasswordSalt);
            }
        }
    }

    public event EventHandler<AppConfig>? ConfigChanged;

    public static string GetDefaultConfigPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "KunciApp", "config.json");
    }

    /// <summary>
    /// Loads configuration from disk. Falls back to default settings if missing or corrupted.
    /// </summary>
    public AppConfig Load()
    {
        lock (_lock)
        {
            LastLoadWasCorrupted = false;

            if (!File.Exists(ConfigFilePath))
            {
                Current = new AppConfig();
                return Current;
            }

            try
            {
                string json = File.ReadAllText(ConfigFilePath);
                var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (loaded is null)
                {
                    throw new JsonException("Deserialized configuration was null.");
                }

                loaded.LockedApps ??= new List<LockedAppEntry>();
                loaded.ActivityLogs ??= new List<SecurityLogEntry>();

                if (loaded.ActivityLogs.Count > MaxActivityLogs)
                {
                    loaded.ActivityLogs = loaded.ActivityLogs.Take(MaxActivityLogs).ToList();
                }

                Current = loaded;
                return Current;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                LastLoadWasCorrupted = true;
                TryBackupCorruptedFile();
                Current = new AppConfig();
                return Current;
            }
        }
    }

    /// <summary>
    /// Atomically writes the current configuration to disk using a temporary file and rename.
    /// </summary>
    public void Save()
    {
        lock (_lock)
        {
            SaveInternal();
        }
    }

    /// <summary>
    /// Executes an atomic update on <see cref="Current"/>, persists it to disk, and raises <see cref="ConfigChanged"/>.
    /// </summary>
    public void UpdateConfig(Action<AppConfig> updateAction)
    {
        ArgumentNullException.ThrowIfNull(updateAction);

        AppConfig snapshot;
        lock (_lock)
        {
            updateAction(Current);
            Current.LockedApps ??= new List<LockedAppEntry>();
            Current.ActivityLogs ??= new List<SecurityLogEntry>();
            TrimLogsInternal();
            SaveInternal();
            snapshot = Current;
        }

        ConfigChanged?.Invoke(this, snapshot);
    }

    /// <summary>
    /// Adds a new locked app entry if it is valid, not a protected system process, and not already present.
    /// </summary>
    public bool AddLockedApp(LockedAppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        string normalized = LockedAppEntry.NormalizeExecutableName(
            string.IsNullOrWhiteSpace(entry.ExecutableName) ? entry.ExecutablePath : entry.ExecutableName);

        if (string.IsNullOrEmpty(normalized) || ProcessGuardService.IsProtectedSystemProcess(normalized))
        {
            return false;
        }

        AppConfig snapshot;
        lock (_lock)
        {
            bool exists = Current.LockedApps.Any(a =>
                string.Equals(
                    LockedAppEntry.NormalizeExecutableName(a.ExecutableName),
                    normalized,
                    StringComparison.OrdinalIgnoreCase));

            if (exists)
            {
                return false;
            }

            var stored = new LockedAppEntry
            {
                Id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id,
                DisplayName = string.IsNullOrWhiteSpace(entry.DisplayName)
                    ? Path.GetFileNameWithoutExtension(normalized)
                    : entry.DisplayName.Trim(),
                ExecutableName = normalized,
                ExecutablePath = entry.ExecutablePath?.Trim() ?? string.Empty,
                IsEnabled = entry.IsEnabled,
                AddedAt = entry.AddedAt == default ? DateTime.UtcNow : entry.AddedAt
            };

            Current.LockedApps.Add(stored);
            AppendLogInternal(new SecurityLogEntry
            {
                EventType = SecurityEventType.AppAdded,
                AppName = stored.DisplayName,
                ExecutableName = stored.ExecutableName,
                Details = $"Aplikasi {stored.DisplayName} ({stored.ExecutableName}) ditambahkan ke daftar kunci."
            });

            SaveInternal();
            snapshot = Current;
        }

        ConfigChanged?.Invoke(this, snapshot);
        return true;
    }

    /// <summary>
    /// Removes a locked app by its Id or executable name.
    /// </summary>
    public bool RemoveLockedApp(string idOrExecutableName)
    {
        if (string.IsNullOrWhiteSpace(idOrExecutableName))
        {
            return false;
        }

        string normalized = LockedAppEntry.NormalizeExecutableName(idOrExecutableName);
        AppConfig snapshot;

        lock (_lock)
        {
            var existing = Current.LockedApps.FirstOrDefault(a =>
                string.Equals(a.Id, idOrExecutableName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    LockedAppEntry.NormalizeExecutableName(a.ExecutableName),
                    normalized,
                    StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                return false;
            }

            Current.LockedApps.Remove(existing);
            AppendLogInternal(new SecurityLogEntry
            {
                EventType = SecurityEventType.AppRemoved,
                AppName = existing.DisplayName,
                ExecutableName = existing.ExecutableName,
                Details = $"Aplikasi {existing.DisplayName} ({existing.ExecutableName}) dihapus dari daftar kunci."
            });

            SaveInternal();
            snapshot = Current;
        }

        ConfigChanged?.Invoke(this, snapshot);
        return true;
    }

    /// <summary>
    /// Enables or disables locking for a configured app by its Id or executable name.
    /// </summary>
    public bool SetLockedAppEnabled(string idOrExecutableName, bool isEnabled)
    {
        if (string.IsNullOrWhiteSpace(idOrExecutableName))
        {
            return false;
        }

        string normalized = LockedAppEntry.NormalizeExecutableName(idOrExecutableName);
        AppConfig snapshot;

        lock (_lock)
        {
            var existing = Current.LockedApps.FirstOrDefault(a =>
                string.Equals(a.Id, idOrExecutableName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    LockedAppEntry.NormalizeExecutableName(a.ExecutableName),
                    normalized,
                    StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                return false;
            }

            existing.IsEnabled = isEnabled;
            SaveInternal();
            snapshot = Current;
        }

        ConfigChanged?.Invoke(this, snapshot);
        return true;
    }

    /// <summary>
    /// Inserts a security log entry at the top of the activity log (capped at <see cref="MaxActivityLogs"/>) and saves.
    /// </summary>
    public void AddSecurityLog(SecurityLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        AppConfig snapshot;
        lock (_lock)
        {
            AppendLogInternal(entry);
            SaveInternal();
            snapshot = Current;
        }

        ConfigChanged?.Invoke(this, snapshot);
    }

    public void LogSecurityEvent(
        SecurityEventType eventType,
        string appName = "",
        string executableName = "",
        string details = "")
    {
        AddSecurityLog(new SecurityLogEntry
        {
            Timestamp = DateTime.UtcNow,
            EventType = eventType,
            AppName = appName,
            ExecutableName = executableName,
            Details = details
        });
    }

    public void ClearActivityLogs()
    {
        AppConfig snapshot;
        lock (_lock)
        {
            Current.ActivityLogs.Clear();
            SaveInternal();
            snapshot = Current;
        }

        ConfigChanged?.Invoke(this, snapshot);
    }

    private void AppendLogInternal(SecurityLogEntry entry)
    {
        Current.ActivityLogs ??= new List<SecurityLogEntry>();
        Current.ActivityLogs.Insert(0, entry);
        TrimLogsInternal();
    }

    private void TrimLogsInternal()
    {
        if (Current.ActivityLogs.Count > MaxActivityLogs)
        {
            Current.ActivityLogs.RemoveRange(
                MaxActivityLogs,
                Current.ActivityLogs.Count - MaxActivityLogs);
        }
    }

    private void SaveInternal()
    {
        string? directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{ConfigFilePath}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(Current, JsonOptions);

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Ignore best-effort temp cleanup failure.
                }
            }
        }
    }

    private void TryBackupCorruptedFile()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                string backupPath = $"{ConfigFilePath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmssfff}";
                File.Copy(ConfigFilePath, backupPath, overwrite: true);
            }
        }
        catch
        {
            // Ignore backup failures during corrupted recovery.
        }
    }
}
