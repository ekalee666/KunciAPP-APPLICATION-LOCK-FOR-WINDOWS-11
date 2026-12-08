using System.IO;
using System.Security;
using Microsoft.Win32;

namespace KunciApp.Services;

/// <summary>
/// Manages Windows auto-start registration under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public sealed class StartupService
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "KunciApp";

    private readonly string _executablePath;
    private readonly string _runKeySubPath;
    private readonly string _valueName;

    public StartupService(
        string? executablePath = null,
        string? runKeySubPath = null,
        string? valueName = null)
    {
        _executablePath = string.IsNullOrWhiteSpace(executablePath)
            ? Environment.ProcessPath ?? string.Empty
            : executablePath;
        _runKeySubPath = string.IsNullOrWhiteSpace(runKeySubPath)
            ? DefaultRunKeyPath
            : runKeySubPath;
        _valueName = string.IsNullOrWhiteSpace(valueName)
            ? DefaultValueName
            : valueName;
    }

    /// <summary>
    /// Checks whether KunciApp is currently registered to run at Windows startup.
    /// </summary>
    public bool IsAutoStartEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runKeySubPath, writable: false);
            if (key is null)
            {
                return false;
            }

            return key.GetValue(_valueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Enables or disables KunciApp in HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
    /// </summary>
    public bool SetAutoStart(bool enabled)
    {
        try
        {
            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(_executablePath))
                {
                    return false;
                }

                using RegistryKey? key = Registry.CurrentUser.CreateSubKey(_runKeySubPath, writable: true);
                if (key is null)
                {
                    return false;
                }

                key.SetValue(_valueName, $"\"{_executablePath}\"", RegistryValueKind.String);
                return true;
            }
            else
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runKeySubPath, writable: true);
                key?.DeleteValue(_valueName, throwOnMissingValue: false);
                return true;
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
