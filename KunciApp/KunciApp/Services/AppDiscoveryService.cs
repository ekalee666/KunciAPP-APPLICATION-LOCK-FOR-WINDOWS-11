using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KunciApp.Models;

namespace KunciApp.Services;

/// <summary>
/// Discovers running applications and installed programs/games from the Start Menu and Desktop,
/// filtering out KunciApp itself and protected Windows system processes.
/// </summary>
public sealed class AppDiscoveryService
{
    private readonly ConcurrentDictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns currently running user-facing applications that have a visible main window.
    /// </summary>
    public IReadOnlyList<DiscoveredApp> GetRunningApps()
    {
        int selfPid = Environment.ProcessId;
        var discoveredByExe = new Dictionary<string, DiscoveredApp>(StringComparer.OrdinalIgnoreCase);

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

                    string rawName = process.ProcessName;
                    if (ProcessGuardService.IsProtectedSystemProcess(rawName))
                    {
                        continue;
                    }

                    IntPtr hwnd = process.MainWindowHandle;
                    string windowTitle = string.Empty;
                    try
                    {
                        windowTitle = process.MainWindowTitle ?? string.Empty;
                    }
                    catch
                    {
                        // Ignore inaccessible window title.
                    }

                    bool hasVisibleWindow = hwnd != IntPtr.Zero &&
                        (NativeMethods.IsWindowVisible(hwnd) || !string.IsNullOrWhiteSpace(windowTitle));

                    if (!hasVisibleWindow)
                    {
                        continue;
                    }

                    string exePath = TryGetProcessPath(process);
                    string normalizedExe = LockedAppEntry.NormalizeExecutableName(
                        string.IsNullOrWhiteSpace(exePath) ? rawName : exePath);

                    if (string.IsNullOrEmpty(normalizedExe) ||
                        ProcessGuardService.IsProtectedSystemProcess(normalizedExe))
                    {
                        continue;
                    }

                    string displayName = !string.IsNullOrWhiteSpace(exePath)
                        ? GetFriendlyDisplayName(exePath, windowTitle)
                        : (!string.IsNullOrWhiteSpace(windowTitle) ? windowTitle.Trim() : rawName);

                    var candidate = new DiscoveredApp
                    {
                        DisplayName = displayName,
                        ExecutableName = normalizedExe,
                        ExecutablePath = exePath,
                        WindowTitle = windowTitle,
                        ProcessId = process.Id,
                        Source = "Running",
                        IconPath = string.IsNullOrWhiteSpace(exePath) ? null : exePath
                    };

                    if (!discoveredByExe.TryGetValue(normalizedExe, out var existing) ||
                        (string.IsNullOrWhiteSpace(existing.ExecutablePath) && !string.IsNullOrWhiteSpace(candidate.ExecutablePath)))
                    {
                        discoveredByExe[normalizedExe] = candidate;
                    }
                }
                catch
                {
                    // Skip processes that exit mid-enumeration or deny access.
                }
            }
        }

        return discoveredByExe.Values
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Scans Start Menu and Desktop folders for installed apps and games (.lnk shortcuts and .exe files).
    /// </summary>
    public IReadOnlyList<DiscoveredApp> GetInstalledApps(IEnumerable<string>? customDirectories = null)
    {
        var searchRoots = customDirectories is not null
            ? customDirectories
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(d => (Path: d, Source: "Custom"))
                .ToList()
            : GetDefaultSearchDirectories();

        var discoveredByExe = new Dictionary<string, DiscoveredApp>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rootDir, source) in searchRoots)
        {
            if (!Directory.Exists(rootDir))
            {
                continue;
            }

            foreach (string filePath in EnumerateShortcutAndExeFiles(rootDir))
            {
                try
                {
                    DiscoveredApp? app = TryCreateDiscoveredAppFromFile(filePath, source);
                    if (app is null)
                    {
                        continue;
                    }

                    if (!discoveredByExe.TryGetValue(app.ExecutableName, out var existing))
                    {
                        discoveredByExe[app.ExecutableName] = app;
                    }
                    else if (existing.Source != "Desktop" && app.Source == "Desktop")
                    {
                        // Prefer Desktop shortcut naming if duplicate.
                        discoveredByExe[app.ExecutableName] = app;
                    }
                }
                catch
                {
                    // Skip malformed shortcuts or inaccessible files.
                }
            }
        }

        return discoveredByExe.Values
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Extracts and caches a thread-safe frozen WPF <see cref="ImageSource"/> icon for an executable or shortcut.
    /// </summary>
    public ImageSource? GetAppIcon(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        return _iconCache.GetOrAdd(filePath, static path => ExtractFrozenIcon(path));
    }

    /// <summary>
    /// Determines a human-friendly display name from an executable's version info or filename.
    /// </summary>
    public static string GetFriendlyDisplayName(string executablePath, string? fallbackTitle = null)
    {
        if (!string.IsNullOrWhiteSpace(executablePath) && File.Exists(executablePath))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(executablePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                {
                    return info.FileDescription.Trim();
                }

                if (!string.IsNullOrWhiteSpace(info.ProductName))
                {
                    return info.ProductName.Trim();
                }
            }
            catch
            {
                // Ignore version info errors.
            }
        }

        if (!string.IsNullOrWhiteSpace(fallbackTitle))
        {
            return fallbackTitle.Trim();
        }

        return Path.GetFileNameWithoutExtension(executablePath);
    }

    private static List<(string Path, string Source)> GetDefaultSearchDirectories()
    {
        return new List<(string Path, string Source)>
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "StartMenu"),
            (Environment.GetFolderPath(Environment.SpecialFolder.Programs), "StartMenu"),
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Desktop")
        };
    }

    private static IEnumerable<string> EnumerateShortcutAndExeFiles(string rootDir)
    {
        var pendingDirs = new Stack<string>();
        pendingDirs.Push(rootDir);

        while (pendingDirs.Count > 0)
        {
            string currentDir = pendingDirs.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir);
            }
            catch
            {
                continue;
            }

            foreach (string file in files)
            {
                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir);
            }
            catch
            {
                continue;
            }

            foreach (string subDir in subDirs)
            {
                pendingDirs.Push(subDir);
            }
        }
    }

    private static DiscoveredApp? TryCreateDiscoveredAppFromFile(string filePath, string source)
    {
        string targetExePath;
        string displayName;

        if (filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string? resolved = ResolveShortcutTarget(filePath);
            if (string.IsNullOrWhiteSpace(resolved) ||
                !resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(resolved))
            {
                return null;
            }

            targetExePath = resolved;
            displayName = Path.GetFileNameWithoutExtension(filePath);
        }
        else if (filePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            targetExePath = filePath;
            displayName = GetFriendlyDisplayName(filePath);
        }
        else
        {
            return null;
        }

        string normalizedExe = LockedAppEntry.NormalizeExecutableName(targetExePath);
        if (string.IsNullOrEmpty(normalizedExe) ||
            ProcessGuardService.IsProtectedSystemProcess(normalizedExe) ||
            IsLikelyUninstallerOrHelper(normalizedExe, displayName))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            displayName = Path.GetFileNameWithoutExtension(normalizedExe);
        }

        return new DiscoveredApp
        {
            DisplayName = displayName.Trim(),
            ExecutableName = normalizedExe,
            ExecutablePath = targetExePath,
            WindowTitle = string.Empty,
            ProcessId = null,
            Source = source,
            IconPath = targetExePath
        };
    }

    private static bool IsLikelyUninstallerOrHelper(string normalizedExe, string displayName)
    {
        string exeBase = Path.GetFileNameWithoutExtension(normalizedExe);
        if (exeBase.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
            exeBase.StartsWith("uninstall", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return displayName.Contains("uninstall", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveShortcutTarget(string lnkPath)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return null;
            }

            try
            {
                dynamic shortcut = shell.CreateShortcut(lnkPath);
                string? targetPath = shortcut?.TargetPath as string;
                if (!string.IsNullOrWhiteSpace(targetPath))
                {
                    return Environment.ExpandEnvironmentVariables(targetPath.Trim());
                }
            }
            finally
            {
                if (Marshal.IsComObject(shell))
                {
                    Marshal.FinalReleaseComObject(shell);
                }
            }
        }
        catch
        {
            // Ignore COM failures for malformed or non-file shortcuts.
        }

        return null;
    }

    private static string TryGetProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName ?? string.Empty;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return NativeMethods.TryQueryFullProcessImageName(process.Id) ?? string.Empty;
        }
    }

    private static ImageSource? ExtractFrozenIcon(string filePath)
    {
        try
        {
            using System.Drawing.Icon? icon = System.Drawing.Icon.ExtractAssociatedIcon(filePath);
            if (icon is null)
            {
                return null;
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
    }

    private static class NativeMethods
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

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

        public static string? TryQueryFullProcessImageName(int processId)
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
    }
}
