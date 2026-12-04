using System;

namespace TritonScope.GUI.ViewModels;

/// <summary>The menu shown in the right-hand panel of the screen.</summary>
public enum ScopeMenu
{
    None,
    Ch1, Ch2, Math, Ref,
    ChannelFilter,
    Horizontal, Trigger, TriggerSetUp,
    Measure, Acquire, Storage, Cursor, Display, Utility,
}

/// <summary>How a menu cell is drawn, matching the styles seen on the scope.</summary>
public enum MenuCellKind
{
    /// <summary>Nothing in the cell.</summary>
    Empty,
    /// <summary>Label on top, the current choice in a dark inset well (pressing cycles the choices).</summary>
    Well,
    /// <summary>Label on top, the value in a white box (on/off settings, Coarse/Fine).</summary>
    Box,
    /// <summary>Label on top, a white box with the turn-the-knob symbol, the value under it.</summary>
    Knob,
    /// <summary>Just a label, centred: opens a sub-menu or runs an action.</summary>
    Label,
    /// <summary>A white box with text: an action button inside a menu.</summary>
    ActionBox,
    /// <summary>"1/2" with a big down arrow: next page.</summary>
    PageDown,
    /// <summary>A big up arrow with "2/2": previous page.</summary>
    PageUp,
    /// <summary>The return arrow: back to the parent menu.</summary>
    Back,
}

public sealed record MenuCell(MenuCellKind Kind, string Label = "", string Value = "", Action? Press = null)
{
    public static readonly MenuCell Empty = new(MenuCellKind.Empty);
}

public sealed record MenuPage(string Title, MenuCell[] Cells);
