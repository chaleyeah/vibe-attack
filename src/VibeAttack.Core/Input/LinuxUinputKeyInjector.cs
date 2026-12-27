using System.Runtime.InteropServices;
using System.Text;

namespace VibeAttack.Core.Input;

public sealed class LinuxUinputKeyInjector : IKeyInjector
{
    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvent
    {
        public long TvSec;
        public long TvUsec;
        public ushort Type;
        public ushort Code;
        public int Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InputId
    {
        public ushort BusType;
        public ushort Vendor;
        public ushort Product;
        public ushort Version;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UinputSetup
    {
        public InputId Id;
        public fixed byte Name[80];
        public uint FfEffectsMax;
    }

    private const string DevicePath = "/dev/uinput";
    private const string VirtualDeviceName = "Vibe Attack Virtual Keyboard";

    private const int O_WRONLY = 1;
    private const int O_NONBLOCK = 0x800;

    private const ushort BUS_USB = 0x03;
    private const ushort EV_SYN = 0x00;
    private const ushort EV_KEY = 0x01;
    private const ushort SYN_REPORT = 0x00;

    // Linux ioctl numbers computed from _IO('U', nr) and _IOW('U', nr, size)
    private const uint UI_DEV_CREATE = 0x5501u;
    private const uint UI_DEV_DESTROY = 0x5502u;
    private const uint UI_DEV_SETUP = 0x405C5503u; // sizeof(UinputSetup) == 92 (0x5C)
    private const uint UI_SET_EVBIT = 0x40045564u;
    private const uint UI_SET_KEYBIT = 0x40045565u;

    private const string FixText =
        "Grant write access to /dev/uinput:\n" +
        "  sudo usermod -aG input $USER\n" +
        "  echo 'KERNEL==\"uinput\", MODE=\"0660\", GROUP=\"input\", OPTIONS+=\"static_node=uinput\"' | sudo tee /etc/udev/rules.d/99-uinput.rules\n" +
        "  sudo udevadm control --reload-rules && sudo udevadm trigger\n" +
        "Then log out and back in.";

    private readonly object _gate = new();
    private int _fd = -1;
    private bool _disposed;

    public InputEnvironmentStatus CheckEnvironment()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return new InputEnvironmentStatus(
                IsReady: false,
                IsWarningOnly: false,
                Summary: "Linux uinput injector is inactive on non-Linux OS.",
                FixInstructions: "Run on Linux to use /dev/uinput.");
        }

        if (!File.Exists(DevicePath))
        {
            return new InputEnvironmentStatus(
                IsReady: false,
                IsWarningOnly: false,
                Summary: "/dev/uinput does not exist (uinput kernel module may not be loaded).",
                FixInstructions: "Load the module with 'sudo modprobe uinput', then:\n" + FixText);
        }

        lock (_gate)
        {
            if (_fd >= 0)
            {
                return new InputEnvironmentStatus(
                    IsReady: true,
                    IsWarningOnly: false,
                    Summary: "Linux /dev/uinput virtual keyboard is active.",
                    FixInstructions: null);
            }
        }

        var testFd = open(DevicePath, O_WRONLY | O_NONBLOCK);
        if (testFd < 0)
        {
            var errno = Marshal.GetLastWin32Error();
            return new InputEnvironmentStatus(
                IsReady: false,
                IsWarningOnly: false,
                Summary: $"Cannot open {DevicePath} for writing (errno {errno}).",
                FixInstructions: FixText);
        }

        _ = close(testFd);
        return new InputEnvironmentStatus(
            IsReady: true,
            IsWarningOnly: false,
            Summary: "Linux /dev/uinput is writable and ready.",
            FixInstructions: null);
    }

    public void KeyDown(KeyCode key) => EmitKey(key, value: 1);

    public void KeyUp(KeyCode key) => EmitKey(key, value: 0);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_fd >= 0)
            {
                try
                {
                    _ = ioctl(_fd, UI_DEV_DESTROY, IntPtr.Zero);
                }
                catch
                {
                    // Ignore destroy errors during teardown.
                }

                _ = close(_fd);
                _fd = -1;
            }
        }
    }

    private void EmitKey(KeyCode key, int value)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            throw new PlatformNotSupportedException("LinuxUinputKeyInjector can only send keys on Linux.");
        }

        var code = GetLinuxKeyCode(key);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureDeviceCreated();

            WriteEvent(EV_KEY, code, value);
            WriteEvent(EV_SYN, SYN_REPORT, 0);
        }
    }

    private unsafe void EnsureDeviceCreated()
    {
        if (_fd >= 0)
        {
            return;
        }

        var fd = open(DevicePath, O_WRONLY | O_NONBLOCK);
        if (fd < 0)
        {
            var errno = Marshal.GetLastWin32Error();
            throw new UnauthorizedAccessException($"Failed to open {DevicePath} (errno {errno}). {FixText}");
        }

        try
        {
            CheckIoctl(ioctl(fd, UI_SET_EVBIT, (IntPtr)EV_KEY), "UI_SET_EVBIT(EV_KEY)");
            CheckIoctl(ioctl(fd, UI_SET_EVBIT, (IntPtr)EV_SYN), "UI_SET_EVBIT(EV_SYN)");

            foreach (var key in Enum.GetValues<KeyCode>())
            {
                var linuxCode = GetLinuxKeyCode(key);
                CheckIoctl(ioctl(fd, UI_SET_KEYBIT, (IntPtr)linuxCode), $"UI_SET_KEYBIT({key})");
            }

            var setup = new UinputSetup
            {
                Id = new InputId
                {
                    BusType = BUS_USB,
                    Vendor = 0x1234,
                    Product = 0x5678,
                    Version = 1
                },
                FfEffectsMax = 0
            };

            var nameBytes = Encoding.UTF8.GetBytes(VirtualDeviceName);
            var copyLen = Math.Min(nameBytes.Length, 79);
            for (var i = 0; i < copyLen; i++)
            {
                setup.Name[i] = nameBytes[i];
            }

            CheckIoctl(ioctl(fd, UI_DEV_SETUP, new IntPtr(&setup)), "UI_DEV_SETUP");
            CheckIoctl(ioctl(fd, UI_DEV_CREATE, IntPtr.Zero), "UI_DEV_CREATE");

            // Give the kernel/compositor a brief window to attach the new virtual keyboard once.
            Thread.Sleep(150);
            _fd = fd;
        }
        catch
        {
            _ = close(fd);
            throw;
        }
    }

    private unsafe void WriteEvent(ushort type, ushort code, int value)
    {
        var ev = new InputEvent
        {
            TvSec = 0,
            TvUsec = 0,
            Type = type,
            Code = code,
            Value = value
        };

        var size = Marshal.SizeOf<InputEvent>();
        var written = write(_fd, new IntPtr(&ev), (IntPtr)size);
        if (written.ToInt64() != size)
        {
            var errno = Marshal.GetLastWin32Error();
            throw new IOException($"Short write to {DevicePath}: wrote {written} of {size} bytes (errno {errno}).");
        }
    }

    private static void CheckIoctl(int rc, string name)
    {
        if (rc < 0)
        {
            var errno = Marshal.GetLastWin32Error();
            throw new IOException($"uinput ioctl {name} failed (rc={rc}, errno={errno}).");
        }
    }

    private static ushort GetLinuxKeyCode(KeyCode key) => key switch
    {
        KeyCode.Up => 103,
        KeyCode.Down => 108,
        KeyCode.Left => 105,
        KeyCode.Right => 106,
        KeyCode.W => 17,
        KeyCode.A => 30,
        KeyCode.S => 31,
        KeyCode.D => 32,
        KeyCode.LeftCtrl => 29,
        KeyCode.RightCtrl => 97,
        KeyCode.LeftShift => 42,
        KeyCode.RightShift => 54,
        KeyCode.LeftAlt => 56,
        KeyCode.RightAlt => 100,
        KeyCode.Tab => 15,
        KeyCode.Space => 57,
        KeyCode.Enter => 28,
        KeyCode.Escape => 1,
        KeyCode.Grave => 41,
        KeyCode.D1 => 2,
        KeyCode.D2 => 3,
        KeyCode.D3 => 4,
        KeyCode.D4 => 5,
        KeyCode.D5 => 6,
        KeyCode.D6 => 7,
        KeyCode.D7 => 8,
        KeyCode.D8 => 9,
        KeyCode.D9 => 10,
        KeyCode.D0 => 11,
        KeyCode.F1 => 59,
        KeyCode.F2 => 60,
        KeyCode.F3 => 61,
        KeyCode.F4 => 62,
        KeyCode.F5 => 63,
        KeyCode.F6 => 64,
        KeyCode.F7 => 65,
        KeyCode.F8 => 66,
        KeyCode.F9 => 67,
        KeyCode.F10 => 68,
        KeyCode.F11 => 87,
        KeyCode.F12 => 88,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unsupported KeyCode.")
    };

    [DllImport("libc", SetLastError = true, EntryPoint = "open")]
    private static extern int open([MarshalAs(UnmanagedType.LPStr)] string pathname, int flags);

    [DllImport("libc", SetLastError = true, EntryPoint = "ioctl")]
    private static extern int ioctl(int fd, uint request, IntPtr argp);

    [DllImport("libc", SetLastError = true, EntryPoint = "write")]
    private static extern IntPtr write(int fd, IntPtr buf, IntPtr count);

    [DllImport("libc", SetLastError = true, EntryPoint = "close")]
    private static extern int close(int fd);
}
