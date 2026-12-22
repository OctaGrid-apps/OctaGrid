using Microsoft.Win32;
using OctaGrid.Client.Desktop.Services;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>The version Settings > Apps > Installed apps shows, written under a registry key of the test's own.</summary>
public sealed class InstalledAppEntryTests : IDisposable
{
    private readonly string _path = $@"Software\OctaGrid.Tests-{Guid.NewGuid():N}";
    private readonly RegistryKey _uninstall;

    public InstalledAppEntryTests()
    {
        _uninstall = Registry.CurrentUser.CreateSubKey(_path);
    }

    public void Dispose()
    {
        _uninstall.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_path, throwOnMissingSubKey: false);
    }

    [Fact]
    public void SetDisplayVersion_replaces_the_numeric_version_with_the_full_one()
    {
        using var entry = _uninstall.CreateSubKey("OctaGrid");
        entry.SetValue("DisplayVersion", "1.0.0");

        InstalledAppEntry.SetDisplayVersion(_uninstall, "OctaGrid", "1.0.0-pre-alpha.1");

        Assert.Equal("1.0.0-pre-alpha.1", entry.GetValue("DisplayVersion"));
    }

    [Fact]
    public void SetDisplayVersion_does_not_create_a_missing_entry()
    {
        InstalledAppEntry.SetDisplayVersion(_uninstall, "OctaGrid", "1.0.0-pre-alpha.1");

        Assert.Empty(_uninstall.GetSubKeyNames());
    }
}
