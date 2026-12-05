using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TritonScope.Core.Scpi;
using TritonScope.Core.Transport;
using TritonScope.GUI.Rendering;

namespace TritonScope.GUI.ViewModels;

public enum VerticalTarget { Ch1, Ch2, Math, Ref }
public enum TriggerSource { Ch1, Ch2, Ext, AcLine }
public enum TriggerSlope { Rising, Falling, Both }
public enum Sweep { Auto, Normal, Single }

/// <summary>
/// The DS1102E behind the front panel. It keeps the scope's settings and reacts to the keys and
/// knobs the way the real scope does. With no scope connected it makes up a test signal; once
/// connected (<see cref="IsLive"/>) a <see cref="LiveLink"/> sends every change to the scope and
/// brings back its settings, waveforms and measurements.
/// </summary>
public partial class VmScope : ViewModelBase
{
    /// <summary>Seconds per division, 2 ns to 50 s in the 1-2-5 sequence.</summary>
    public static readonly double[] SecondsPerDiv =
    [
        2e-9, 5e-9, 10e-9, 20e-9, 50e-9, 100e-9, 200e-9, 500e-9,
        1e-6, 2e-6, 5e-6, 10e-6, 20e-6, 50e-6, 100e-6, 200e-6, 500e-6,
        1e-3, 2e-3, 5e-3, 10e-3, 20e-3, 50e-3, 100e-3, 200e-3, 500e-3,
        1, 2, 5, 10, 20, 50,
    ];

    public const int PixelsPerDiv = 25;
    public const int GraticuleCenterX = 162;
    public const int GraticuleCenterY = 115;

    private readonly Random _noise = new(1);
    private readonly DispatcherTimer _timer;
    private double _freeRunPhase;
    private bool _triggered = true;
    private DateTime _overlayUntil;

    public VmScope()
    {
        Ch1 = new VmChannel(1, "CH1", "1", ScopePalette.Ch1, ScopePalette.Ch1Label) { ScaleIndex = 8, PositionDiv = 1 };
        Ch2 = new VmChannel(2, "CH2", "2", ScopePalette.Ch2, ScopePalette.Ch2Label) { ScaleIndex = 7, PositionDiv = -2 };
        MathChannel = new VmChannel(0, "Math", "M", ScopePalette.MathColor, ScopePalette.MathColor) { IsOn = false, ScaleIndex = 8, PositionDiv = 0 };
        RefChannel = new VmChannel(0, "REF", "R", ScopePalette.Ref, ScopePalette.Ref) { IsOn = false, ScaleIndex = 8, PositionDiv = -3 };
        foreach (var ch in new[] { Ch1, Ch2, MathChannel, RefChannel })
            ch.Owner = this;
        OnSelectedChanged(Selected);
        Measure(Ch1);
        Measure(Ch2);

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
    }

    // ---------------------------------------------------------------- state

    public VmChannel Ch1 { get; }
    public VmChannel Ch2 { get; }
    public VmChannel MathChannel { get; }
    public VmChannel RefChannel { get; }

    [ObservableProperty] private VerticalTarget _selected = VerticalTarget.Ch1;
    [ObservableProperty] private int _timebaseIndex = 15;               // 200 us/div
    [ObservableProperty] private double _horizontalOffset;              // seconds; + moves the trigger right
    [ObservableProperty] private bool _delayed;
    [ObservableProperty] private string _timeBaseMode = "Y-T";
    [ObservableProperty] private TriggerSource _triggerSource = TriggerSource.Ch1;
    [ObservableProperty] private TriggerSlope _triggerSlope = TriggerSlope.Rising;
    [ObservableProperty] private double _triggerLevel = 1.5;
    [ObservableProperty] private Sweep _sweep = Sweep.Auto;
    [ObservableProperty] private string _triggerCoupling = "DC";
    [ObservableProperty] private bool _running = true;

    [ObservableProperty] private ScopeMenu _menu = ScopeMenu.Ch1;
    [ObservableProperty] private int _menuPage;
    [ObservableProperty] private bool _menuVisible = true;

    [ObservableProperty] private bool _dots;
    [ObservableProperty] private bool _persist;
    [ObservableProperty] private int _intensity = 60;                    // waveform intensity, %
    [ObservableProperty] private int _gridBrightness = 40;               // %
    [ObservableProperty] private int _gridMode;                          // 0 full, 1 half (frame + axes), 2 none
    [ObservableProperty] private string _menuDisplay = "Infinite";

    [ObservableProperty] private string _acquisition = "Normal";
    [ObservableProperty] private string _sampling = "Real-Time";
    [ObservableProperty] private string _memDepth = "Normal";
    [ObservableProperty] private bool _sinx = true;

    [ObservableProperty] private string _measureSource = "CH1";
    [ObservableProperty] private bool _measureAll;
    [ObservableProperty] private string _cursorMode = "OFF";
    [ObservableProperty] private string _storageType = "Waveform";
    [ObservableProperty] private bool _sound = true;
    [ObservableProperty] private bool _counter;
    [ObservableProperty] private string _mathOperation = "A+B";
    [ObservableProperty] private string _refSource = "CH1";
    [ObservableProperty] private string _filterType = "Low Pass";

    /// <summary>Raised whenever the screen needs redrawing.</summary>
    public event EventHandler? DisplayChanged;

    public double TimePerDiv => SecondsPerDiv[TimebaseIndex];

    public VmChannel SelectedChannel => Selected switch
    {
        VerticalTarget.Ch2 => Ch2,
        VerticalTarget.Math => MathChannel,
        VerticalTarget.Ref => RefChannel,
        _ => Ch1,
    };

    public VmChannel? TriggerChannel => TriggerSource switch
    {
        TriggerSource.Ch1 => Ch1,
        TriggerSource.Ch2 => Ch2,
        _ => null,
    };

    /// <summary>The run-status text in the top bar.</summary>
    public string RunStatus => IsLive
        ? _liveStatus ?? (Running ? "RUN" : "STOP")
        : !Running ? "STOP" : _triggered ? "T'D" : Sweep == Sweep.Auto ? "AUTO" : "WAIT";

    /// <summary>A short-lived readout at the bottom left of the graticule, e.g. after turning LEVEL.</summary>
    public string? OverlayText { get; private set; }
    public uint OverlayColor { get; private set; }
    /// <summary>Screen row of the short-lived horizontal line shown with the trigger level readout.</summary>
    public int? OverlayLineY { get; private set; }

    // Readouts for the knobs' tool tips on the panel.
    public string VerticalPositionText => $"{SelectedChannel.Name} position {ScopeFormat.Volts(SelectedChannel.PositionVolts)}";
    public string VerticalScaleText => $"{SelectedChannel.Name} {ScopeFormat.Volts(SelectedChannel.Scale)}/div ({(SelectedChannel.Fine ? "Fine" : "Coarse")})";
    public string HorizontalPositionText => $"Trigger offset {ScopeFormat.Seconds(HorizontalOffset)}";
    public string HorizontalScaleText => $"Time {ScopeFormat.Seconds(TimePerDiv)}/div";
    public string TriggerLevelText => $"Trigger level {ScopeFormat.Volts(TriggerLevel)}";
    public string MultiFunctionText => $"Intensity {Intensity}%";

    // Bare values for the desktop panel's readouts.
    public string HorizontalOffsetText => ScopeFormat.Seconds(HorizontalOffset);
    public string TimePerDivText => ScopeFormat.Seconds(TimePerDiv) + "/div";
    public string TriggerLevelValue => ScopeFormat.Volts(TriggerLevel);
    public string RunStateText => Running ? "RUNNING" : "STOPPED";
    public string RunHintText => Running ? "Acquiring" : "Display frozen";

    /// <summary>The menu on the screen, or None while the menu is hidden.</summary>
    public ScopeMenu OpenMenu => MenuVisible ? Menu : ScopeMenu.None;

    partial void OnSelectedChanged(VerticalTarget value)
    {
        Ch1.IsSelected = value == VerticalTarget.Ch1;
        Ch2.IsSelected = value == VerticalTarget.Ch2;
        MathChannel.IsSelected = value == VerticalTarget.Math;
        RefChannel.IsSelected = value == VerticalTarget.Ref;
    }

    // ---------------------------------------------------------------- the real scope

    private LiveLink? _link;
    private Task _linkStopped = Task.CompletedTask;
    private string _scopeName = "";
    private string? _liveStatus;
    private byte[]? _liveCh1, _liveCh2;

    /// <summary>Whether the panel is tied to a real scope rather than showing made-up data.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ConnectionText), nameof(ConnectionTip))]
    private bool _isLive;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ConnectionText), nameof(ConnectionTip))]
    private bool _isConnecting;

    /// <summary>Why the last try to connect failed or the link dropped, in plain words; null when all is well.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ConnectionTip), nameof(HasConnectionProblem))]
    private string? _connectionProblem;

    public bool HasConnectionProblem => ConnectionProblem is not null;

    /// <summary>The badge by the brand: DEMO, CONNECTING or LIVE.</summary>
    public string ConnectionText => IsConnecting ? "CONNECTING" : IsLive ? "LIVE" : "DEMO";

    public string ConnectionTip =>
        IsConnecting ? "Looking for the scope on USB"
        : IsLive ? $"Connected to {_scopeName}. Click to disconnect and give the scope its keys back."
        : ConnectionProblem is { } problem ? $"{problem} Click to try again."
        : "No scope connected: showing made-up data. Click to connect to the scope on USB.";

    /// <summary>The newest waveform points the scope sent for a channel, or null.</summary>
    public byte[]? LiveTrace(VmChannel ch) => ch == Ch1 ? _liveCh1 : ch == Ch2 ? _liveCh2 : null;

    /// <summary>Connects to the scope found on USB, or disconnects when connected.</summary>
    [RelayCommand]
    private async Task Connect()
    {
        if (_link is not null)
        {
            Disconnect(null);
            return;
        }
        IsConnecting = true;
        ConnectionProblem = null;
        try
        {
            await _linkStopped;
            var (session, name) = await Task.Run(OpenScope);
            _scopeName = name;
            _liveStatus = null;
            _liveCh1 = _liveCh2 = null;
            _link = new LiveLink(this, session);
            IsLive = true;
            _link.Start();
        }
        catch (Exception e)
        {
            // Whatever goes wrong, the panel carries on with made-up data and says why.
            ConnectionProblem = e.Message;
        }
        finally
        {
            IsConnecting = false;
        }
        Changed();
    }

    /// <summary>Stops the link and gives the scope its keys back, as when the app closes.</summary>
    public Task DisconnectAsync()
    {
        Disconnect(null);
        return _linkStopped;
    }

    /// <summary>The link stopped by itself (unplugged, or the scope stopped answering).</summary>
    internal void LinkFailed(LiveLink link, Exception error)
    {
        if (link == _link)
            Disconnect($"Lost the scope: {error.Message}");
    }

    /// <summary>A frame from the scope, after its settings have gone onto the panel.</summary>
    internal void ApplyLive(string? status, byte[]? ch1, byte[]? ch2)
    {
        if (status is not null)
        {
            Running = status != "STOP";
            _liveStatus = status;
        }
        _liveCh1 = ch1;
        _liveCh2 = ch2;
        Changed();
    }

    partial void OnRunningChanged(bool value)
    {
        // Until the scope reports its status again.
        if (IsLive)
            _liveStatus = value ? "RUN" : "STOP";
    }

    private void Disconnect(string? problem)
    {
        if (_link is { } link)
        {
            _link = null;
            _linkStopped = link.StopAsync();
        }
        _liveStatus = null;
        _liveCh1 = _liveCh2 = null;
        IsLive = false;
        ConnectionProblem = problem;
        Changed();
    }

    private static (ScpiSession Session, string Name) OpenScope()
    {
        var scopes = ScopeFinder.FindUsb();
        if (scopes.Count == 0)
            throw new ScopeLinkException("No scope found on USB. Check the cable, and that the scope's USB setting (Utility, I/O setting) is Computer.");
        var scope = scopes.FirstOrDefault(s => s.Open is not null)
            ?? throw new ScopeLinkException(scopes[0].Problem ?? "The scope can't be opened.");
        var session = new ScpiSession(scope.Open!());
        try
        {
            session.Identify();
            return (session, scope.Name);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    // ---------------------------------------------------------------- knobs

    [RelayCommand]
    private void VerticalPosition(int steps) => StepPosition(SelectedChannel, steps);

    [RelayCommand]
    private void VerticalPositionPush() => ZeroPosition(SelectedChannel);

    // Clockwise goes towards mV/div, as printed on the panel.
    [RelayCommand]
    private void VerticalScale(int steps) => StepScale(SelectedChannel, -steps);

    [RelayCommand]
    private void VerticalScalePush() => ToggleFine(SelectedChannel);

    // ---------------------------------------------------------------- one channel's controls

    internal void StepPosition(VmChannel ch, int steps)
    {
        ch.PositionDiv = Math.Clamp(ch.PositionDiv + steps / (double)PixelsPerDiv, -10, 10);
        ShowOverlay($"Pos: {ScopeFormat.Volts(ch.PositionVolts)}", ch.Color, null);
        Changed();
    }

    internal void ZeroPosition(VmChannel ch)
    {
        ch.PositionDiv = 0;
        ShowOverlay($"Pos: {ScopeFormat.Volts(0)}", ch.Color, null);
        Changed();
    }

    /// <summary>Steps the channel's volts/div; +1 is one step bigger.</summary>
    internal void StepScale(VmChannel ch, int steps)
    {
        if (ch.Fine)
        {
            double fine = ch.FineScale > 0 ? ch.FineScale : VmChannel.VoltsPerDiv[ch.ScaleIndex];
            ch.FineScale = Math.Clamp(fine * Math.Pow(1.01, steps), VmChannel.VoltsPerDiv[0], VmChannel.VoltsPerDiv[^1]);
        }
        else
        {
            ch.ScaleIndex = Math.Clamp(ch.ScaleIndex + steps, 0, VmChannel.VoltsPerDiv.Length - 1);
        }
        Changed();
    }

    internal void ToggleFine(VmChannel ch)
    {
        ch.Fine = !ch.Fine;
        ch.FineScale = VmChannel.VoltsPerDiv[ch.ScaleIndex];
        Changed();
    }

    internal void SetPower(VmChannel ch, bool on)
    {
        if (on)
            ch.IsOn = true;
        else if (ch == SelectedChannel)
            OffKey();
        else
            ch.IsOn = false;
        Changed();
    }

    /// <summary>Measures the pretend input over one 1 ms period, as the scope's Measure menu would.</summary>
    private void Measure(VmChannel ch)
    {
        if (!ch.IsOn)
        {
            ch.FrequencyText = ch.PeakToPeakText = ch.MeanText = "----";
            return;
        }
        double min = double.MaxValue, max = double.MinValue, sum = 0;
        const int n = 1000;
        for (int i = 0; i < n; i++)
        {
            double v = Input(ch, i * 1e-6);
            min = Math.Min(min, v);
            max = Math.Max(max, v);
            sum += v;
        }
        ch.PeakToPeakText = ScopeFormat.Volts(max - min);
        ch.MeanText = ScopeFormat.Volts(Math.Abs(sum / n) < 1e-9 ? 0 : sum / n);
        ch.FrequencyText = max - min < 1e-9 ? "----" : ScopeFormat.Hertz(1000);
    }

    internal void SetCoupling(VmChannel ch, Coupling coupling)
    {
        ch.Coupling = coupling;
        Changed();
    }

    [RelayCommand]
    private void HorizontalPosition(int steps)
    {
        // Clockwise moves the waveform and the trigger point right, which makes the offset (the
        // time at the centre of the screen, from the trigger) more negative: "T→-88.00us" puts
        // the T marker right of centre (o00142).
        HorizontalOffset -= steps * TimePerDiv / PixelsPerDiv;
        if (Math.Abs(HorizontalOffset) < TimePerDiv / 1000)
            HorizontalOffset = 0;
        Changed();
    }

    [RelayCommand]
    private void HorizontalPositionPush()
    {
        HorizontalOffset = 0;
        Changed();
    }

    [RelayCommand]
    private void HorizontalScale(int steps)
    {
        // Clockwise goes towards ns/div.
        double ratio = HorizontalOffset / TimePerDiv;
        TimebaseIndex = Math.Clamp(TimebaseIndex - steps, 0, SecondsPerDiv.Length - 1);
        HorizontalOffset = ratio * TimePerDiv;
        Changed();
    }

    [RelayCommand]
    private void HorizontalScalePush()
    {
        Delayed = !Delayed;
        Changed();
    }

    [RelayCommand]
    private void TriggerLevelStep(int steps)
    {
        double scale = TriggerChannel?.Scale ?? 1;
        TriggerLevel = Math.Round((TriggerLevel + steps * scale / PixelsPerDiv) / (scale / PixelsPerDiv)) * (scale / PixelsPerDiv);
        ShowTriggerLevel();
        Changed();
    }

    [RelayCommand]
    private void TriggerLevelPush()
    {
        TriggerLevel = 0;
        ShowTriggerLevel();
        Changed();
    }

    [RelayCommand]
    private void MultiFunction(int steps)
    {
        Intensity = Math.Clamp(Intensity + steps, 0, 100);
        ShowOverlay($"Intensity: {Intensity}%", ScopePalette.White, null);
        Changed();
    }

    [RelayCommand]
    private void MultiFunctionPush() => Changed();

    // ---------------------------------------------------------------- keys

    /// <summary>A front-panel key, by its printed name.</summary>
    [RelayCommand]
    private void Key(string key)
    {
        switch (key)
        {
            case "CH1": ChannelKey(Ch1, VerticalTarget.Ch1, ScopeMenu.Ch1); break;
            case "CH2": ChannelKey(Ch2, VerticalTarget.Ch2, ScopeMenu.Ch2); break;
            case "MATH": ChannelKey(MathChannel, VerticalTarget.Math, ScopeMenu.Math); break;
            case "REF": ChannelKey(RefChannel, VerticalTarget.Ref, ScopeMenu.Ref); break;
            case "OFF": OffKey(); break;
            case "MENU": MenuVisible = !MenuVisible; break;
            case "F1": SoftKey(0); break;
            case "F2": SoftKey(1); break;
            case "F3": SoftKey(2); break;
            case "F4": SoftKey(3); break;
            case "F5": SoftKey(4); break;
            case "Measure": Open(ScopeMenu.Measure); break;
            case "Acquire": Open(ScopeMenu.Acquire); break;
            case "Storage": Open(ScopeMenu.Storage); break;
            case "Cursor": Open(ScopeMenu.Cursor); break;
            case "Display": Open(ScopeMenu.Display); break;
            case "Utility": Open(ScopeMenu.Utility); break;
            case "HMENU": Open(ScopeMenu.Horizontal); break;
            case "TMENU": Open(ScopeMenu.Trigger); break;
            case "50%" or "FORCE" when _link is not null:
                _link.Action(key);
                break;
            case "AUTO" when _link is not null:
                _link.Action(key);
                MenuVisible = false;
                break;
            case "50%":
                TriggerLevel = TriggerChannel == Ch1 ? 1.5 - (Ch1.Coupling == Coupling.AC ? 1.5 : 0) : 0;
                ShowTriggerLevel();
                break;
            case "FORCE":
                _triggered = true;
                break;
            case "AUTO": AutoKey(); break;
            case "RUN/STOP": Running = !Running; break;
        }
        Changed();
    }

    /// <summary>Presses soft key F1..F5 (0..4), as when a menu cell on the screen is tapped.</summary>
    public void SoftKey(int index)
    {
        if (!MenuVisible || CurrentMenu is not { } page)
        {
            MenuVisible = true;
            Changed();
            return;
        }
        page.Cells[index].Press?.Invoke();
        Changed();
    }

    private void ChannelKey(VmChannel ch, VerticalTarget target, ScopeMenu menu)
    {
        ch.IsOn = true;
        Selected = target;
        Open(menu);
    }

    private void OffKey()
    {
        SelectedChannel.IsOn = false;
        // Select the next channel that is still on, as the scope does.
        Selected = Ch1.IsOn ? VerticalTarget.Ch1 : Ch2.IsOn ? VerticalTarget.Ch2 : MathChannel.IsOn ? VerticalTarget.Math : RefChannel.IsOn ? VerticalTarget.Ref : Selected;
        if (Menu is ScopeMenu.Ch1 or ScopeMenu.Ch2 or ScopeMenu.Math or ScopeMenu.Ref)
            MenuVisible = false;
    }

    private void AutoKey()
    {
        Ch1.IsOn = Ch2.IsOn = true;
        Ch1.ScaleIndex = 8; Ch1.PositionDiv = 1; Ch1.Coupling = Coupling.DC; Ch1.Fine = false;
        Ch2.ScaleIndex = 7; Ch2.PositionDiv = -2; Ch2.Coupling = Coupling.DC; Ch2.Fine = false;
        TimebaseIndex = 15;
        HorizontalOffset = 0;
        TriggerSource = TriggerSource.Ch1;
        TriggerSlope = TriggerSlope.Rising;
        TriggerLevel = 1.5;
        Sweep = Sweep.Auto;
        Running = true;
        MenuVisible = false;
    }

    private void Open(ScopeMenu menu)
    {
        if (Menu != menu)
            MenuPage = 0;
        Menu = menu;
        MenuVisible = true;
    }

    // ---------------------------------------------------------------- menus

    public MenuPage? CurrentMenu => Menu == ScopeMenu.None ? null : BuildMenu(Menu, MenuPage);

    private MenuPage BuildMenu(ScopeMenu menu, int page)
    {
        static MenuCell Well(string label, string value, Action press) => new(MenuCellKind.Well, label, value, press);
        static MenuCell Box(string label, string value, Action press) => new(MenuCellKind.Box, label, value, press);
        static MenuCell Label(string label, Action? press = null) => new(MenuCellKind.Label, label, "", press);
        MenuCell Down(int pages) => new(MenuCellKind.PageDown, $"{page + 1}/{pages}", "", () => MenuPage = (MenuPage + 1) % pages);
        MenuCell Up(int pages) => new(MenuCellKind.PageUp, $"{page + 1}/{pages}", "", () => MenuPage = page - 1);
        MenuCell Back(ScopeMenu parent) => new(MenuCellKind.Back, "", "", () => { Menu = parent; MenuPage = 0; });
        static string OnOff(bool on) => on ? "ON" : "OFF";
        var e = MenuCell.Empty;

        switch (menu)
        {
            case ScopeMenu.Ch1:
            case ScopeMenu.Ch2:
            {
                var ch = menu == ScopeMenu.Ch1 ? Ch1 : Ch2;
                if (page == 0)
                    return new MenuPage(ch.Name,
                    [
                        Well("Coupling", ch.Coupling.ToString(), () => ch.Coupling = Next(ch.Coupling)),
                        Box("BW Limit", OnOff(ch.BwLimit), () => ch.BwLimit = !ch.BwLimit),
                        Well("Probe", $"{ch.Probe}X", () => ch.ProbeIndex = (ch.ProbeIndex + 1) % VmChannel.ProbeFactors.Length),
                        Label("Digital Filter", () => { Menu = ScopeMenu.ChannelFilter; MenuPage = 0; }),
                        Down(2),
                    ]);
                return new MenuPage(ch.Name,
                [
                    Up(2),
                    Box("Volts/Div", ch.Fine ? "Fine" : "Coarse", () => { ch.Fine = !ch.Fine; ch.FineScale = VmChannel.VoltsPerDiv[ch.ScaleIndex]; }),
                    Box("Invert", OnOff(ch.Invert), () => ch.Invert = !ch.Invert),
                    e, e,
                ]);
            }
            case ScopeMenu.ChannelFilter:
            {
                var ch = SelectedChannel;
                return new MenuPage("Filter",
                [
                    Box("Digital Filter", OnOff(ch.DigitalFilter), () => ch.DigitalFilter = !ch.DigitalFilter),
                    Well("Filter Type", FilterType, () => FilterType = FilterType == "Low Pass" ? "High Pass" : FilterType == "High Pass" ? "Band Pass" : "Low Pass"),
                    new MenuCell(MenuCellKind.Knob, "Upper Limit", "100.0kHz"),
                    e,
                    Back(Selected == VerticalTarget.Ch2 ? ScopeMenu.Ch2 : ScopeMenu.Ch1),
                ]);
            }
            case ScopeMenu.Math:
                return new MenuPage("Math",
                [
                    Well("Operate", MathOperation, () => MathOperation = MathOperation switch { "A+B" => "A-B", "A-B" => "AxB", "AxB" => "FFT", _ => "A+B" }),
                    Well("Source A", "CH1", () => { }),
                    Well("Source B", "CH2", () => { }),
                    Box("Invert", OnOff(MathChannel.Invert), () => MathChannel.Invert = !MathChannel.Invert),
                    e,
                ]);
            case ScopeMenu.Ref:
                return new MenuPage("REF",
                [
                    Well("Source", RefSource, () => RefSource = RefSource == "CH1" ? "CH2" : RefSource == "CH2" ? "Math" : "CH1"),
                    Well("Location", "Internal", () => { }),
                    new MenuCell(MenuCellKind.ActionBox, "Save", "", () => { }),
                    Label("Imp./Exp."),
                    Label("Reset"),
                ]);
            case ScopeMenu.Horizontal:
                return new MenuPage("Time",
                [
                    Box("Delayed", OnOff(Delayed), () => Delayed = !Delayed),
                    Well("Time Base", TimeBaseMode, () => TimeBaseMode = TimeBaseMode == "Y-T" ? "X-Y" : TimeBaseMode == "X-Y" ? "Roll" : "Y-T"),
                    Well("Sa Rate", ScopeFormat.SampleRate(SampleRate), () => { }),
                    Label("Trig-offset Reset", () => HorizontalOffset = 0),
                    e,
                ]);
            case ScopeMenu.Trigger:
                return new MenuPage("Trigger",
                [
                    Well("Mode", "Edge", () => { }),
                    Well("Source", TriggerSource switch { TriggerSource.Ch1 => "CH1", TriggerSource.Ch2 => "CH2", TriggerSource.Ext => "EXT", _ => "AC Line" },
                        () => TriggerSource = Next(TriggerSource)),
                    Well("Slope", TriggerSlope switch { TriggerSlope.Rising => "Rising", TriggerSlope.Falling => "Falling", _ => "Both" },
                        () => TriggerSlope = Next(TriggerSlope)),
                    Well("Sweep", Sweep.ToString(), () => Sweep = Next(Sweep)),
                    Label("Set Up", () => { Menu = ScopeMenu.TriggerSetUp; MenuPage = 0; }),
                ]);
            case ScopeMenu.TriggerSetUp:
                return new MenuPage("Set Up",
                [
                    Well("Coupling", TriggerCoupling, () => TriggerCoupling = TriggerCoupling switch { "DC" => "AC", "AC" => "HF Reject", "HF Reject" => "LF Reject", _ => "DC" }),
                    new MenuCell(MenuCellKind.Knob, "Sensitivity", "0.50div"),
                    new MenuCell(MenuCellKind.Knob, "Holdoff", "500.0ns"),
                    Label("Holdoff Reset"),
                    Back(ScopeMenu.Trigger),
                ]);
            case ScopeMenu.Measure:
                return new MenuPage("Measure",
                [
                    Well("Source", MeasureSource, () => MeasureSource = MeasureSource == "CH1" ? "CH2" : "CH1"),
                    Label("Voltage"),
                    Label("Time"),
                    Label("Clear"),
                    Box("Display All", OnOff(MeasureAll), () => MeasureAll = !MeasureAll),
                ]);
            case ScopeMenu.Acquire:
                return new MenuPage("Acquire",
                [
                    Well("Acquisition", Acquisition, () => Acquisition = Acquisition switch { "Normal" => "Average", "Average" => "Peak Detect", _ => "Normal" }),
                    Well("Sampling", Sampling, () => Sampling = Sampling == "Real-Time" ? "Equ-Time" : "Real-Time"),
                    Well("Mem Depth", MemDepth, () => MemDepth = MemDepth == "Normal" ? "Long Mem" : "Normal"),
                    Box("Sinx/x", OnOff(Sinx), () => Sinx = !Sinx),
                    e,
                ]);
            case ScopeMenu.Storage:
                return new MenuPage("Storage",
                [
                    Well("Storage", StorageType, () => StorageType = StorageType switch { "Waveform" => "Setups", "Setups" => "Bitmap", "Bitmap" => "CSV", "CSV" => "Factory", _ => "Waveform" }),
                    Label("Internal"),
                    Label("External"),
                    Label("Disk Mana."),
                    e,
                ]);
            case ScopeMenu.Cursor:
                return new MenuPage("Cursors",
                [
                    Well("Mode", CursorMode, () => CursorMode = CursorMode switch { "OFF" => "Manual", "Manual" => "Track", "Track" => "Auto", _ => "OFF" }),
                    e, e, e, e,
                ]);
            case ScopeMenu.Display:
                if (page == 0)
                    return new MenuPage("Display",
                    [
                        Well("Type", Dots ? "Dots" : "Vectors", () => Dots = !Dots),
                        Label("Clear"),
                        Well("Persist", Persist ? "Infinite" : "OFF", () => Persist = !Persist),
                        new MenuCell(MenuCellKind.Knob, "Intensity", $"{Intensity}%"),
                        Down(2),
                    ]);
                return new MenuPage("Display",
                [
                    Up(2),
                    Well("Grid", GridMode switch { 0 => "Full", 1 => "Half", _ => "None" }, () => GridMode = (GridMode + 1) % 3),
                    new MenuCell(MenuCellKind.Knob, "Brightness", $"{GridBrightness}%"),
                    Well("Menu Display", MenuDisplay, () => MenuDisplay = MenuDisplay switch { "Infinite" => "1s", "1s" => "2s", "2s" => "5s", "5s" => "10s", "10s" => "20s", _ => "Infinite" }),
                    e,
                ]);
            case ScopeMenu.Utility:
                if (page == 0)
                    return new MenuPage("Utility",
                    [
                        Label("I/O setting"),
                        Box("Sound", OnOff(Sound), () => Sound = !Sound),
                        Box("Counter", OnOff(Counter), () => Counter = !Counter),
                        Well("Language", "English", () => { }),
                        Down(3),
                    ]);
                if (page == 1)
                    return new MenuPage("Utility",
                    [
                        Up(3),
                        Label("Pass/Fail"),
                        Label("Record"),
                        Label("Print set"),
                        Down(3),
                    ]);
                return new MenuPage("Utility",
                [
                    Up(3),
                    Label("Preference"),
                    Label("Self-Cal"),
                    Label("System Info"),
                    e,
                ]);
        }
        return new MenuPage("", [e, e, e, e, e]);
    }

    private static T Next<T>(T value) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        return values[(Array.IndexOf(values, value) + 1) % values.Length];
    }

    // ---------------------------------------------------------------- the made-up signal

    /// <summary>Sample rate shown in the Time menu for the current timebase (1 GSa/s single channel at fast timebases).</summary>
    public double SampleRate => Math.Min(1e9, 8192 / (12 * TimePerDiv)) / (Ch1.IsOn && Ch2.IsOn ? 2 : 1);

    /// <summary>
    /// The pretend inputs: CH1 is the probe-compensation square wave (1 kHz, 0 to 3 V); CH2 a 1 kHz, 2 Vpp sine.
    /// </summary>
    public double Input(VmChannel ch, double t)
    {
        double v;
        if (ch == Ch1)
        {
            double phase = Frac(t * 1000);
            v = phase < 0.5 ? 3.0 : 0.0;
            if (ch.Coupling == Coupling.AC) v -= 1.5;
        }
        else if (ch == Ch2)
        {
            v = Math.Sin(2 * Math.PI * (t * 1000 + 0.15));
        }
        else if (ch == MathChannel)
        {
            double a = Input(Ch1, t), b = Input(Ch2, t);
            v = MathOperation switch { "A-B" => a - b, "AxB" => a * b, _ => a + b };
        }
        else
        {
            v = 1.5 * Math.Sin(2 * Math.PI * t * 1000);
        }
        if (ch.Coupling == Coupling.GND)
            v = 0;
        return ch.Invert ? -v : v;
    }

    /// <summary>Time of the sample drawn at screen column <paramref name="x"/>, relative to the trigger.</summary>
    public double TimeAt(int x) => (x - GraticuleCenterX) / (double)PixelsPerDiv * TimePerDiv + HorizontalOffset + _freeRunPhase;

    /// <summary>Screen row for a voltage on a channel (may be off the graticule).</summary>
    public int RowFor(VmChannel ch, double volts) =>
        GraticuleCenterY - (int)Math.Round((volts / ch.Scale + ch.PositionDiv) * PixelsPerDiv);

    /// <summary>Screen row of a channel's ground marker.</summary>
    public int GroundRow(VmChannel ch) => GraticuleCenterY - (int)Math.Round(ch.PositionDiv * PixelsPerDiv);

    /// <summary>Screen column of the trigger point.</summary>
    public int TriggerColumn => GraticuleCenterX - (int)Math.Round(HorizontalOffset / TimePerDiv * PixelsPerDiv);

    /// <summary>One pixel of noise, as a live scope shows.</summary>
    public double NoisePixels() => Running ? (_noise.NextDouble() - 0.5) * 1.6 : 0;

    private void Tick()
    {
        if (OverlayText is not null && DateTime.UtcNow > _overlayUntil)
        {
            OverlayText = null;
            OverlayLineY = null;
            DisplayChanged?.Invoke(this, EventArgs.Empty);
        }
        if (!Running || IsLive)
            return;

        // The made-up CH1 square wave spans 0..3 V (or -1.5..1.5 V AC coupled): trigger only inside it.
        var src = TriggerChannel;
        double lo = src == Ch1 ? (Ch1.Coupling == Coupling.AC ? -1.5 : 0) : -1;
        double hi = src == Ch1 ? (Ch1.Coupling == Coupling.AC ? 1.5 : 3) : 1;
        _triggered = src is not null && TriggerLevel > lo && TriggerLevel < hi;
        if (_triggered)
        {
            // Put a crossing of the trigger level at t = 0.
            _freeRunPhase = src == Ch2
                ? (Math.Asin(Math.Clamp(TriggerLevel, -1, 1)) / (2 * Math.PI) - 0.15) / 1000 + (TriggerSlope == TriggerSlope.Falling ? 0.5e-3 : 0)
                : (TriggerSlope == TriggerSlope.Falling ? 0.5e-3 : 0);
        }
        else if (Sweep == Sweep.Auto)
        {
            _freeRunPhase = _noise.NextDouble() * 1e-3; // untriggered: the picture rolls
        }
        else
        {
            return; // Normal/Single without a trigger: the screen waits
        }
        if (_triggered && Sweep == Sweep.Single)
            Running = false;
        DisplayChanged?.Invoke(this, EventArgs.Empty);
    }

    private static double Frac(double x) => x - Math.Floor(x);

    private void ShowTriggerLevel()
    {
        var ch = TriggerChannel ?? Ch1;
        ShowOverlay($"Trig Level: {ScopeFormat.Volts(TriggerLevel)}", ScopePalette.Orange, RowFor(ch, TriggerLevel));
    }

    private void ShowOverlay(string text, uint color, int? lineY)
    {
        OverlayText = text;
        OverlayColor = color;
        OverlayLineY = lineY;
        _overlayUntil = DateTime.UtcNow.AddSeconds(2);
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(VerticalPositionText));
        OnPropertyChanged(nameof(VerticalScaleText));
        OnPropertyChanged(nameof(HorizontalPositionText));
        OnPropertyChanged(nameof(HorizontalScaleText));
        OnPropertyChanged(nameof(TriggerLevelText));
        OnPropertyChanged(nameof(MultiFunctionText));
        OnPropertyChanged(nameof(HorizontalOffsetText));
        OnPropertyChanged(nameof(TimePerDivText));
        OnPropertyChanged(nameof(TriggerLevelValue));
        OnPropertyChanged(nameof(RunStateText));
        OnPropertyChanged(nameof(RunHintText));
        OnPropertyChanged(nameof(OpenMenu));
        if (!IsLive)
        {
            Measure(Ch1);
            Measure(Ch2);
        }
        OnPropertyChanged(nameof(CurrentMenu));
        DisplayChanged?.Invoke(this, EventArgs.Empty);
    }
}
