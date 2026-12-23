using System.Diagnostics;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>Makes a folder that leads somewhere else.</summary>
internal static class FolderLink
{
    public static void Create(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        // A junction, because a symbolic link needs a right that ordinary Windows accounts lack.
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", path, target])
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"Could not create the junction: {error}");
    }
}
