using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace TritonScope.Core.Transport;

/// <summary>
/// The scope's bulk endpoints through Windows' WinUSB driver. Windows has no USBTMC driver of its own, so the scope
/// needs WinUSB installed for it once, with Zadig. <see cref="UsbTmcLink"/> speaks USBTMC over these pipes.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WinUsbPipes : IUsbPipes
{
    private readonly SafeFileHandle _device;
    private IntPtr _winusb;
    private readonly byte _bulkOut;

    private WinUsbPipes(SafeFileHandle device, IntPtr winusb, int interfaceNumber, byte bulkIn, byte bulkOut, int packet)
    {
        _device = device;
        _winusb = winusb;
        InterfaceNumber = interfaceNumber;
        BulkInAddress = bulkIn;
        _bulkOut = bulkOut;
        BulkInPacketSize = packet;
    }

    public int InterfaceNumber { get; }
    public byte BulkInAddress { get; }
    public int BulkInPacketSize { get; }

    /// <summary>Opens the device at a WinUSB device interface path and finds its bulk endpoints.</summary>
    public static WinUsbPipes Open(string devicePath)
    {
        var device = CreateFileW(devicePath, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero,
            OpenExisting, FileAttributeNormal | FileFlagOverlapped, IntPtr.Zero);
        if (device.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            device.Dispose();
            throw error == ErrorAccessDenied
                ? new ScopeLinkException("The scope is in use by another program. Close it (UltraScope, another TritonScope) and try again.")
                : new ScopeLinkException($"Can't open the scope: {new Win32Exception(error).Message}");
        }
        if (!WinUsb_Initialize(device, out IntPtr winusb))
        {
            int error = Marshal.GetLastPInvokeError();
            device.Dispose();
            throw new ScopeLinkException($"Can't start WinUSB for the scope: {new Win32Exception(error).Message}");
        }
        try
        {
            if (!WinUsb_QueryInterfaceSettings(winusb, 0, out UsbInterfaceDescriptor descriptor))
                throw Error("read the scope's USB interface");
            byte bulkIn = 0, bulkOut = 0;
            int packet = 64;
            for (byte i = 0; i < descriptor.NumEndpoints; i++)
            {
                if (!WinUsb_QueryPipe(winusb, 0, i, out WinUsbPipeInformation pipe))
                    throw Error("read the scope's USB endpoints");
                if (pipe.PipeType != PipeTypeBulk)
                    continue;
                if ((pipe.PipeId & 0x80) != 0 && bulkIn == 0)
                {
                    bulkIn = pipe.PipeId;
                    packet = pipe.MaximumPacketSize;
                }
                else if ((pipe.PipeId & 0x80) == 0 && bulkOut == 0)
                    bulkOut = pipe.PipeId;
            }
            if (bulkIn == 0 || bulkOut == 0)
                throw new ScopeLinkException("The scope's USB interface has no bulk endpoints; it isn't a USBTMC device.");
            return new WinUsbPipes(device, winusb, descriptor.InterfaceNumber, bulkIn, bulkOut, packet);
        }
        catch
        {
            WinUsb_Free(winusb);
            device.Dispose();
            throw;
        }
    }

    public void BulkWrite(ReadOnlySpan<byte> data, int timeoutMs)
    {
        SetTimeout(_bulkOut, timeoutMs);
        fixed (byte* p = data)
        {
            if (!WinUsb_WritePipe(_winusb, _bulkOut, p, (uint)data.Length, out uint written, IntPtr.Zero))
                throw Error("send to the scope");
            if (written != data.Length)
                throw new ScopeLinkException($"Only {written} of {data.Length} bytes went to the scope.");
        }
    }

    public int BulkRead(Span<byte> buffer, int timeoutMs)
    {
        SetTimeout(BulkInAddress, timeoutMs);
        fixed (byte* p = buffer)
        {
            if (!WinUsb_ReadPipe(_winusb, BulkInAddress, p, (uint)buffer.Length, out uint read, IntPtr.Zero))
                throw Error("read from the scope");
            return (int)read;
        }
    }

    public int ControlIn(byte requestType, byte request, ushort value, ushort index, Span<byte> buffer, int timeoutMs)
    {
        var setup = new WinUsbSetupPacket
        {
            RequestType = requestType,
            Request = request,
            Value = value,
            Index = index,
            Length = (ushort)buffer.Length,
        };
        SetTimeout(0, timeoutMs);
        fixed (byte* p = buffer)
        {
            if (!WinUsb_ControlTransfer(_winusb, setup, p, (uint)buffer.Length, out uint read, IntPtr.Zero))
                throw Error("send a control request to the scope");
            return (int)read;
        }
    }

    public void ResetBulk()
    {
        foreach (byte pipe in new[] { BulkInAddress, _bulkOut })
        {
            WinUsb_AbortPipe(_winusb, pipe);
            WinUsb_ResetPipe(_winusb, pipe); // clears a stall on the device's endpoint too
            WinUsb_FlushPipe(_winusb, pipe);
        }
    }

    private void SetTimeout(byte pipe, int timeoutMs)
    {
        uint value = (uint)Math.Max(1, timeoutMs);
        WinUsb_SetPipePolicy(_winusb, pipe, PipeTransferTimeout, sizeof(uint), ref value);
    }

    private static Exception Error(string what)
    {
        int error = Marshal.GetLastPInvokeError();
        return error switch
        {
            ErrorSemTimeout => new TimeoutException("The scope didn't reply in time."),
            // ERROR_GEN_FAILURE is a stalled endpoint, which clearing fixes: not here.
            ErrorDeviceNotConnected or ErrorBadCommand or ErrorNoSuchDevice
                => new ScopeGoneException($"Can't {what}: it was unplugged or switched off."),
            _ => new ScopeLinkException($"Can't {what}: {new Win32Exception(error).Message}"),
        };
    }

    public void Dispose()
    {
        if (_winusb != IntPtr.Zero)
        {
            WinUsb_Free(_winusb);
            _winusb = IntPtr.Zero;
        }
        _device.Dispose();
    }

    // Win32 and WinUSB.
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;
    private const uint FileAttributeNormal = 0x80, FileFlagOverlapped = 0x40000000;
    private const uint PipeTransferTimeout = 0x03;
    private const int PipeTypeBulk = 2;
    private const int ErrorAccessDenied = 5, ErrorBadCommand = 22, ErrorSemTimeout = 121;
    private const int ErrorDeviceNotConnected = 1167, ErrorNoSuchDevice = 433;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct UsbInterfaceDescriptor
    {
        public byte Length, DescriptorType, InterfaceNumber, AlternateSetting, NumEndpoints;
        public byte InterfaceClass, InterfaceSubClass, InterfaceProtocol, Interface;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinUsbPipeInformation
    {
        public int PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WinUsbSetupPacket
    {
        public byte RequestType, Request;
        public ushort Value, Index, Length;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle device, out IntPtr winusb);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(IntPtr winusb);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryInterfaceSettings(IntPtr winusb, byte alternate, out UsbInterfaceDescriptor descriptor);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryPipe(IntPtr winusb, byte alternate, byte index, out WinUsbPipeInformation pipe);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr winusb, byte pipe, uint policy, uint length, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(IntPtr winusb, byte pipe, byte* buffer, uint length, out uint written, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(IntPtr winusb, byte pipe, byte* buffer, uint length, out uint read, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ControlTransfer(IntPtr winusb, WinUsbSetupPacket setup, byte* buffer, uint length, out uint read, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_AbortPipe(IntPtr winusb, byte pipe);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ResetPipe(IntPtr winusb, byte pipe);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_FlushPipe(IntPtr winusb, byte pipe);
}
