using System.IO;

namespace KunciApp.Models;

/// <summary>
/// Represents an application or game configured to require a password before running.
/// </summary>
public sealed class LockedAppEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Normalized executable file name (e.g., "RobloxPlayerBeta.exe").
    /// </summary>
    public string ExecutableName { get; set; } = string.Empty;

    /// <summary>
    /// Optional full path to the executable for icon extraction and relaunching if terminated.
    /// </summary>
    public string ExecutablePath { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Normalizes an executable name or path to a lowercase filename ending with ".exe".
    /// Returns an empty string if the input is null or whitespace.
    /// </summary>
    public static string NormalizeExecutableName(string? executableNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(executableNameOrPath))
        {
            return string.Empty;
        }

        var trimmed = executableNameOrPath.Trim().Trim('"');
        var fileName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return string.Empty;
        }

        if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            fileName += ".exe";
        }

        return fileName.ToLowerInvariant();
    }
}
