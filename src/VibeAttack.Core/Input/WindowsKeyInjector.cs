using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace VibeAttack.Core.Input;

public sealed class WindowsKeyInjector : IKeyInjector
{
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint Type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT Mi;

        [FieldOffset(0)]
        public KEYBDINPUT Ki;

        [FieldOffset(0)]
        public HARDWAREINPUT Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_SCANCODE = 0x0008;

    private bool _disposed;

    public bool IsRunningAsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public InputEnvironmentStatus CheckEnvironment()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return new InputEnvironmentStatus(
                IsReady: false,
                IsWarningOnly: false,
                Summary: "Windows SendInput injector is inactive on non-Windows OS.",
                FixInstructions: "Run on Windows to use WindowsKeyInjector.");
        }

        if (IsRunningAsAdministrator())
        {
            return new InputEnvironmentStatus(
                IsReady: true,
                IsWarningOnly: false,
                Summary: "Windows SendInput ready (running as Administrator).",
                FixInstructions: null);
        }

        return new InputEnvironmentStatus(
            IsReady: true,
            IsWarningOnly: true,
            Summary: "Windows SendInput ready, but not elevated. Games with GameGuard or running as Admin may block synthetic keys.",
            FixInstructions: "If Helldivers 2 ignores inputs, right-click VibeAttack.exe and choose 'Run as administrator'.");
    }

    public void KeyDown(KeyCode key) => SendKey(key, isKeyUp: false);

    public void KeyUp(KeyCode key) => SendKey(key, isKeyUp: true);

    public void Dispose()
    {
        _disposed = true;
    }

    private void SendKey(KeyCode key, bool isKeyUp)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            throw new PlatformNotSupportedException("WindowsKeyInjector can only send keys on Windows.");
        }

        var (scanCode, isExtended) = GetScanCode(key);
        var flags = KEYEVENTF_SCANCODE;
        if (isExtended)
        {
            flags |= KEYEVENTF_EXTENDEDKEY;
        }

        if (isKeyUp)
        {
            flags |= KEYEVENTF_KEYUP;
        }

        var input = new INPUT
        {
            Type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                Ki = new KEYBDINPUT
                {
                    WVk = 0,
                    WScan = scanCode,
                    DwFlags = flags,
                    Time = 0,
                    DwExtraInfo = IntPtr.Zero
                }
            }
        };

        var inputs = new[] { input };
        var sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 1)
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"SendInput failed for key {key} (keyUp={isKeyUp}). Win32 error {error}.");
        }
    }

    private static (ushort ScanCode, bool IsExtended) GetScanCode(KeyCode key) => key switch
    {
        KeyCode.Up => (0x48, true),
        KeyCode.Down => (0x50, true),
        KeyCode.Left => (0x4B, true),
        KeyCode.Right => (0x4D, true),
        KeyCode.W => (0x11, false),
        KeyCode.A => (0x1E, false),
        KeyCode.S => (0x1F, false),
        KeyCode.D => (0x20, false),
        KeyCode.LeftCtrl => (0x1D, false),
        KeyCode.RightCtrl => (0x1D, true),
        KeyCode.LeftShift => (0x2A, false),
        KeyCode.RightShift => (0x36, false),
        KeyCode.LeftAlt => (0x38, false),
        KeyCode.RightAlt => (0x38, true),
        KeyCode.Tab => (0x0F, false),
        KeyCode.Space => (0x39, false),
        KeyCode.Enter => (0x1C, false),
        KeyCode.Escape => (0x01, false),
        KeyCode.Grave => (0x29, false),
        KeyCode.D1 => (0x02, false),
        KeyCode.D2 => (0x03, false),
        KeyCode.D3 => (0x04, false),
        KeyCode.D4 => (0x05, false),
        KeyCode.D5 => (0x06, false),
        KeyCode.D6 => (0x07, false),
        KeyCode.D7 => (0x08, false),
        KeyCode.D8 => (0x09, false),
        KeyCode.D9 => (0x0A, false),
        KeyCode.D0 => (0x0B, false),
        KeyCode.F1 => (0x3B, false),
        KeyCode.F2 => (0x3C, false),
        KeyCode.F3 => (0x3D, false),
        KeyCode.F4 => (0x3E, false),
        KeyCode.F5 => (0x3F, false),
        KeyCode.F6 => (0x40, false),
        KeyCode.F7 => (0x41, false),
        KeyCode.F8 => (0x42, false),
        KeyCode.F9 => (0x43, false),
        KeyCode.F10 => (0x44, false),
        KeyCode.F11 => (0x57, false),
        KeyCode.F12 => (0x58, false),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unsupported KeyCode.")
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
