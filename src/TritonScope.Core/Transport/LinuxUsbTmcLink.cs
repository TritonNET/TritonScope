using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TritonScope.Core.Transport;

/// <summary>
/// The scope through Linux's own USBTMC driver, which shows it as /dev/usbtmcN and does the protocol itself: a
/// write() is one command, a read() one reply. Ordinary users need a udev rule to open it (see the README).
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxUsbTmcLink : IScopeLink
{
    private int _fd;
    private uint _timeoutMs;
    private byte[]? _buffer;

    private LinuxUsbTmcLink(int fd, string path, string serial)
    {
        _fd = fd;
        Path = path;
        Serial = serial;
    }

    public string Path { get; }
    public string Serial { get; }

    public string Description => $"USB {Serial} ({System.IO.Path.GetFileName(Path)})";

    /// <summary>The longest reply accepted: a 1M-point waveform with its header fits.</summary>
    public int MaxReplyBytes { get; init; } = 2 * 1024 * 1024;

    public static LinuxUsbTmcLink Open(string path, string serial)
    {
        int fd = open(path, ORdWr);
        if (fd < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            throw error switch
            {
                EAcces => new ScopeLinkException(
                    $"No permission to open {path}. Add the udev rule from the README, then plug the scope in again."),
                EBusy => new ScopeLinkException($"{path} is in use by another program."),
                _ => new ScopeLinkException($"Can't open {path}: {Marshal.GetPInvokeErrorMessage(error)}"),
            };
        }
        return new LinuxUsbTmcLink(fd, path, serial);
    }

    public unsafe void Write(ReadOnlySpan<byte> message)
    {
        fixed (byte* p = message)
        {
            int offset = 0;
            while (offset < message.Length)
            {
                nint n = write(_fd, p + offset, (nuint)(message.Length - offset));
                if (n < 0)
                    throw Error("send to the scope");
                offset += (int)n;
            }
        }
    }

    public unsafe byte[] Read(TimeSpan timeout)
    {
        uint ms = (uint)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue);
        if (ms != _timeoutMs)
        {
            // Older kernels lack this ioctl and keep their 5 s default.
            ioctl(_fd, UsbTmcIoctlSetTimeout, ref ms);
            _timeoutMs = ms;
        }
        var buffer = _buffer ??= new byte[MaxReplyBytes];
        fixed (byte* p = buffer)
        {
            nint n = read(_fd, p, (nuint)buffer.Length);
            if (n < 0)
                throw Error("read from the scope");
            return buffer.AsSpan(0, (int)n).ToArray();
        }
    }

    public void Clear()
    {
        uint unused = 0;
        ioctl(_fd, UsbTmcIoctlClear, ref unused);
    }

    private static Exception Error(string what)
    {
        int error = Marshal.GetLastPInvokeError();
        return error switch
        {
            ETimedOut => new TimeoutException("The scope didn't reply in time."),
            ENoDev or ENxIo or EShutdown => new ScopeGoneException($"Can't {what}: it was unplugged or switched off."),
            _ => new ScopeLinkException($"Can't {what}: {Marshal.GetPInvokeErrorMessage(error)}"),
        };
    }

    public void Dispose()
    {
        if (_fd >= 0)
        {
            close(_fd);
            _fd = -1;
        }
    }

    // <linux/usb/tmc.h>: USBTMC_IOC_NR is '['; CLEAR is _IO(91, 2), SET_TIMEOUT is _IOW(91, 10, __u32).
    private const ulong UsbTmcIoctlClear = 0x5B02;
    private const ulong UsbTmcIoctlSetTimeout = 0x40045B0A;
    private const int ORdWr = 2;
    private const int EAcces = 13, EBusy = 16, ENoDev = 19, ENxIo = 6, ETimedOut = 110, EShutdown = 108;

    [DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] private static extern unsafe nint read(int fd, byte* buffer, nuint count);
    [DllImport("libc", SetLastError = true)] private static extern unsafe nint write(int fd, byte* buffer, nuint count);
    [DllImport("libc", SetLastError = true)] private static extern int ioctl(int fd, ulong request, ref uint value);
}
