namespace KunciApp.Models;

/// <summary>
/// Represents a running or installed application discovered on the machine.
/// </summary>
public sealed class DiscoveredApp
{
    public string DisplayName { get; set; } = string.Empty;

    public string ExecutableName { get; set; } = string.Empty;

    public string ExecutablePath { get; set; } = string.Empty;

    public string WindowTitle { get; set; } = string.Empty;

    public int? ProcessId { get; set; }

    /// <summary>
    /// Origin of discovery: "Running", "StartMenu", or "Desktop".
    /// </summary>
    public string Source { get; set; } = string.Empty;

    public string? IconPath { get; set; }
}
