// FNS Build Tools (vanilla mod): the panel at the top left while a view is on: its name, what it found, what its colors
// mean and how to turn it off. The windows that start a view cover the ship, so they close, and this stays. It is a child
// of the game's HUD screen (found through SharedUIComponent), takes no clicks, and follows the HUD when the game swaps it.
#nullable enable
using System;
using System.Collections.Generic;
using Fns.ModUi;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Shows the running view's color key on the HUD (UI thread).</summary>
internal sealed class BtLegend
{
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(250);

    private readonly Overlays _overlays;
    private object? _host;
    private object? _panel;
    private object? _finding;
    private Overlay? _shown;
    private DateTime _next;
    private bool _failed;

    public BtLegend(Overlays overlays) => _overlays = overlays;

    /// <summary>True while the panel is on the HUD.</summary>
    public bool Attached => _panel != null;

    public void Tick(FnsUi ui)
    {
        if (_failed || DateTime.UtcNow < _next)
            return;

        _next = DateTime.UtcNow + Every;
        try
        {
            if (_overlays.Current is not { } view)
            {
                Remove();
                return;
            }

            // While a window is open the top screen is not the HUD: the panel stays on the one it is on.
            object? hud = HudPanel(ui) ?? _host;
            if (hud != null && (!ReferenceEquals(hud, _host) || !ReferenceEquals(view, _shown)))
            {
                Remove();
                _panel = Build(view);
                FnsAvalonia.Add(hud, _panel);
                _host = hud;
                _shown = view;
            }

            if (_finding != null)
                FnsAvalonia.SetText(_finding, _overlays.Finding);
        }
        catch (Exception error)
        {
            // The views themselves still work; their results show as toasts.
            _failed = true;
            BtLog.Info("Color key panel unavailable in this game build: " + error);
            Remove();
        }
    }

    public void Remove()
    {
        if (_panel != null && _host != null)
        {
            try
            {
                FnsReflect.Call(FnsReflect.Get(_host, "Children")!, "Remove", _panel);
            }
            catch (Exception)
            {
                // The HUD it was on is already gone.
            }
        }

        _host = null;
        _panel = null;
        _finding = null;
        _shown = null;
    }

    /// <summary>The outermost panel of the HUD screen on top, or null when the top screen is not the HUD.</summary>
    private static object? HudPanel(FnsUi ui)
    {
        object? shared = ui.SharedUi();
        object? at = shared == null ? null : FnsReflect.Call(shared, "TryGetTopScreen");
        if (at?.GetType().Namespace?.StartsWith("Keen.Game2.Client.UI.HUD", StringComparison.Ordinal) != true)
            return null;

        // The panel is inside the HUD control's template, so walk what is drawn: one child at a time down to a panel.
        Type panel = FnsReflect.Avalonia("Avalonia.Controls.Panel");
        Type visuals = FnsReflect.Avalonia("Avalonia.VisualTree.VisualExtensions");
        for (int depth = 0; at != null && depth < 8; depth++)
        {
            if (panel.IsInstanceOfType(at))
                return at;

            object? child = null;
            if (FnsReflect.CallStatic(visuals, "GetVisualChildren", at) is System.Collections.IEnumerable children)
                foreach (object? c in children)
                    child ??= c;

            at = child;
        }

        return null;
    }

    private object Build(Overlay view)
    {
        object stack = FnsAvalonia.Stack();
        FnsReflect.Set(stack, "Spacing", 6.0);
        FnsAvalonia.Add(stack, FnsAvalonia.Text(view.Name, FnsTokens.HeadingSize));
        _finding = FnsAvalonia.Text(_overlays.Finding, 16);
        FnsAvalonia.Add(stack, _finding);
        foreach ((ColorSRGB color, string text) in view.Legend)
        {
            object swatch = BtUi.Swatch(BtUi.Hex(color), 16);
            object label = FnsAvalonia.Text(text, 16);
            FnsReflect.Set(label, "MaxWidth", 320.0);
            FnsAvalonia.Add(stack, FnsAvalonia.Row(swatch, label));
        }

        FnsAvalonia.Add(stack, FnsAvalonia.Text("Turn off: radial, Inspect, View off", 16, FnsTokens.TextSecondary));

        object border = FnsAvalonia.Control("Controls.Border");
        FnsReflect.Set(border, "Background", FnsAvalonia.Brush("#D0171F27"));
        FnsReflect.Set(border, "BorderBrush", FnsAvalonia.Brush(FnsTokens.PanelBorder));
        FnsReflect.Set(border, "BorderThickness", FnsAvalonia.Thickness(1));
        FnsReflect.Set(border, "Padding", FnsAvalonia.Thickness(14));
        FnsReflect.Set(border, "Margin", FnsAvalonia.Thickness(28, 110, 0, 0));
        FnsReflect.Set(border, "Width", 400.0);
        FnsReflect.Set(border, "IsHitTestVisible", false);
        FnsAvalonia.Align(border, "Left", "Top");
        FnsReflect.Set(border, "Child", stack);

        // In a grid with rows and columns a child sits in the first cell: span them all.
        Type grid = FnsReflect.Avalonia("Avalonia.Controls.Grid");
        FnsReflect.CallStatic(grid, "SetColumnSpan", border, 100);
        FnsReflect.CallStatic(grid, "SetRowSpan", border, 100);
        return border;
    }
}
