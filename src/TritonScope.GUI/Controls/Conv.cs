using Avalonia.Data.Converters;

namespace TritonScope.GUI.Controls;

/// <summary>Small value converters for the views.</summary>
public static class Conv
{
    /// <summary>True when the value's text equals the parameter, e.g. an enum against "Display".</summary>
    public static readonly IValueConverter Is =
        new FuncValueConverter<object?, object?, bool>((value, parameter) => value?.ToString() == parameter?.ToString());
}
