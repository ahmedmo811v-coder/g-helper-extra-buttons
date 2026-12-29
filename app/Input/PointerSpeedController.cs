#nullable enable
using System.ComponentModel;
using System.Runtime.InteropServices;
using GHelper.Peripherals.Mouse.Models.Daxi;

namespace GHelper.Input;

internal sealed class PointerSpeedController : IDisposable
{
    private readonly Func<int> _readSpeed;
    private readonly Action<int> _writeSpeed;
    private int? _originalSpeed;
    internal int? AppliedSpeed { get; private set; }

    internal PointerSpeedController() : this(ReadWindowsSpeed, WriteWindowsSpeed) { }

    internal PointerSpeedController(Func<int> readSpeed, Action<int> writeSpeed)
    {
        _readSpeed = readSpeed;
        _writeSpeed = writeSpeed;
    }

    internal void Apply(int? speed, bool active)
    {
        ProfileStore.ValidatePointerSpeed(speed);
        if (!active || speed == null)
        {
            Restore();
            return;
        }
        if (AppliedSpeed == speed)
            return;

        int current = _readSpeed();
        // Adopt a speed changed outside the app as the new baseline instead of
        // overwriting that preference when this temporary override ends.
        if (AppliedSpeed.HasValue && current != AppliedSpeed.Value)
            _originalSpeed = current;
        _originalSpeed ??= current;
        if (current != speed.Value)
            _writeSpeed(speed.Value);
        AppliedSpeed = speed;
    }

    internal void Restore()
    {
        if (_originalSpeed is not int original)
            return;

        int current = _readSpeed();
        if (AppliedSpeed == current && current != original)
            _writeSpeed(original);
        AppliedSpeed = null;
        _originalSpeed = null;
    }

    public void Dispose() => Restore();

    internal static int ReadWindowsSpeed()
    {
        if (!GetSystemParameters(0x0070, 0, out int speed, 0)) // SPI_GETMOUSESPEED
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read Windows pointer speed.");
        return speed;
    }

    private static void WriteWindowsSpeed(int speed)
    {
        // No SPIF_UPDATEINIFILE: profile overrides must not persist to Windows settings.
        if (!SetSystemParameters(0x0071, 0, (IntPtr)speed, 0)) // SPI_SETMOUSESPEED
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not change Windows pointer speed.");
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemParameters(uint action, uint param, out int value, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemParameters(uint action, uint param, IntPtr value, uint flags);
}
