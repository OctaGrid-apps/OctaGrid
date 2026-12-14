using OctaGrid.Client.Desktop.Services;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>Reading whether the user turned the sign-in entry off in Task Manager or Windows Settings.</summary>
public sealed class RunKeyStartupLaunchTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData(new byte[0], false)]
    [InlineData(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 0x03, 0, 0, 0, 0x5C, 0x1A, 0x7B, 0x40, 0x2E, 0x63, 0xDB, 0x01 }, true)]
    public void IsTurnedOffByUser_reads_the_first_byte(byte[]? approved, bool turnedOff)
    {
        Assert.Equal(turnedOff, RunKeyStartupLaunch.IsTurnedOffByUser(approved));
    }
}
