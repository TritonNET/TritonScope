using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace TritonScope.GUI.ViewModels;

public enum Coupling { DC, AC, GND }

/// <summary>One analogue input channel's settings.</summary>
public partial class VmChannel : ObservableObject
{
    /// <summary>Volts per division at 1X, in the scope's 1-2-5 sequence.</summary>
    public static readonly double[] VoltsPerDiv =
        [2e-3, 5e-3, 10e-3, 20e-3, 50e-3, 100e-3, 200e-3, 500e-3, 1, 2, 5, 10];

    public static readonly int[] ProbeFactors = [1, 5, 10, 50, 100, 500, 1000];

    public VmChannel(int number, string name, string marker, uint color, uint labelColor)
    {
        Number = number;
        Name = name;
        Marker = marker;
        Color = color;
        LabelColor = labelColor;
    }

    public int Number { get; }
    public string Name { get; }

    /// <summary>The character on the ground marker at the left edge of the graticule ("1", "2", "M", "R").</summary>
    public string Marker { get; }
    public uint Color { get; }
    public uint LabelColor { get; }

    /// <summary>The scope this channel belongs to; the channel's own controls act through it.</summary>
    internal VmScope? Owner { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PowerText))]
    private bool _isOn = true;

    /// <summary>The channel the scope's VERTICAL knobs and channel menu are on.</summary>
    [ObservableProperty] private bool _isSelected;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScaleText), nameof(PositionText))]
    private int _scaleIndex = 8;          // 1 V/div

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScaleText), nameof(PositionText))]
    private double _fineScale;            // V/div when Volts/Div is Fine

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScaleText), nameof(PositionText))]
    private bool _fine;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PositionText))]
    private double _positionDiv;          // ground marker, in divisions above centre

    [ObservableProperty] private Coupling _coupling = Coupling.DC;
    [ObservableProperty] private bool _bwLimit;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScaleText), nameof(PositionText))]
    private int _probeIndex;

    [ObservableProperty] private bool _invert;
    [ObservableProperty] private bool _digitalFilter;

    // Measurements of the channel's signal, as text ("----" while there is nothing to measure).
    [ObservableProperty] private string _frequencyText = "----";
    [ObservableProperty] private string _peakToPeakText = "----";
    [ObservableProperty] private string _meanText = "----";

    public int Probe => ProbeFactors[ProbeIndex];

    public double Scale => (Fine && FineScale > 0 ? FineScale : VoltsPerDiv[ScaleIndex]) * Probe;

    public double PositionVolts => PositionDiv * Scale;

    // Readouts for the panel.
    public string PositionText => (PositionVolts > 0 ? "+" : "") + ScopeFormat.Volts(PositionVolts);
    public string ScaleText => ScopeFormat.Volts(Scale) + "/div";
    public string PowerText => IsOn ? "ON" : "OFF";

    // The channel's own controls on the desktop panel, which work without selecting the channel
    // first. Steps are +1 for a bigger value.
    [RelayCommand] private void PositionStep(int steps) => Owner?.StepPosition(this, steps);
    [RelayCommand] private void PositionZero() => Owner?.ZeroPosition(this);
    [RelayCommand] private void ScaleStep(int steps) => Owner?.StepScale(this, steps);
    [RelayCommand] private void FineToggle() => Owner?.ToggleFine(this);
    [RelayCommand] private void Power() => Owner?.SetPower(this, !IsOn);
    [RelayCommand] private void ChooseCoupling(string coupling) => Owner?.SetCoupling(this, Enum.Parse<Coupling>(coupling));
}
