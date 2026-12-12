using System.Runtime.InteropServices;

namespace Tullivo.Prototype;

// Created and disposed on the Avalonia UI thread. Only suppress idle sleep
// while this scan owns the request. The monitor may sleep and the user can
// still explicitly put the computer to sleep. Nothing is written to settings.
internal sealed class ScanPower : IDisposable
{
    private const uint Continuous = 0x80000000, SystemRequired = 1;
    private uint _previous;

    public ScanPower(bool requested)
    {
        if (requested && OperatingSystem.IsWindows() && AppFiles.CheckDirectory == null)
            _previous = SetThreadExecutionState(Continuous | SystemRequired);
    }

    public bool Active => _previous != 0;

    public void Dispose()
    {
        if (_previous == 0) return;
        SetThreadExecutionState(_previous | Continuous);
        _previous = 0;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SetThreadExecutionState(uint executionState);
}
