// FNS mod UI kit: key chords ("Ctrl+Alt+F3"), as in docs/UI_STANDARDS.md section 5. Modifiers must match
// exactly, so Ctrl+Alt+F3 does not fire for Ctrl+Alt+Shift+F3. The keyboard device comes from VRage.Input's
// InputDeviceManager by reflection; the keys themselves (KeyboardInputs) are typed.
#nullable enable
using System;
using System.Reflection;
using Keen.VRage.Core.Input;

namespace Fns.ModUi;

/// <summary>A parsed key chord with its own press edge.</summary>
public sealed class FnsChord
{
    private readonly DigitalInput _key;
    private bool _wasDown;

    private FnsChord(string text, bool ctrl, bool alt, bool shift, DigitalInput key)
    {
        Text = text;
        Ctrl = ctrl;
        Alt = alt;
        Shift = shift;
        _key = key;
    }

    /// <summary>The chord as written.</summary>
    public string Text { get; }

    /// <summary>Needs Ctrl.</summary>
    public bool Ctrl { get; }

    /// <summary>Needs Alt.</summary>
    public bool Alt { get; }

    /// <summary>Needs Shift.</summary>
    public bool Shift { get; }

    /// <summary>Parses "Ctrl+Alt+F3" (key names as KeyboardInputs fields: F3, Insert, OemSemicolon...); "" or null = none.</summary>
    public static FnsChord? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        bool ctrl = false, alt = false, shift = false;
        string? keyName = null;
        foreach (string raw in text.Split('+'))
        {
            string part = raw.Trim();
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || part.Equals("Control", StringComparison.OrdinalIgnoreCase))
                ctrl = true;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                alt = true;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                shift = true;
            else if (part.Length > 0)
                keyName = part;
        }

        FieldInfo? field = keyName == null ? null
            : typeof(KeyboardInputs).GetField(keyName, BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase);
        if (field?.GetValue(null) is not DigitalInput key)
            throw new FormatException("unknown key in chord '" + text + "'");

        return new FnsChord(text, ctrl, alt, shift, key);
    }

    /// <summary>
    /// The chord held right now ("Ctrl+Alt+F3"), or null while no key other than Ctrl, Alt and Shift is down. For a
    /// "press the new keys" control: poll it each frame, starting once it has been null (the click or key that opened it).
    /// </summary>
    public static string? Held(FnsUi ui)
    {
        if (ui.Keyboard is not { } keyboard)
            return null;

        foreach (FieldInfo field in typeof(KeyboardInputs).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            string name = field.Name;
            if (name.IndexOf("Control", StringComparison.Ordinal) >= 0 || name.IndexOf("Ctrl", StringComparison.Ordinal) >= 0
                || name.IndexOf("Alt", StringComparison.Ordinal) >= 0 || name.IndexOf("Shift", StringComparison.Ordinal) >= 0
                || name.IndexOf("Win", StringComparison.Ordinal) >= 0 || name == "Escape")
                continue;

            if (field.GetValue(null) is DigitalInput key && key.IsActive(keyboard))
                return (KeyboardInputs.Control.IsActive(keyboard) ? "Ctrl+" : string.Empty) + (KeyboardInputs.Alt.IsActive(keyboard) ? "Alt+" : string.Empty)
                    + (KeyboardInputs.Shift.IsActive(keyboard) ? "Shift+" : string.Empty) + name;
        }

        return null;
    }

    /// <summary>True once per press (the frame the chord goes down).</summary>
    public bool Pressed(FnsUi ui)
    {
        IInputDevice? keyboard = ui.Keyboard;
        bool down = keyboard != null && _key.IsActive(keyboard)
            && KeyboardInputs.Control.IsActive(keyboard) == Ctrl
            && KeyboardInputs.Alt.IsActive(keyboard) == Alt
            && KeyboardInputs.Shift.IsActive(keyboard) == Shift;
        bool pressed = down && !_wasDown;
        _wasDown = down;
        return pressed;
    }
}
