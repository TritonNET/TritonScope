using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.Input;

namespace TritonScope.GUI.Controls;

/// <summary>
/// Steps a knob from the desktop panel: ◀ is one step down, ▶ one step up, and each notch of the
/// mouse wheel over the control is one step (up = ▶). With <see cref="Swipe"/> on, swiping the
/// value right turns it up. Executes <see cref="StepCommand"/> with the number of steps (+ = up);
/// <see cref="Reverse"/> flips the sign for knobs whose clockwise turn makes the shown value
/// smaller.
/// </summary>
public partial class Stepper : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<Stepper, string?>(nameof(Text));

    public static readonly StyledProperty<ICommand?> StepCommandProperty =
        AvaloniaProperty.Register<Stepper, ICommand?>(nameof(StepCommand));

    public static readonly StyledProperty<bool> ReverseProperty =
        AvaloniaProperty.Register<Stepper, bool>(nameof(Reverse));

    public static readonly StyledProperty<bool> SwipeProperty =
        AvaloniaProperty.Register<Stepper, bool>(nameof(Swipe));

    public Stepper()
    {
        InitializeComponent();
        Wheel.StepCommand = new RelayCommand<int>(Step);
    }

    /// <summary>Puts the value on a wheel that can be swiped, for fingers.</summary>
    public bool Swipe
    {
        get => GetValue(SwipeProperty);
        set => SetValue(SwipeProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public ICommand? StepCommand
    {
        get => GetValue(StepCommandProperty);
        set => SetValue(StepCommandProperty, value);
    }

    public bool Reverse
    {
        get => GetValue(ReverseProperty);
        set => SetValue(ReverseProperty, value);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double d = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        if (d != 0)
            Step(Math.Sign(d));
        e.Handled = true;
    }

    private void OnDown(object? sender, RoutedEventArgs e) => Step(-1);

    private void OnUp(object? sender, RoutedEventArgs e) => Step(1);

    private void Step(int count)
    {
        object steps = Reverse ? -count : count;
        if (StepCommand is { } command && command.CanExecute(steps))
            command.Execute(steps);
    }
}
