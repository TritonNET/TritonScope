using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Threading;
using TritonScope.Core.Live;
using TritonScope.Core.Scpi;

namespace TritonScope.GUI.ViewModels;

/// <summary>
/// Ties the panel to a real scope. Every change to a setting on the panel goes to the scope as the command that sets
/// it to that value; the settings, waveforms and measurements the scope reports come back onto the panel.
/// </summary>
/// <remarks>Lives on the UI thread; the scope is talked to from <see cref="LiveScope"/>'s worker.</remarks>
internal sealed class LiveLink
{
    /// <summary>What is read from the scope, a few each frame: every one about twice a second.</summary>
    internal static readonly string[] Readings =
    [
        ":CHAN1:DISP?", ":CHAN1:PROB?", ":CHAN1:VERN?", ":CHAN1:SCAL?", ":CHAN1:OFFS?",
        ":CHAN1:COUP?", ":CHAN1:BWL?", ":CHAN1:INV?", ":CHAN1:FILT?",
        ":MEAS:FREQ? CHAN1", ":MEAS:VPP? CHAN1", ":MEAS:VAV? CHAN1",
        ":CHAN2:DISP?", ":CHAN2:PROB?", ":CHAN2:VERN?", ":CHAN2:SCAL?", ":CHAN2:OFFS?",
        ":CHAN2:COUP?", ":CHAN2:BWL?", ":CHAN2:INV?", ":CHAN2:FILT?",
        ":MEAS:FREQ? CHAN2", ":MEAS:VPP? CHAN2", ":MEAS:VAV? CHAN2",
        ":TIM:SCAL?", ":TIM:OFFS?", ":TIM:MODE?",
        ":TRIG:EDGE:SOUR?", ":TRIG:EDGE:SLOP?", ":TRIG:EDGE:LEV?", ":TRIG:EDGE:SWE?", ":TRIG:EDGE:COUP?",
        ":ACQ:TYPE?", ":ACQ:MODE?", ":ACQ:MEMD?",
        ":DISP:TYPE?", ":DISP:GRID?", ":DISP:PERS?",
        ":MATH:DISP?", ":MATH:OPER?",
    ];

    /// <summary>How long AUTO keeps the scope busy before its settings are read again.</summary>
    private static readonly TimeSpan AutoQuiet = TimeSpan.FromSeconds(3);

    private readonly VmScope _vm;
    private readonly LiveScope _live;
    /// <summary>When the user last changed each settle group, so that a frame read before the change can't undo it.</summary>
    private readonly Dictionary<string, DateTime> _changed = new();
    private bool _applying;
    private bool _stopped;

    public LiveLink(VmScope vm, ScpiSession session)
    {
        _vm = vm;
        _live = new LiveScope(session, Readings);
        _live.Frame += frame => Dispatcher.UIThread.Post(() => Apply(frame));
        _live.Failed += error => Dispatcher.UIThread.Post(() => _vm.LinkFailed(this, error));
        _vm.PropertyChanged += OnScopeChanged;
        foreach (var ch in new[] { _vm.Ch1, _vm.Ch2, _vm.MathChannel })
            ch.PropertyChanged += OnChannelChanged;
        UpdateFetch();
    }

    public string Description => _live.Description;

    /// <summary>The commands waiting to go out to the scope, oldest first.</summary>
    internal IReadOnlyList<string> Pending => _live.Pending;

    public void Start()
    {
        // The screen's 600 points in every state (MAXimum gives the whole memory once stopped).
        _live.Send(":WAV:POIN:MODE NORM");
        _live.Start();
    }

    /// <summary>The panel's action keys, which the scope does itself.</summary>
    public void Action(string key)
    {
        switch (key)
        {
            case "AUTO":
                Touch(LiveScope.AllGroups);
                _live.Send(":AUTO", AutoQuiet, LiveScope.AllGroups);
                break;
            case "50%": Send(":Trig%50", ":TRIG"); break;
            case "FORCE": Send(":FORC", LiveScope.StatusGroup); break;
        }
    }

    /// <summary>Stops talking to the panel at once; the worker gives the scope its keys back and closes the link in the
    /// background.</summary>
    public Task StopAsync()
    {
        if (_stopped)
            return Task.CompletedTask;
        _stopped = true;
        _vm.PropertyChanged -= OnScopeChanged;
        foreach (var ch in new[] { _vm.Ch1, _vm.Ch2, _vm.MathChannel })
            ch.PropertyChanged -= OnChannelChanged;
        return Task.Run(_live.Stop);
    }

    // ---------------------------------------------------------------- panel -> scope

    private void OnChannelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_applying || sender is not VmChannel ch)
            return;
        if (ch == _vm.MathChannel)
        {
            if (e.PropertyName == nameof(VmChannel.IsOn))
                Set(":MATH:DISP", OnOff(ch.IsOn));
            return;
        }
        string p = $":CHAN{ch.Number}";
        switch (e.PropertyName)
        {
            case nameof(VmChannel.IsOn):
                Set($"{p}:DISP", OnOff(ch.IsOn));
                UpdateFetch();
                break;
            case nameof(VmChannel.ScaleIndex):
            case nameof(VmChannel.FineScale):
                Set($"{p}:SCAL", Number(ch.Scale));
                break;
            case nameof(VmChannel.Fine): Set($"{p}:VERN", OnOff(ch.Fine)); break;
            case nameof(VmChannel.ProbeIndex): Set($"{p}:PROB", ch.Probe.ToString(CultureInfo.InvariantCulture)); break;
            case nameof(VmChannel.PositionDiv): Set($"{p}:OFFS", Number(ch.PositionVolts)); break;
            case nameof(VmChannel.Coupling): Set($"{p}:COUP", ch.Coupling.ToString()); break;
            case nameof(VmChannel.BwLimit): Set($"{p}:BWL", OnOff(ch.BwLimit)); break;
            case nameof(VmChannel.Invert): Set($"{p}:INV", OnOff(ch.Invert)); break;
            case nameof(VmChannel.DigitalFilter): Set($"{p}:FILT", OnOff(ch.DigitalFilter)); break;
        }
    }

    private void OnScopeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_applying)
            return;
        switch (e.PropertyName)
        {
            case nameof(VmScope.TimebaseIndex): Set(":TIM:SCAL", Number(_vm.TimePerDiv)); break;
            case nameof(VmScope.HorizontalOffset): Set(":TIM:OFFS", Number(_vm.HorizontalOffset)); break;
            case nameof(VmScope.Delayed): Set(":TIM:MODE", _vm.Delayed ? "DEL" : "MAIN"); break;
            case nameof(VmScope.TriggerSource):
                Set(":TRIG:EDGE:SOUR", _vm.TriggerSource switch
                {
                    TriggerSource.Ch1 => "CHAN1",
                    TriggerSource.Ch2 => "CHAN2",
                    TriggerSource.Ext => "EXT",
                    _ => "ACL",
                });
                break;
            case nameof(VmScope.TriggerSlope):
                // The DS1000E's edge trigger has no "both" slope over the interface.
                if (_vm.TriggerSlope != TriggerSlope.Both)
                    Set(":TRIG:EDGE:SLOP", _vm.TriggerSlope == TriggerSlope.Rising ? "POS" : "NEG");
                break;
            case nameof(VmScope.TriggerLevel): Set(":TRIG:EDGE:LEV", Number(_vm.TriggerLevel)); break;
            case nameof(VmScope.Sweep):
                Set(":TRIG:EDGE:SWE", _vm.Sweep switch { Sweep.Auto => "AUTO", Sweep.Normal => "NORM", _ => "SING" });
                break;
            case nameof(VmScope.TriggerCoupling):
                Set(":TRIG:EDGE:COUP", _vm.TriggerCoupling switch { "AC" => "AC", "HF Reject" => "HF", "LF Reject" => "LF", _ => "DC" });
                break;
            case nameof(VmScope.Running):
                Send(_vm.Running ? ":RUN" : ":STOP", LiveScope.StatusGroup);
                break;
            case nameof(VmScope.Acquisition):
                Set(":ACQ:TYPE", _vm.Acquisition switch { "Average" => "AVER", "Peak Detect" => "PEAK", _ => "NORM" });
                break;
            case nameof(VmScope.Sampling): Set(":ACQ:MODE", _vm.Sampling == "Equ-Time" ? "ETIM" : "RTIM"); break;
            case nameof(VmScope.MemDepth): Set(":ACQ:MEMD", _vm.MemDepth == "Long Mem" ? "LONG" : "NORM"); break;
            case nameof(VmScope.Dots): Set(":DISP:TYPE", _vm.Dots ? "DOTS" : "VECT"); break;
            case nameof(VmScope.Persist): Set(":DISP:PERS", OnOff(_vm.Persist)); break;
            case nameof(VmScope.GridMode): Set(":DISP:GRID", _vm.GridMode switch { 0 => "FULL", 1 => "HALF", _ => "NONE" }); break;
            case nameof(VmScope.MathOperation):
                Set(":MATH:OPER", _vm.MathOperation switch { "AxB" => "AB", var op => op });
                break;
        }
    }

    private void Set(string key, string value)
    {
        Touch(LiveScope.GroupOf(key));
        _live.Set(key, $"{key} {value}");
    }

    private void Send(string command, string settles)
    {
        Touch(settles);
        _live.Send(command, settles);
    }

    private void Touch(string group) => _changed[group] = DateTime.UtcNow;

    /// <summary>Whether the user changed the group so lately that the scope may still report the old value.</summary>
    private bool RecentlyChanged(string group)
    {
        var since = DateTime.UtcNow - _live.Settle;
        return (_changed.TryGetValue(group, out var at) && at > since)
            || (_changed.TryGetValue(LiveScope.AllGroups, out var all) && all > since);
    }

    private void UpdateFetch()
    {
        _live.FetchCh1 = _vm.Ch1.IsOn;
        _live.FetchCh2 = _vm.Ch2.IsOn;
    }

    private static string OnOff(bool on) => on ? "ON" : "OFF";

    private static string Number(double value) => value.ToString("G6", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- scope -> panel

    internal void Apply(LiveFrame frame)
    {
        if (_stopped)
            return;
        _applying = true;
        try
        {
            foreach (var (query, reply) in frame.Readings)
                if (!RecentlyChanged(LiveScope.GroupOf(query)))
                    Apply(query, reply);
            _vm.ApplyLive(RecentlyChanged(LiveScope.StatusGroup) ? null : frame.Status, frame.Ch1, frame.Ch2);
        }
        finally
        {
            _applying = false;
        }
        UpdateFetch();
    }

    /// <summary>One reading onto the panel. Replies the panel can't show are skipped.</summary>
    private void Apply(string query, string reply)
    {
        if (query.StartsWith(":MEAS:", StringComparison.Ordinal))
        {
            ApplyMeasurement(query, reply);
            return;
        }
        if (query.StartsWith(":CHAN", StringComparison.Ordinal))
        {
            var ch = query[5] == '1' ? _vm.Ch1 : _vm.Ch2;
            switch (query[7..^1])
            {
                case "DISP": ch.IsOn = reply is "1" or "ON"; break;
                case "PROB":
                    if (Parse(reply) is double probe)
                        ch.ProbeIndex = Nearest(VmChannel.ProbeFactors, probe);
                    break;
                case "VERN": ch.Fine = reply.StartsWith("F", StringComparison.OrdinalIgnoreCase); break;
                case "SCAL":
                    if (Parse(reply) is double scale)
                        SetScale(ch, scale);
                    break;
                case "OFFS":
                    if (Parse(reply) is double offset && ch.Scale > 0)
                        ch.PositionDiv = offset / ch.Scale;
                    break;
                case "COUP":
                    if (Enum.TryParse(reply, true, out Coupling coupling))
                        ch.Coupling = coupling;
                    break;
                case "BWL": ch.BwLimit = reply == "ON"; break;
                case "INV": ch.Invert = reply == "ON"; break;
                case "FILT": ch.DigitalFilter = reply == "ON"; break;
            }
            return;
        }
        switch (query)
        {
            case ":TIM:SCAL?":
                if (Parse(reply) is double perDiv)
                    _vm.TimebaseIndex = Nearest(VmScope.SecondsPerDiv, perDiv);
                break;
            case ":TIM:OFFS?":
                if (Parse(reply) is double offset)
                    _vm.HorizontalOffset = offset;
                break;
            case ":TIM:MODE?": _vm.Delayed = reply.StartsWith("DEL", StringComparison.OrdinalIgnoreCase); break;
            case ":TRIG:EDGE:SOUR?":
                _vm.TriggerSource = reply.ToUpperInvariant() switch
                {
                    "CH1" or "CHAN1" or "CHANNEL1" => TriggerSource.Ch1,
                    "CH2" or "CHAN2" or "CHANNEL2" => TriggerSource.Ch2,
                    "EXT" => TriggerSource.Ext,
                    var r when r.StartsWith("AC", StringComparison.Ordinal) => TriggerSource.AcLine,
                    _ => _vm.TriggerSource,
                };
                break;
            case ":TRIG:EDGE:SLOP?":
                _vm.TriggerSlope = reply.StartsWith("NEG", StringComparison.OrdinalIgnoreCase) ? TriggerSlope.Falling : TriggerSlope.Rising;
                break;
            case ":TRIG:EDGE:LEV?":
                if (Parse(reply) is double level)
                    _vm.TriggerLevel = level;
                break;
            case ":TRIG:EDGE:SWE?":
                _vm.Sweep = reply.ToUpperInvariant() switch { "NORMAL" => Sweep.Normal, "SINGLE" => Sweep.Single, _ => Sweep.Auto };
                break;
            case ":TRIG:EDGE:COUP?":
                _vm.TriggerCoupling = reply.ToUpperInvariant() switch { "AC" => "AC", "HF" => "HF Reject", "LF" => "LF Reject", _ => "DC" };
                break;
            case ":ACQ:TYPE?":
                _vm.Acquisition = reply.ToUpperInvariant() switch { "AVERAGE" => "Average", "PEAKDETECT" => "Peak Detect", _ => "Normal" };
                break;
            case ":ACQ:MODE?": _vm.Sampling = reply.StartsWith("EQU", StringComparison.OrdinalIgnoreCase) ? "Equ-Time" : "Real-Time"; break;
            case ":ACQ:MEMD?": _vm.MemDepth = reply.StartsWith("LONG", StringComparison.OrdinalIgnoreCase) ? "Long Mem" : "Normal"; break;
            case ":DISP:TYPE?": _vm.Dots = reply.StartsWith("DOT", StringComparison.OrdinalIgnoreCase); break;
            case ":DISP:GRID?": _vm.GridMode = reply.ToUpperInvariant() switch { "HALF" => 1, "NONE" => 2, _ => 0 }; break;
            case ":DISP:PERS?": _vm.Persist = reply == "ON"; break;
            case ":MATH:DISP?": _vm.MathChannel.IsOn = reply is "1" or "ON"; break;
            case ":MATH:OPER?":
                _vm.MathOperation = reply.ToUpperInvariant() switch { "A-B" => "A-B", "A*B" or "AB" => "AxB", "FFT" => "FFT", _ => "A+B" };
                break;
        }
    }

    private void ApplyMeasurement(string query, string reply)
    {
        var ch = query.EndsWith("CHAN1", StringComparison.Ordinal) ? _vm.Ch1 : _vm.Ch2;
        // 99e36 (or anything that big) is the scope's "can't measure".
        double? v = Parse(reply) is double d && Math.Abs(d) < 9e36 ? d : null;
        if (query.StartsWith(":MEAS:FREQ?", StringComparison.Ordinal))
            ch.FrequencyText = v is double f && f > 0 ? ScopeFormat.Hertz(f) : "----";
        else if (query.StartsWith(":MEAS:VPP?", StringComparison.Ordinal))
            ch.PeakToPeakText = v is double vpp ? ScopeFormat.Volts(vpp) : "----";
        else if (query.StartsWith(":MEAS:VAV?", StringComparison.Ordinal))
            ch.MeanText = v is double mean ? ScopeFormat.Volts(mean) : "----";
    }

    /// <summary>The scope's volts/div (probe included) as the panel's coarse step, or as a fine value.</summary>
    private static void SetScale(VmChannel ch, double scale)
    {
        double atProbe1 = scale / ch.Probe;
        int step = Array.FindIndex(VmChannel.VoltsPerDiv, v => Math.Abs(v / atProbe1 - 1) < 0.02);
        if (step >= 0)
        {
            ch.ScaleIndex = step;
            ch.FineScale = VmChannel.VoltsPerDiv[step];
        }
        else
        {
            ch.ScaleIndex = Math.Max(0, Array.FindLastIndex(VmChannel.VoltsPerDiv, v => v <= atProbe1));
            ch.FineScale = atProbe1;
        }
    }

    private static int Nearest(IReadOnlyList<double> values, double value)
    {
        int best = 0;
        for (int i = 1; i < values.Count; i++)
            if (Math.Abs(Math.Log(values[i] / value)) < Math.Abs(Math.Log(values[best] / value)))
                best = i;
        return best;
    }

    private static int Nearest(IReadOnlyList<int> values, double value)
    {
        var d = new double[values.Count];
        for (int i = 0; i < d.Length; i++)
            d[i] = values[i];
        return Nearest(d, value);
    }

    private static double? Parse(string reply) =>
        double.TryParse(reply, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
}
