using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using TritonScope.Core.Transport;

namespace TritonScope.Core.Tests;

/// <summary>
/// A USBTMC device on simulated bulk pipes, down to packets: a bulk read ends when its buffer is full or the device's
/// transfer ends with a short packet, as on a real bus.
/// </summary>
internal sealed class FakeUsbTmcDevice : IUsbPipes
{
    private readonly Func<string, byte[]?> _respond;
    private readonly Queue<byte[]> _transfers = new();
    private byte[]? _current;
    private int _position;
    private bool _zeroLengthPacketPending;
    private byte[]? _reply;
    private int _replyPosition;

    public FakeUsbTmcDevice(Func<string, byte[]?> respond) => _respond = respond;

    public FakeUsbTmcDevice(Func<string, string?> respond)
        : this(command => respond(command) is { } text ? Encoding.ASCII.GetBytes(text) : null) { }

    public int PacketSize { get; init; } = 64;

    /// <summary>Whether the device sets the end-of-message bit on a reply's last transfer.</summary>
    public bool SetsEndOfMessage { get; init; } = true;

    /// <summary>The most data the device puts in one transfer, whatever it is allowed.</summary>
    public int TransferLimit { get; init; } = int.MaxValue;

    /// <summary>Whether the device ends a transfer that fills its last packet with a zero-length packet.</summary>
    public bool SendsZeroLengthPacket { get; init; } = true;

    /// <summary>A tag to reply with instead of the request's.</summary>
    public byte? WrongTag { get; set; }

    public List<string> Commands { get; } = new();
    public List<byte[]> OutTransfers { get; } = new();
    public int Clears { get; private set; }
    public int BulkResets { get; private set; }
    public bool Disposed { get; private set; }

    public int InterfaceNumber => 0;
    public byte BulkInAddress => 0x82;
    public int BulkInPacketSize => PacketSize;

    public void BulkWrite(ReadOnlySpan<byte> data, int timeoutMs)
    {
        OutTransfers.Add(data.ToArray());
        if (data.Length < 12 || data[2] != (byte)~data[1] || data[1] == 0)
            throw new InvalidOperationException("Bad USBTMC header.");
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        switch (data[0])
        {
            case 1:
                if (data.Length % 4 != 0 || data.Length != ((12 + (int)size + 3) & ~3))
                    throw new InvalidOperationException("DEV_DEP_MSG_OUT isn't padded to a multiple of 4.");
                string command = Encoding.ASCII.GetString(data.Slice(12, (int)size));
                Commands.Add(command);
                _reply = _respond(command.TrimEnd('\n'));
                _replyPosition = 0;
                break;
            case 2:
                if (_reply is null)
                    return; // nothing to say: the read times out
                int count = (int)Math.Min(Math.Min(size, (uint)TransferLimit), (uint)(_reply.Length - _replyPosition));
                bool last = _replyPosition + count == _reply.Length;
                var transfer = new byte[(12 + count + 3) & ~3];
                transfer[0] = 2;
                transfer[1] = WrongTag ?? data[1];
                transfer[2] = (byte)~transfer[1];
                BinaryPrimitives.WriteUInt32LittleEndian(transfer.AsSpan(4), (uint)count);
                transfer[8] = (byte)(last && SetsEndOfMessage ? 1 : 0);
                Array.Copy(_reply, _replyPosition, transfer, 12, count);
                _replyPosition += count;
                if (last)
                    _reply = null;
                _transfers.Enqueue(transfer);
                break;
            default:
                throw new InvalidOperationException($"Unexpected message {data[0]}.");
        }
    }

    public int BulkRead(Span<byte> buffer, int timeoutMs)
    {
        if (buffer.Length % PacketSize != 0)
            throw new InvalidOperationException("Reads must ask for whole packets.");
        if (_zeroLengthPacketPending)
        {
            _zeroLengthPacketPending = false;
            return 0;
        }
        if (_current is null)
        {
            if (!_transfers.TryDequeue(out _current))
                throw new TimeoutException("Nothing to read.");
            _position = 0;
        }
        int remaining = _current.Length - _position;
        int count = Math.Min(buffer.Length, remaining);
        bool endsTransfer = count == remaining;
        if (endsTransfer && remaining % PacketSize == 0 && buffer.Length > remaining && !SendsZeroLengthPacket)
            throw new TimeoutException("The host waits for more: the transfer filled its last packet and no ZLP came.");
        _current.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        if (endsTransfer)
        {
            // A ZLP that the read's own buffer didn't need waits for the next read.
            if (remaining % PacketSize == 0 && SendsZeroLengthPacket && buffer.Length == remaining)
                _zeroLengthPacketPending = true;
            _current = null;
        }
        return count;
    }

    public int ControlIn(byte requestType, byte request, ushort value, ushort index, Span<byte> buffer, int timeoutMs)
    {
        if (requestType != 0xA1)
            throw new InvalidOperationException("Unexpected request type.");
        if (request == 5)
        {
            Clears++;
            _reply = null;
            _transfers.Clear();
            _current = null;
        }
        buffer.Clear();
        buffer[0] = 1; // STATUS_SUCCESS
        return buffer.Length;
    }

    public void ResetBulk() => BulkResets++;

    public void Dispose() => Disposed = true;
}
