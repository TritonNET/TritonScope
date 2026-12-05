using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;

namespace TritonScope.Core.Transport;

/// <summary>
/// The USBTMC protocol (USB Test and Measurement Class 1.0) over a device's raw bulk endpoints, for platforms with no
/// USBTMC driver of their own (WinUSB on Windows, Android).
/// </summary>
/// <remarks>
/// <para>A command goes out as one DEV_DEP_MSG_OUT transfer: a 12-byte header, the message, and zeros up to a multiple of
/// 4 bytes. A reply is fetched by sending REQUEST_DEV_DEP_MSG_IN, after which the device sends a DEV_DEP_MSG_IN transfer:
/// a 12-byte header holding the data's length and an end-of-message bit, then the data.</para>
/// <para>The DS1000E sends even a long reply (a 1M-point waveform) as one transfer with one header, so the transfer is
/// read in as many bulk reads as it takes. A reply ends with the transfer whose end-of-message bit is set (NI-VISA reads
/// this scope the same way).</para>
/// </remarks>
public sealed class UsbTmcLink : IScopeLink
{
    internal const int HeaderSize = 12;
    internal const byte DevDepMsgOut = 1;
    internal const byte RequestDevDepMsgIn = 2;
    internal const byte DevDepMsgIn = 2;
    private const byte EndOfMessage = 0x01;

    // Class requests (USBTMC table 15) and their status codes (table 16).
    private const byte InitiateClear = 5;
    private const byte CheckClearStatus = 6;
    private const byte StatusSuccess = 0x01;
    private const byte StatusPending = 0x02;
    private const byte ClassToInterfaceIn = 0xA1;

    /// <summary>The longest bulk read; long replies take several.</summary>
    private const int ChunkSize = 64 * 1024;

    private readonly IUsbPipes _usb;
    private byte _tag;

    public UsbTmcLink(IUsbPipes usb, string description)
    {
        _usb = usb;
        Description = description;
    }

    public string Description { get; }

    /// <summary>The longest reply accepted. The longest the DS1000E sends is a 1M-point waveform with its header.</summary>
    public int MaxReplyBytes { get; init; } = 2 * 1024 * 1024;

    public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(2);

    public void Write(ReadOnlySpan<byte> message)
    {
        var transfer = new byte[Align4(HeaderSize + message.Length)];
        WriteHeader(transfer, DevDepMsgOut, NextTag(), (uint)message.Length, EndOfMessage);
        message.CopyTo(transfer.AsSpan(HeaderSize));
        _usb.BulkWrite(transfer, Milliseconds(WriteTimeout));
    }

    public byte[] Read(TimeSpan timeout)
    {
        var deadline = Stopwatch.StartNew();
        using var reply = new MemoryStream();
        while (true)
        {
            int allowed = MaxReplyBytes - (int)reply.Length;
            if (allowed <= 0)
                throw new ScopeLinkException($"The scope's reply is longer than {MaxReplyBytes} bytes.");
            byte tag = NextTag();
            var request = new byte[HeaderSize];
            WriteHeader(request, RequestDevDepMsgIn, tag, (uint)allowed, 0);
            _usb.BulkWrite(request, Milliseconds(WriteTimeout));

            if (ReadTransfer(tag, allowed, reply, timeout - deadline.Elapsed))
                return reply.ToArray();
        }
    }

    /// <summary>Reads one DEV_DEP_MSG_IN transfer into <paramref name="reply"/>. Returns its end-of-message bit.</summary>
    private bool ReadTransfer(byte tag, int allowed, MemoryStream reply, TimeSpan timeout)
    {
        int packet = Math.Max(HeaderSize, _usb.BulkInPacketSize);
        var buffer = new byte[RoundUp(Math.Min(ChunkSize, Align4(HeaderSize + allowed)), packet)];
        // First just the packet with the header; then exactly the rest of the transfer, so a transfer that fills its
        // last packet completes even if the device sends no zero-length packet after it. A zero-length packet left
        // over from the last transfer comes first: skip it.
        int got = 0;
        bool full = false;
        for (int i = 0; i < 4 && got == 0; i++)
            got = ReadSome(buffer, packet, timeout, out full);
        if (got < HeaderSize)
            throw new ScopeLinkException($"The scope's reply began with {got} bytes, too short for a USBTMC header.");
        if (buffer[0] != DevDepMsgIn || buffer[1] != tag || buffer[2] != (byte)~tag)
            throw new ScopeLinkException(
                $"The scope's reply is out of step (message {buffer[0]}, tag {buffer[1]}, expected tag {tag}).");
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4));
        bool endOfMessage = (buffer[8] & EndOfMessage) != 0;
        if (length > allowed)
            throw new ScopeLinkException($"The scope sent {length} bytes after being allowed {allowed}.");

        int wanted = HeaderSize + length;
        reply.Write(buffer, HeaderSize, Math.Min(got, wanted) - HeaderSize);
        int total = got;
        // The rest of a long transfer has no headers. A short packet ends the transfer early.
        while (full && total < wanted)
        {
            int ask = RoundUp(Math.Min(ChunkSize, Align4(wanted) - total), packet);
            got = ReadSome(buffer, ask, timeout, out full);
            reply.Write(buffer, 0, Math.Max(0, Math.Min(got, wanted - total)));
            total += got;
        }
        if (total < wanted)
            throw new ScopeLinkException($"The scope's reply stopped after {total - HeaderSize} of {length} bytes.");
        return endOfMessage;
    }

    private int ReadSome(byte[] buffer, int count, TimeSpan timeout, out bool full)
    {
        int ms = Milliseconds(timeout);
        if (ms <= 0)
            throw new TimeoutException("The scope didn't reply in time.");
        int got = _usb.BulkRead(buffer.AsSpan(0, count), ms);
        full = got == count;
        return got;
    }

    public void Clear()
    {
        try
        {
            // INITIATE_CLEAR, then CHECK_CLEAR_STATUS until it's done, emptying the bulk-IN pipe if the device asks.
            Span<byte> status = stackalloc byte[2];
            _usb.ControlIn(ClassToInterfaceIn, InitiateClear, 0, (ushort)_usb.InterfaceNumber, status[..1], 1000);
            if (status[0] == StatusSuccess)
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 2000)
                {
                    _usb.ControlIn(ClassToInterfaceIn, CheckClearStatus, 0, (ushort)_usb.InterfaceNumber, status, 1000);
                    if (status[0] != StatusPending)
                        break;
                    if ((status[1] & 0x01) != 0)
                        Drain(50);
                    else
                        System.Threading.Thread.Sleep(10);
                }
            }
        }
        catch (Exception e) when (e is ScopeLinkException or TimeoutException or IOException)
        {
            // Not every device takes the class requests; resetting the pipes below still recovers most.
        }
        _usb.ResetBulk();
        Drain(50);
    }

    /// <summary>Reads and drops whatever the device still has to send.</summary>
    private void Drain(int timeoutMs)
    {
        var buffer = new byte[RoundUp(ChunkSize, Math.Max(1, _usb.BulkInPacketSize))];
        try
        {
            for (int i = 0; i < 64 && _usb.BulkRead(buffer, timeoutMs) > 0; i++) { }
        }
        catch (Exception e) when (e is ScopeLinkException or TimeoutException or IOException) { }
    }

    public void Dispose() => _usb.Dispose();

    /// <summary>Tags run 1 to 255; 0 isn't allowed.</summary>
    private byte NextTag()
    {
        _tag = (byte)(_tag == 255 ? 1 : _tag + 1);
        return _tag;
    }

    internal static void WriteHeader(Span<byte> header, byte messageId, byte tag, uint transferSize, byte attributes)
    {
        header[..HeaderSize].Clear();
        header[0] = messageId;
        header[1] = tag;
        header[2] = (byte)~tag;
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], transferSize);
        header[8] = attributes;
    }

    internal static int Align4(int n) => (n + 3) & ~3;

    private static int RoundUp(int n, int multiple) => (n + multiple - 1) / multiple * multiple;

    private static int Milliseconds(TimeSpan t) => (int)Math.Clamp(t.TotalMilliseconds, 0, int.MaxValue);
}
