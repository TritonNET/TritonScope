using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using TritonScope.Core.Transport;
using Xunit;

namespace TritonScope.Core.Tests;

public class UsbTmcLinkTests
{
    private const string Idn = "Rigol Technologies,DS1102E,DS1EB143106627,00.03.01";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    [Fact]
    public void A_command_goes_out_as_one_padded_transfer_with_end_of_message()
    {
        var device = new FakeUsbTmcDevice(_ => (string?)null);
        var link = new UsbTmcLink(device, "test");

        link.Write(Ascii(":KEY:RUN\n"));

        byte[] transfer = device.OutTransfers.Single();
        Assert.Equal(24, transfer.Length); // 12 + 9, padded to 24
        Assert.Equal(1, transfer[0]);
        Assert.Equal(1, transfer[1]);
        Assert.Equal(0xFE, transfer[2]);
        Assert.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(transfer.AsSpan(4)));
        Assert.Equal(1, transfer[8]);
        Assert.Equal(":KEY:RUN\n", Encoding.ASCII.GetString(transfer, 12, 9));
        Assert.All(transfer.Skip(21), b => Assert.Equal(0, b));
    }

    [Fact]
    public void A_short_reply_comes_back_whole()
    {
        var device = new FakeUsbTmcDevice(c => c == "*IDN?" ? Idn : null);
        var link = new UsbTmcLink(device, "test");

        link.Write(Ascii("*IDN?\n"));
        byte[] reply = link.Read(Timeout);

        Assert.Equal(Idn, Encoding.ASCII.GetString(reply));
    }

    [Fact]
    public void A_long_reply_in_one_transfer_is_read_in_several_reads()
    {
        // A RAW waveform from long memory: 1M points behind a block header, all in one transfer.
        var data = Ascii("#9001048576").Concat(Enumerable.Range(0, 1048576).Select(i => (byte)i)).ToArray();
        var device = new FakeUsbTmcDevice(_ => data);
        var link = new UsbTmcLink(device, "test");

        link.Write(Ascii(":WAV:DATA? CHAN1\n"));
        byte[] reply = link.Read(Timeout);

        Assert.Equal(data, reply);
        Assert.Equal(2, device.OutTransfers.Count); // the command and one request
    }

    [Fact]
    public void A_reply_split_over_transfers_is_joined_until_end_of_message()
    {
        var data = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();
        var device = new FakeUsbTmcDevice(_ => data) { TransferLimit = 300 };
        var link = new UsbTmcLink(device, "test") { MaxReplyBytes = 300 };

        link.Write(Ascii(":WAV:DATA?\n"));
        // Allowed 300 at a time, the device fills each transfer, so each needs another request.
        Assert.Throws<ScopeLinkException>(() => link.Read(Timeout)); // longer than MaxReplyBytes

        var device2 = new FakeUsbTmcDevice(_ => data) { TransferLimit = 300 };
        var link2 = new UsbTmcLink(device2, "test");
        link2.Write(Ascii(":WAV:DATA?\n"));
        Assert.Equal(data, link2.Read(Timeout));
    }

    [Fact]
    public void A_transfer_without_end_of_message_means_more_is_coming()
    {
        var device = new FakeUsbTmcDevice(c => c == "*IDN?" ? Idn : null) { SetsEndOfMessage = false };
        var link = new UsbTmcLink(device, "test");

        link.Write(Ascii("*IDN?\n"));

        // The link asks again, and the device has nothing more.
        Assert.Throws<TimeoutException>(() => link.Read(TimeSpan.FromMilliseconds(200)));
        Assert.Equal(3, device.OutTransfers.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_transfer_that_fills_its_last_packet_completes_with_or_without_a_zero_length_packet(bool zlp)
    {
        // 12 + 52 = 64 bytes and 12 + 1012 = 1024 bytes: whole packets.
        var short64 = Enumerable.Repeat((byte)'a', 52).ToArray();
        var long1024 = Enumerable.Repeat((byte)'b', 1012).ToArray();
        var device = new FakeUsbTmcDevice(c => c == "A?" ? short64 : long1024) { SendsZeroLengthPacket = zlp };
        var link = new UsbTmcLink(device, "test");

        link.Write(Ascii("A?\n"));
        Assert.Equal(short64, link.Read(Timeout));
        link.Write(Ascii("B?\n"));
        Assert.Equal(long1024, link.Read(Timeout));
        link.Write(Ascii("A?\n"));
        Assert.Equal(short64, link.Read(Timeout));
    }

    [Fact]
    public void A_reply_with_the_wrong_tag_is_out_of_step()
    {
        var device = new FakeUsbTmcDevice(_ => Idn) { WrongTag = 99 };
        var link = new UsbTmcLink(device, "test");

        link.Write(Ascii("*IDN?\n"));

        var e = Assert.Throws<ScopeLinkException>(() => link.Read(Timeout));
        Assert.Contains("out of step", e.Message);
    }

    [Fact]
    public void No_reply_times_out()
    {
        var device = new FakeUsbTmcDevice(_ => (string?)null);
        var link = new UsbTmcLink(device, "test");

        link.Write(Ascii(":KEY:RUN\n"));

        Assert.Throws<TimeoutException>(() => link.Read(Timeout));
    }

    [Fact]
    public void Clear_asks_the_device_to_clear_and_resets_the_pipes()
    {
        var device = new FakeUsbTmcDevice(_ => Idn);
        var link = new UsbTmcLink(device, "test");

        link.Clear();

        Assert.Equal(1, device.Clears);
        Assert.Equal(1, device.BulkResets);
    }

    [Fact]
    public void Tags_run_from_1_to_255_and_skip_0()
    {
        var device = new FakeUsbTmcDevice(_ => (string?)null);
        var link = new UsbTmcLink(device, "test");

        for (int i = 0; i < 300; i++)
            link.Write(Ascii("X\n"));

        var tags = device.OutTransfers.Select(t => t[1]).ToArray();
        Assert.DoesNotContain((byte)0, tags);
        Assert.Equal(255, tags[254]);
        Assert.Equal(1, tags[255]);
    }
}
