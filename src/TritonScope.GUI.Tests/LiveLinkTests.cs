using System;
using System.Collections.Generic;
using System.Linq;
using TritonScope.Core.Live;
using TritonScope.Core.Scpi;
using TritonScope.Core.Transport;
using TritonScope.GUI.ViewModels;
using Xunit;

namespace TritonScope.GUI.Tests;

/// <summary>The panel's settings to scope commands, and the scope's replies back onto the panel. The live loop isn't
/// started: commands stay queued where the tests can see them.</summary>
public class LiveLinkTests
{
    private sealed class NoScope : IScopeLink
    {
        public string Description => "test";
        public void Write(ReadOnlySpan<byte> message) { }
        public byte[] Read(TimeSpan timeout) => throw new TimeoutException();
        public void Clear() { }
        public void Dispose() { }
    }

    private static void WithLink(Action<VmScope, LiveLink> test) => Ui.Run(() =>
    {
        var vm = new VmScope { IsLive = true };
        var link = new LiveLink(vm, new ScpiSession(new NoScope()));
        test(vm, link);
    });

    private static LiveFrame Frame(params (string Query, string Reply)[] readings) =>
        new(null, null, null, readings.Select(r => KeyValuePair.Create(r.Query, r.Reply)).ToList());

    // ---------------------------------------------------------------- scope -> panel

    [Fact]
    public void Scale_and_offset_with_a_10x_probe_land_on_the_coarse_step() => WithLink((vm, link) =>
    {
        link.Apply(Frame(
            (":CHAN1:PROB?", "10"),
            (":CHAN1:VERN?", "Coarse"),
            (":CHAN1:SCAL?", "1.000e+01"),
            (":CHAN1:OFFS?", "1.000e+01")));

        Assert.Equal(10, vm.Ch1.Probe);
        Assert.False(vm.Ch1.Fine);
        Assert.Equal(1.0, VmChannel.VoltsPerDiv[vm.Ch1.ScaleIndex]);
        Assert.Equal(10.0, vm.Ch1.Scale, 9);
        Assert.Equal(1.0, vm.Ch1.PositionDiv, 9);
        Assert.Empty(link.Pending);
    });

    [Fact]
    public void A_fine_scale_keeps_its_exact_value() => WithLink((vm, link) =>
    {
        link.Apply(Frame((":CHAN2:PROB?", "1"), (":CHAN2:VERN?", "Fine"), (":CHAN2:SCAL?", "3.700e-01")));

        Assert.True(vm.Ch2.Fine);
        Assert.Equal(0.37, vm.Ch2.Scale, 9);
        Assert.Equal(0.2, VmChannel.VoltsPerDiv[vm.Ch2.ScaleIndex]);
        Assert.Empty(link.Pending);
    });

    [Fact]
    public void The_other_settings_come_onto_the_panel_without_being_sent_back() => WithLink((vm, link) =>
    {
        link.Apply(Frame(
            (":CHAN1:DISP?", "0"),
            (":CHAN2:COUP?", "AC"),
            (":CHAN2:BWL?", "ON"),
            (":CHAN2:INV?", "ON"),
            (":CHAN2:FILT?", "ON"),
            (":TIM:SCAL?", "1.000e-03"),
            (":TIM:OFFS?", "-2.000e-04"),
            (":TIM:MODE?", "DELAYED"),
            (":TRIG:EDGE:SOUR?", "CH2"),
            (":TRIG:EDGE:SLOP?", "NEGATIVE"),
            (":TRIG:EDGE:LEV?", "1.200e+01"),
            (":TRIG:EDGE:SWE?", "SINGLE"),
            (":TRIG:EDGE:COUP?", "HF"),
            (":ACQ:TYPE?", "PEAKDETECT"),
            (":ACQ:MODE?", "EQUAL_TIME"),
            (":ACQ:MEMD?", "LONG"),
            (":DISP:TYPE?", "DOTS"),
            (":DISP:GRID?", "HALF"),
            (":DISP:PERS?", "ON"),
            (":MATH:DISP?", "ON"),
            (":MATH:OPER?", "A*B")));

        Assert.False(vm.Ch1.IsOn);
        Assert.Equal(Coupling.AC, vm.Ch2.Coupling);
        Assert.True(vm.Ch2.BwLimit && vm.Ch2.Invert && vm.Ch2.DigitalFilter);
        Assert.Equal(1e-3, vm.TimePerDiv);
        Assert.Equal(-2e-4, vm.HorizontalOffset);
        Assert.True(vm.Delayed);
        Assert.Equal(TriggerSource.Ch2, vm.TriggerSource);
        Assert.Equal(TriggerSlope.Falling, vm.TriggerSlope);
        Assert.Equal(12.0, vm.TriggerLevel);
        Assert.Equal(Sweep.Single, vm.Sweep);
        Assert.Equal("HF Reject", vm.TriggerCoupling);
        Assert.Equal("Peak Detect", vm.Acquisition);
        Assert.Equal("Equ-Time", vm.Sampling);
        Assert.Equal("Long Mem", vm.MemDepth);
        Assert.True(vm.Dots && vm.Persist);
        Assert.Equal(1, vm.GridMode);
        Assert.True(vm.MathChannel.IsOn);
        Assert.Equal("AxB", vm.MathOperation);
        Assert.Empty(link.Pending);
    });

    [Fact]
    public void Measurements_show_as_text_and_dashes_when_the_scope_cant_measure() => WithLink((vm, link) =>
    {
        link.Apply(Frame(
            (":MEAS:FREQ? CHAN1", "1.000e+03"),
            (":MEAS:VPP? CHAN1", "3.040e+00"),
            (":MEAS:VAV? CHAN1", "9.900e+37")));

        Assert.Equal(ScopeFormat.Hertz(1000), vm.Ch1.FrequencyText);
        Assert.Equal(ScopeFormat.Volts(3.04), vm.Ch1.PeakToPeakText);
        Assert.Equal("----", vm.Ch1.MeanText);
    });

    [Fact]
    public void A_stopped_scope_stops_the_panel() => WithLink((vm, link) =>
    {
        link.Apply(new LiveFrame("STOP", null, null, []));

        Assert.False(vm.Running);
        Assert.Empty(link.Pending);
    });

    [Fact]
    public void A_reading_of_a_setting_just_changed_on_the_panel_is_ignored() => WithLink((vm, link) =>
    {
        vm.Ch1.ScaleIndex = 5;

        // Read before the change went out: the old 1 V/div would undo it.
        link.Apply(Frame((":CHAN1:SCAL?", "1.000e+00"), (":TIM:SCAL?", "1.000e-03")));

        Assert.Equal(5, vm.Ch1.ScaleIndex);
        Assert.Equal(1e-3, vm.TimePerDiv);
    });

    // ---------------------------------------------------------------- panel -> scope

    [Fact]
    public void Panel_changes_go_out_as_exact_values() => WithLink((vm, link) =>
    {
        vm.Ch1.ProbeIndex = 2;                  // 10X
        vm.Ch1.ScaleIndex = 9;                  // 2 V/div at 1X
        vm.Ch2.PositionDiv = 2;                 // 2 div at 500 mV/div
        vm.Ch2.Coupling = Coupling.AC;
        vm.TimebaseIndex = 17;                  // 1 ms/div
        vm.HorizontalOffset = 1;
        vm.TriggerSource = TriggerSource.Ch2;
        vm.TriggerSlope = TriggerSlope.Falling;
        vm.TriggerLevel = 12;
        vm.Sweep = Sweep.Single;
        vm.Running = false;

        Assert.Equal(
        [
            ":CHAN1:PROB 10",
            ":CHAN1:SCAL 20",
            ":CHAN2:OFFS 1",
            ":CHAN2:COUP AC",
            ":TIM:SCAL 0.001",
            ":TIM:OFFS 1",
            ":TRIG:EDGE:SOUR CHAN2",
            ":TRIG:EDGE:SLOP NEG",
            ":TRIG:EDGE:LEV 12",
            ":TRIG:EDGE:SWE SING",
            ":STOP",
        ], link.Pending);
    });

    [Fact]
    public void A_setting_stepped_several_times_goes_out_once() => WithLink((vm, link) =>
    {
        vm.Ch1.ScaleIndex = 7;
        vm.Ch1.ScaleIndex = 6;
        vm.Ch1.ScaleIndex = 5;

        Assert.Equal([":CHAN1:SCAL 0.1"], link.Pending);
    });

    [Fact]
    public void The_both_edges_slope_isnt_sent() => WithLink((vm, link) =>
    {
        vm.TriggerSlope = TriggerSlope.Both;

        Assert.Empty(link.Pending);
    });

    [Fact]
    public void Once_stopped_the_panel_sends_nothing() => WithLink((vm, link) =>
    {
        link.StopAsync().Wait();
        vm.Ch1.ScaleIndex = 5;

        Assert.Empty(link.Pending);
    });
}
