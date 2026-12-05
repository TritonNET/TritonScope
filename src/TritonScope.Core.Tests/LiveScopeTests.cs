using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using TritonScope.Core.Live;
using TritonScope.Core.Scpi;
using TritonScope.Core.Transport;
using Xunit;

namespace TritonScope.Core.Tests;

public class LiveScopeTests
{
    private static readonly ScpiTiming Fast = new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(200));

    private static readonly string[] Readings = [":CHAN1:SCAL?", ":CHAN1:OFFS?", ":TIM:SCAL?", ":TRIG:EDGE:LEV?", ":MEAS:FREQ? CHAN1"];

    private static readonly byte[] Points = Enumerable.Range(0, 600).Select(i => (byte)(100 + i % 50)).ToArray();

    private static byte[] A(string s) => Encoding.ASCII.GetBytes(s);

    /// <summary>A scope that answers everything the live view asks.</summary>
    private static FakeUsbTmcDevice Scope() => new(c => c switch
    {
        ":TRIG:STAT?" => A("T'D"),
        ":WAV:DATA? CHAN1" or ":WAV:DATA? CHAN2" => A("#800000600").Concat(Points).ToArray(),
        ":CHAN1:SCAL?" => A("1.000e+00"),
        ":CHAN1:OFFS?" => A("0.000e+00"),
        ":TIM:SCAL?" => A("2.000e-04"),
        ":TRIG:EDGE:LEV?" => A("1.500e+00"),
        ":MEAS:FREQ? CHAN1" => A("1.000e+03"),
        _ => null,
    });

    private static LiveScope Live(FakeUsbTmcDevice device) =>
        new(new ScpiSession(new UsbTmcLink(device, "test"), Fast), Readings) { FrameInterval = TimeSpan.FromMilliseconds(1) };

    /// <summary>Runs the live view until it has made <paramref name="count"/> frames, then stops it.</summary>
    private static List<LiveFrame> Frames(LiveScope live, int count)
    {
        var frames = new List<LiveFrame>();
        using var enough = new ManualResetEventSlim();
        live.Frame += frame =>
        {
            lock (frames)
            {
                frames.Add(frame);
                if (frames.Count >= count)
                    enough.Set();
            }
        };
        live.Start();
        bool done = enough.Wait(TimeSpan.FromSeconds(5));
        live.Stop();
        Assert.True(done, "the live view made too few frames");
        lock (frames)
            return frames.Take(count).ToList();
    }

    private static string[] Queries(LiveFrame frame) => frame.Readings.Select(r => r.Key).ToArray();

    [Fact]
    public void A_setting_changed_twice_goes_out_once_with_its_newest_value()
    {
        var device = Scope();
        var live = Live(device);

        live.Set(":CHAN1:SCAL", ":CHAN1:SCAL 0.5");
        live.Set(":CHAN1:SCAL", ":CHAN1:SCAL 2");
        Assert.Equal([":CHAN1:SCAL 2"], live.Pending);
        Frames(live, 1);

        Assert.Contains(":CHAN1:SCAL 2\n", device.Commands);
        Assert.DoesNotContain(":CHAN1:SCAL 0.5\n", device.Commands);
    }

    [Fact]
    public void Actions_are_never_merged()
    {
        var live = Live(Scope());

        live.Send(":FORC", LiveScope.StatusGroup);
        live.Send(":FORC", LiveScope.StatusGroup);

        Assert.Equal([":FORC", ":FORC"], live.Pending);
        live.Dispose();
    }

    [Fact]
    public void The_first_frame_reads_every_setting_then_a_few_at_a_time()
    {
        var live = Live(Scope());
        live.ReadingsPerFrame = 2;

        var frames = Frames(live, 4);

        Assert.Equal(Readings, Queries(frames[0]));
        Assert.Equal(Readings[0..2], Queries(frames[1]));
        Assert.Equal(Readings[2..4], Queries(frames[2]));
        Assert.Equal([Readings[4], Readings[0]], Queries(frames[3]));
    }

    [Fact]
    public void A_frame_has_the_status_and_the_waveforms_asked_for()
    {
        var live = Live(Scope());
        live.FetchCh2 = false;

        var frame = Frames(live, 1)[0];

        Assert.Equal("T'D", frame.Status);
        Assert.Equal(Points, frame.Ch1);
        Assert.Null(frame.Ch2);
        Assert.Contains(new KeyValuePair<string, string>(":TIM:SCAL?", "2.000e-04"), frame.Readings);
    }

    [Fact]
    public void Readings_of_a_changed_group_are_dropped_while_it_settles()
    {
        var live = Live(Scope());

        live.Set(":CHAN1:SCAL", ":CHAN1:SCAL 2");
        var frame = Frames(live, 1)[0];

        // The scope may still report the old CH1 settings; the rest are read as usual.
        Assert.Equal([":TIM:SCAL?", ":TRIG:EDGE:LEV?", ":MEAS:FREQ? CHAN1"], Queries(frame));
        Assert.Equal("T'D", frame.Status);
    }

    [Fact]
    public void Once_settled_the_group_is_read_again()
    {
        var live = Live(Scope());
        live.Settle = TimeSpan.Zero;

        live.Set(":CHAN1:SCAL", ":CHAN1:SCAL 2");
        var frame = Frames(live, 1)[0];

        Assert.Equal(Readings, Queries(frame));
    }

    [Fact]
    public void Run_and_stop_hide_the_status_while_it_settles()
    {
        var live = Live(Scope());

        live.Send(":STOP", LiveScope.StatusGroup);
        var frame = Frames(live, 1)[0];

        Assert.Null(frame.Status);
        Assert.Equal(Readings, Queries(frame));
    }

    [Fact]
    public void After_auto_nothing_is_asked_while_the_scope_is_busy_then_everything_is_read()
    {
        var device = Scope();
        var live = Live(device);
        live.ReadingsPerFrame = 1;

        live.Send(":AUTO", TimeSpan.FromMilliseconds(300), LiveScope.AllGroups);
        var clock = Stopwatch.StartNew();
        var frame = Frames(live, 1)[0];

        Assert.True(clock.ElapsedMilliseconds >= 300, $"first frame after {clock.ElapsedMilliseconds} ms");
        Assert.Equal(":AUTO\n", device.Commands[0]);
        Assert.Equal(Readings, Queries(frame));
        Assert.NotNull(frame.Status);
    }

    [Fact]
    public void Stopping_gives_the_scope_its_keys_back_and_closes_the_link()
    {
        var device = Scope();
        var live = Live(device);

        Frames(live, 1);

        Assert.Equal(":KEY:FORC\n", device.Commands[^1]);
        Assert.True(device.Disposed);
    }

    [Fact]
    public void Three_failures_in_a_row_stop_it_and_say_why()
    {
        var device = new FakeUsbTmcDevice(_ => (string?)null); // answers nothing
        var live = Live(device);
        Exception? failure = null;
        using var failed = new ManualResetEventSlim();
        live.Failed += e =>
        {
            failure = e;
            failed.Set();
        };

        live.Start();

        Assert.True(failed.Wait(TimeSpan.FromSeconds(5)), "the live view didn't give up");
        Assert.IsType<TimeoutException>(failure);
        Assert.Equal(3, device.Clears);
        Assert.True(device.Disposed);
        live.Stop();
    }

    [Theory]
    [InlineData(":CHAN1:SCAL", ":CHAN1")]
    [InlineData(":CHAN2:OFFS?", ":CHAN2")]
    [InlineData(":MEAS:FREQ? CHAN1", ":MEAS")]
    [InlineData(":TRIG:EDGE:LEV", ":TRIG")]
    [InlineData(":TIM:SCAL?", ":TIM")]
    [InlineData(":RUN", ":RUN")]
    public void Settle_groups_are_the_first_part(string keyOrQuery, string group)
    {
        Assert.Equal(group, LiveScope.GroupOf(keyOrQuery));
    }
}
