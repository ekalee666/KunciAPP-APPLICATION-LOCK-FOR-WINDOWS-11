using KunciApp.Services;
using Microsoft.Win32;

namespace KunciApp.Tests;

public sealed class StartupServiceTests : IDisposable
{
    private readonly string _testSubKeyPath;

    public StartupServiceTests()
    {
        _testSubKeyPath = $@"Software\KunciAppTests\{Guid.NewGuid():N}";
    }

    public void Dispose()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\KunciAppTests", throwOnMissingSubKey: false);
        }
        catch
        {
            // Best-effort registry cleanup.
        }
    }

    [Fact]
    public void SetAutoStart_TogglesRegistryEntrySafely()
    {
        var service = new StartupService(
            executablePath: @"C:\Program Files\KunciApp\KunciApp.exe",
            runKeySubPath: _testSubKeyPath,
            valueName: "KunciAppTest");

        Assert.False(service.IsAutoStartEnabled());

        Assert.True(service.SetAutoStart(true));
        Assert.True(service.IsAutoStartEnabled());

        using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(_testSubKeyPath, writable: false))
        {
            Assert.NotNull(key);
            Assert.Equal(@"""C:\Program Files\KunciApp\KunciApp.exe""", key!.GetValue("KunciAppTest") as string);
        }

        Assert.True(service.SetAutoStart(false));
        Assert.False(service.IsAutoStartEnabled());
    }
}
