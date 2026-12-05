using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using TritonScope.Core.Scpi;
using TritonScope.Core.Transport;
using Xunit;

namespace TritonScope.Core.Tests;

public class ScpiSessionTests
{
    private static readonly ScpiTiming Fast = new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromSeconds(1));

    private static ScpiSession Session(FakeUsbTmcDevice device, ScpiTiming? timing = null) =>
        new(new UsbTmcLink(device, "test"), timing ?? Fast);

    [Fact]
    public void Commands_end_with_a_newline()
    {
        var device = new FakeUsbTmcDevice(_ => (string?)null);
        using var session = Session(device);

        session.Send(":KEY:RUN");

        Assert.Equal(":KEY:RUN\n", device.Commands.Single());
    }

    [Fact]
    public void Text_replies_are_trimmed_and_numbers_parsed()
    {
        var device = new FakeUsbTmcDevice(c => c switch
        {
            ":TRIG:STAT?" => "STOP",
            ":CHAN1:SCAL?" => "1.000e-03",
            _ => null,
        });
        using var session = Session(device);

        Assert.Equal("STOP", session.Query(":TRIG:STAT?"));
        Assert.Equal(0.001, session.QueryNumber(":CHAN1:SCAL?"));
    }

    [Fact]
    public void A_reply_that_isnt_a_number_says_so()
    {
        var device = new FakeUsbTmcDevice(_ => "ON");
        using var session = Session(device);

        var e = Assert.Throws<ScopeLinkException>(() => session.QueryNumber(":CHAN1:SCAL?"));
        Assert.Contains("\"ON\"", e.Message);
    }

    [Fact]
    public void Block_replies_lose_their_header()
    {
        var points = Enumerable.Range(0, 600).Select(i => (byte)(25 + i % 200)).ToArray();
        var device = new FakeUsbTmcDevice(_ => Encoding.ASCII.GetBytes("#9000000600").Concat(points).ToArray());
        using var session = Session(device);

        Assert.Equal(points, session.QueryBlock(":WAV:DATA? CHAN1"));
    }

    [Fact]
    public void The_pause_after_a_command_holds_back_the_next_one()
    {
        var device = new FakeUsbTmcDevice(c => c == ":TRIG:STAT?" ? "RUN" : null);
        using var session = Session(device, Fast with { AfterCommand = TimeSpan.FromMilliseconds(60) });

        var clock = Stopwatch.StartNew();
        session.Send(":KEY:RUN");
        session.Send(":KEY:RUN");
        session.Query(":TRIG:STAT?");

        Assert.True(clock.ElapsedMilliseconds >= 115, $"took {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Queries_follow_each_other_with_their_own_pause()
    {
        var device = new FakeUsbTmcDevice(c => c == ":TRIG:STAT?" ? "RUN" : null);
        using var session = Session(device, Fast with { AfterCommand = TimeSpan.FromSeconds(5) });

        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 5; i++)
            session.Query(":TRIG:STAT?");

        Assert.True(clock.ElapsedMilliseconds < 1000, $"took {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void After_a_timeout_the_link_is_cleared_and_the_next_query_works()
    {
        var device = new FakeUsbTmcDevice(c => c == "*IDN?" ? "RIGOL" : null);
        using var session = Session(device, Fast with { Timeout = TimeSpan.FromMilliseconds(100) });

        Assert.Throws<TimeoutException>(() => session.Query(":BAD?"));
        Assert.Equal(1, device.Clears);
        Assert.Equal("RIGOL", session.Query("*IDN?"));
    }

    [Fact]
    public void Disposing_the_session_closes_the_link()
    {
        var device = new FakeUsbTmcDevice(_ => (string?)null);
        Session(device).Dispose();
        Assert.True(device.Disposed);
    }
}

public class BlockDataTests
{
    private static byte[] B(string s) => Encoding.ASCII.GetBytes(s);

    [Theory]
    [InlineData("#15abcde", "abcde")]
    [InlineData("#203xyz", "xyz")]
    [InlineData("#203xyzEXTRA", "xyz")]
    [InlineData("#205ab", "ab")]        // shorter than it says: what there is
    [InlineData("abc", "abc")]          // not a block
    [InlineData("#Xabc", "#Xabc")]
    [InlineData("#9123", "#9123")]      // header cut short
    public void Strip(string reply, string data)
    {
        Assert.Equal(B(data), BlockData.Strip(B(reply)));
    }
}

public class Ds1000eTests
{
    [Fact]
    public void Bytes_convert_to_volts_around_the_centre_line()
    {
        // 1 V/div, offset +0.5 V: the centre byte reads -0.5 V; 25 counts up (smaller byte) is one division higher.
        double[] v = Ds1000e.ToVolts(new byte[] { 125, 100, 150, 25, 225 }, 1.0, 0.5);

        Assert.Equal(new[] { -0.5, 0.5, -1.5, 3.5, -4.5 }, v.Select(x => Math.Round(x, 9)));
    }

    [Fact]
    public void The_conversion_matches_the_bench_scripts()
    {
        // scope_wave.ps1: (240 - b) * (scale / 25) - (offset + scale * 4.6)
        const double scale = 10, offset = -30;
        for (int b = 0; b < 256; b++)
        {
            double expected = (240 - b) * (scale / 25) - (offset + scale * 4.6);
            Assert.Equal(expected, Ds1000e.ToVolts(new[] { (byte)b }, scale, offset)[0], 9);
        }
    }
}
