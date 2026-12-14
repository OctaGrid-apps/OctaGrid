using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Windows efficiency mode (EcoQoS): with execution-speed throttling on, Windows schedules the process on efficient
/// cores and lower clock speeds. Work is slowed, not stopped, so printers stay monitored.
/// </summary>
public sealed partial class WindowsProcessEfficiency : IProcessEfficiency
{
    private const int ProcessPowerThrottling = 4;
    private const uint CurrentVersion = 1;
    private const uint ExecutionSpeed = 0x1;

    private readonly ILogger<WindowsProcessEfficiency> _logger;
    private bool? _enabled;

    public WindowsProcessEfficiency(ILogger<WindowsProcessEfficiency>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsProcessEfficiency>.Instance;
    }

    public void SetEfficiencyMode(bool enabled)
    {
        if (_enabled == enabled)
        {
            return;
        }

        var state = new PowerThrottlingState
        {
            Version = CurrentVersion,
            ControlMask = ExecutionSpeed,
            StateMask = enabled ? ExecutionSpeed : 0
        };
        if (SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>()))
        {
            _enabled = enabled;
            _logger.LogInformation("Efficiency mode {State}", enabled ? "on" : "off");
        }
        else
        {
            _logger.LogWarning("Could not turn efficiency mode {State}: Win32 error {Error}", enabled ? "on" : "off", Marshal.GetLastPInvokeError());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int informationClass, ref PowerThrottlingState information, uint size);
}
