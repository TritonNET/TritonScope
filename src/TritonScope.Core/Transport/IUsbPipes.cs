using System;

namespace TritonScope.Core.Transport;

/// <summary>The raw USB endpoints of the scope's USBTMC interface. Each platform provides them (WinUSB on Windows,
/// UsbManager on Android); <see cref="UsbTmcLink"/> speaks the protocol over them.</summary>
public interface IUsbPipes : IDisposable
{
    /// <summary>The USBTMC interface's number, for class requests.</summary>
    int InterfaceNumber { get; }

    /// <summary>The bulk-IN endpoint's address (0x80 and up), for requests to the endpoint.</summary>
    byte BulkInAddress { get; }

    /// <summary>The bulk-IN endpoint's packet size. Reads ask for whole packets.</summary>
    int BulkInPacketSize { get; }

    /// <summary>Writes the whole buffer to the bulk-OUT endpoint as one transfer.</summary>
    void BulkWrite(ReadOnlySpan<byte> data, int timeoutMs);

    /// <summary>One bulk-IN read. Returns when the buffer is full or the device ends its transfer with a short packet;
    /// 0 for a zero-length packet. Throws <see cref="TimeoutException"/> if nothing comes in time.</summary>
    int BulkRead(Span<byte> buffer, int timeoutMs);

    /// <summary>A control request with a data stage from the device (USBTMC class requests). Returns the bytes read.</summary>
    int ControlIn(byte requestType, byte request, ushort value, ushort index, Span<byte> buffer, int timeoutMs);

    /// <summary>Drops whatever is pending on both bulk endpoints and clears a stall on them.</summary>
    void ResetBulk();
}
