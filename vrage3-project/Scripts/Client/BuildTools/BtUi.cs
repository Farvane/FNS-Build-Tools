// FNS Build Tools (vanilla mod): building blocks for the windows, on top of the kit's FnsAvalonia. A window keeps a
// BtForm: it knows which buttons can act right now and writes the reason next to the ones that cannot
// (docs/UI_STANDARDS.md section 3).
#nullable enable
using System;
using System.Collections.Generic;
using Fns.ModUi;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Small controls shared by the windows.</summary>
internal static class BtUi
{
    /// <summary>Size of descriptions and other small text.</summary>
    public const double Small = 16;

    /// <summary>"1 block", "62 blocks".</summary>
    public static string Blocks(int count) => count + (count == 1 ? " block" : " blocks");

    public static string Hex(ColorSRGB color) => BlockFilter.Hex((color.R, color.G, color.B));

    /// <summary>A filled square in a color, clickable when <paramref name="pick"/> is given.</summary>
    public static object Swatch(string hex, double size, Action? pick = null)
    {
        object swatch = FnsAvalonia.Control("Controls.Border");
        FnsReflect.Set(swatch, "Width", size);
        FnsReflect.Set(swatch, "Height", size);
        FnsReflect.Set(swatch, "Background", FnsAvalonia.Brush(hex));
        FnsReflect.Set(swatch, "BorderBrush", FnsAvalonia.Brush(FnsTokens.TextSecondary));
        FnsReflect.Set(swatch, "BorderThickness", FnsAvalonia.Thickness(1));
        FnsAvalonia.Align(swatch, null, "Center");
        if (pick != null)
            FnsReflect.On(swatch, "PointerPressed", (_, _) => pick());

        return swatch;
    }

    /// <summary>Left-aligned wrapped text of a fixed width (without one, MaxWidth alone centers the block).</summary>
    public static object Text(string text, double width, double size = FnsTokens.BodySize, string color = FnsTokens.TextPrimary)
    {
        object block = FnsAvalonia.Text(text, size, color);
        FnsReflect.Set(block, "Width", width);
        FnsAvalonia.Align(block, "Left", "Center");
        return block;
    }

    public static object Note(string text, double width) => Text(text, width, Small, FnsTokens.TextSecondary);

    /// <summary>A label and its value on one line.</summary>
    public static object Fact(string label, string value, double width = 520) =>
        FnsAvalonia.Row(Text(label, 200, FnsTokens.BodySize, FnsTokens.TextSecondary), Text(value, width));

    public static object Section(string title)
    {
        object heading = FnsAvalonia.Heading(title);
        FnsReflect.Set(heading, "Margin", FnsAvalonia.Thickness(0, 10, 0, 0));
        return heading;
    }

    /// <summary>A combo box of plain strings.</summary>
    public static object Picker(IReadOnlyList<string> items, int index, Action<int> changed, double width)
    {
        object box = FnsAvalonia.Control("Controls.ComboBox");
        FnsReflect.Set(box, "ItemsSource", items);
        FnsReflect.Set(box, "SelectedIndex", index);
        FnsReflect.Set(box, "Width", width);
        FnsReflect.Set(box, "FontSize", FnsTokens.BodySize);
        FnsAvalonia.Align(box, null, "Center");
        FnsReflect.On(box, "SelectionChanged", (_, _) =>
        {
            if (FnsReflect.Get(box, "SelectedIndex") is int i && i >= 0)
                changed(i);
        });
        return box;
    }
}

/// <summary>An open window's buttons: runs them, reports on the feedback line, and keeps them enabled or explained.</summary>
internal sealed class BtForm
{
    private readonly FnsUi _ui;
    private readonly FnsScreen _screen;
    private readonly List<Action> _updates = new List<Action>();

    public BtForm(FnsUi ui, FnsScreen screen)
    {
        _ui = ui;
        _screen = screen;
    }

    /// <summary>Adds something to refresh after every action.</summary>
    public void OnUpdate(Action update) => _updates.Add(update);

    public void Update()
    {
        foreach (Action update in _updates)
            update();
    }

    /// <summary>
    /// A button whose result shows in the window. <paramref name="blocked"/> gives the reason it cannot act now (it is
    /// then disabled, and the reason replaces <paramref name="note"/>'s text).
    /// </summary>
    public object Button(string label, Func<string> action, Func<string?>? blocked = null, object? note = null, double width = 0)
    {
        object button = FnsAvalonia.Button(label, () => Run(action), width);
        Explain(button, blocked, note);
        return button;
    }

    /// <summary>A button whose result arrives later (a server answer).</summary>
    public object Later(string label, Action<Action<string>> start, Func<string?>? blocked = null, object? note = null)
    {
        object button = FnsAvalonia.Button(label, () =>
        {
            _screen.Feedback("Working…");
            try
            {
                start(message =>
                {
                    if (!_screen.IsOpen)
                    {
                        _ui.Toast(message);
                        return;
                    }

                    _screen.Feedback(message);
                    Update();
                });
            }
            catch (Exception error)
            {
                Failed(error);
            }
        });
        Explain(button, blocked, note);
        return button;
    }

    /// <summary>Closes the window, then acts: for anything whose result is in the world behind it.</summary>
    public object Closing(string label, Action action, Func<string?>? blocked = null, object? note = null, double width = 0)
    {
        object button = FnsAvalonia.Button(label, () =>
        {
            _screen.Close();
            action();
        }, width);
        Explain(button, blocked, note);
        return button;
    }

    public void Close() => _screen.Close();

    public void Run(Func<string> action)
    {
        try
        {
            _screen.Feedback(action());
        }
        catch (Exception error)
        {
            Failed(error);
        }

        Update();
    }

    /// <summary>Keeps a button enabled only while <paramref name="blocked"/> is null; the note shows the reason.</summary>
    public void Explain(object button, Func<string?>? blocked, object? note)
    {
        FnsAvalonia.Align(button, null, "Center");
        if (blocked == null)
            return;

        string usual = note == null ? string.Empty : FnsAvalonia.TextOf(note);
        OnUpdate(() =>
        {
            string? reason = blocked();
            FnsAvalonia.SetEnabled(button, reason == null);
            if (note != null)
                FnsAvalonia.SetText(note, reason ?? usual);
        });
    }

    private void Failed(Exception error)
    {
        if (!(error is InvalidOperationException || error is ArgumentException || error is FormatException))
            BtLog.Info("Window action failed: " + error);

        _screen.Feedback(BtLog.Describe(error), FnsTokens.Warning);
    }
}
