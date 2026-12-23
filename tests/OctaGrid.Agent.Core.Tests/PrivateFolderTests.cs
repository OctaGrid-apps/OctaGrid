using System.Runtime.Versioning;

namespace OctaGrid.Agent.Core.Tests;

public sealed class PrivateFolderTests : IDisposable
{
    public const UnixFileMode OwnerOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    public const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _work = Path.Combine(Path.GetTempPath(), "octagrid-tests", "private", Guid.NewGuid().ToString("N"));

    private string Folder => Path.Combine(_work, "folder");

    public PrivateFolderTests() => Directory.CreateDirectory(_work);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_link_is_refused_and_named(bool trailingSeparator)
    {
        var elsewhere = Path.Combine(_work, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        FolderLink.Create(Folder, elsewhere);

        var error = Assert.Throws<IOException>(() => PrivateFolder.Create(trailingSeparator ? Folder + Path.DirectorySeparatorChar : Folder));

        Assert.Contains(Folder, error.Message);
    }

    [Fact]
    public void A_link_that_leads_nowhere_is_refused()
    {
        var elsewhere = Path.Combine(_work, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        FolderLink.Create(Folder, elsewhere);
        Directory.Delete(elsewhere);

        Assert.Throws<IOException>(() => PrivateFolder.Create(Folder));
        Assert.False(Directory.Exists(elsewhere));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_new_folder_and_the_parents_it_needs_are_for_the_owner_only()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows.");
        var nested = Path.Combine(Folder, "nested");

        PrivateFolder.Create(nested);

        Assert.Equal(OwnerOnlyFolder, File.GetUnixFileMode(Folder));
        Assert.Equal(OwnerOnlyFolder, File.GetUnixFileMode(nested));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void An_existing_folder_others_can_enter_is_closed_to_them()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows.");
        Directory.CreateDirectory(Folder);
        File.SetUnixFileMode(Folder, OwnerOnlyFolder | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);

        PrivateFolder.Create(Folder);

        Assert.Equal(OwnerOnlyFolder, File.GetUnixFileMode(Folder));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_folder_of_another_account_is_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file ownership does not exist on Windows.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root may change the folders of every account.");

        var error = Assert.Throws<IOException>(() => PrivateFolder.Create("/usr"));

        Assert.Contains("/usr", error.Message);
    }
}
