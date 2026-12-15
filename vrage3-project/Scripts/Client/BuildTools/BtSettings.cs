// FNS Build Tools (vanilla mod): settings.json in %AppData%\SpaceEngineers2\FNS\BuildTools. Keeps the plugin's names
// (GhostOpacity, HomeClearanceCheck, PlanePresets), so its plane presets can be copied over; the mod has one hotkey (the
// radial, menu-first) instead of the plugin's Hotkeys table, plus debug logging and two test switches. Written through a
// temporary file; a file that does not load is never overwritten.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Farvane.BuildTools.Mod;

/// <summary>Settings; change a Clone() and save it.</summary>
internal sealed class BtSettings
{
    /// <summary>The tool's one default chord (FNS-Dev-MCP docs/UI_STANDARDS.md registry).</summary>
    public const string DefaultHotkey = "Ctrl+Alt+F3";

    /// <summary>
    /// Adds or removes the aimed block while naming selection mode is on; does nothing otherwise. An owner-approved
    /// exception (2026-12-15) to UI_STANDARDS section 5, which leaves further keys unbound by default.
    /// </summary>
    public const string DefaultSelectKey = "Insert";

    public const int MaxPresetNameLength = 40;

    /// <summary>Opens the radial; "" turns it off.</summary>
    public string Hotkey { get; set; } = DefaultHotkey;

    /// <summary>Naming selection mode's key; "" turns it off.</summary>
    public string SelectKey { get; set; } = DefaultSelectKey;

    /// <summary>The last off-palette find's palette (a preset name or #RRGGBB list), for preflight and snap.</summary>
    public string LastPalette { get; set; } = string.Empty;

    /// <summary>Overlays: opacity of ghosted blocks, 0 (hidden) to 1 (solid).</summary>
    public float GhostOpacity { get; set; } = 0.25f;

    /// <summary>Home Grid refuses to land on other grids at the origin.</summary>
    public bool HomeClearanceCheck { get; set; } = true;

    /// <summary>Named symmetry plane sets: distances per axis in doubled cells (null = off).</summary>
    public SortedDictionary<string, int?[]> PlanePresets { get; } = new SortedDictionary<string, int?[]>(StringComparer.OrdinalIgnoreCase);

    public bool DebugLogging { get; set; }

    /// <summary>Test switch: run even when the Build Tools Pulsar plugin is loaded.</summary>
    public bool IgnorePlugin { get; set; }

    /// <summary>Test switch: exercise the tools once after a world loads and log PASS/FAIL lines.</summary>
    public bool SelfTest { get; set; }

    public static string DefaultFile() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "FNS", "BuildTools", "settings.json");

    public static BtSettings Load(string file)
    {
        var s = new BtSettings();
        if (!File.Exists(file))
            return s;

        if (MiniJson.Parse(File.ReadAllText(file)) is not Dictionary<string, object?> root)
            throw new FormatException("Expected a settings object");

        if (MiniJson.Member(root, "Hotkey") is string hotkey)
            s.Hotkey = hotkey.Trim();

        if (MiniJson.Member(root, "SelectKey") is string selectKey)
            s.SelectKey = selectKey.Trim();

        if (MiniJson.Member(root, "LastPalette") is string palette)
            s.LastPalette = palette.Trim();

        if (MiniJson.Member(root, "GhostOpacity") is double ghost && double.IsFinite(ghost))
            s.GhostOpacity = (float)Math.Clamp(ghost, 0, 1);

        if (MiniJson.Member(root, "HomeClearanceCheck") is bool clearance)
            s.HomeClearanceCheck = clearance;

        if (MiniJson.Member(root, "DebugLogging") is bool debug)
            s.DebugLogging = debug;

        if (MiniJson.Member(root, "IgnorePlugin") is bool ignore)
            s.IgnorePlugin = ignore;

        if (MiniJson.Member(root, "SelfTest") is bool selfTest)
            s.SelfTest = selfTest;

        if (MiniJson.Member(root, "PlanePresets") is Dictionary<string, object?> presets)
        {
            foreach (KeyValuePair<string, object?> preset in presets)
            {
                string name = NormalizeName(preset.Key);
                if (name.Length == 0 || preset.Value is not List<object?> values || values.Count != 3)
                    continue;

                var planes = new int?[3];
                for (int axis = 0; axis < 3; axis++)
                    planes[axis] = values[axis] is double d ? (int)d : null;

                s.PlanePresets[name] = planes;
            }
        }

        return s;
    }

    public void Save(string file)
    {
        var w = new MiniJsonWriter();
        w.Begin();
        w.String("Hotkey", Hotkey);
        w.String("SelectKey", SelectKey);
        w.String("LastPalette", LastPalette);
        w.Number("GhostOpacity", GhostOpacity);
        w.Bool("HomeClearanceCheck", HomeClearanceCheck);
        w.Name("PlanePresets");
        w.Begin();
        foreach (KeyValuePair<string, int?[]> preset in PlanePresets)
            w.Raw(preset.Key, "[" + Plane(preset.Value[0]) + ", " + Plane(preset.Value[1]) + ", " + Plane(preset.Value[2]) + "]");

        w.End();
        w.Bool("DebugLogging", DebugLogging);
        if (IgnorePlugin)
            w.Bool("IgnorePlugin", IgnorePlugin);

        if (SelfTest)
            w.Bool("SelfTest", SelfTest);

        w.End();
        string? directory = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string temporary = file + ".tmp";
        File.WriteAllText(temporary, w.ToString());
        File.Move(temporary, file, true);
    }

    public BtSettings Clone()
    {
        var copy = new BtSettings
        {
            Hotkey = Hotkey,
            SelectKey = SelectKey,
            LastPalette = LastPalette,
            GhostOpacity = GhostOpacity,
            HomeClearanceCheck = HomeClearanceCheck,
            DebugLogging = DebugLogging,
            IgnorePlugin = IgnorePlugin,
            SelfTest = SelfTest,
        };
        foreach (KeyValuePair<string, int?[]> preset in PlanePresets)
            copy.PlanePresets[preset.Key] = (int?[])preset.Value.Clone();

        return copy;
    }

    public static string NormalizeName(string? name)
    {
        string trimmed = string.Join(" ", (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return trimmed.Length > MaxPresetNameLength ? trimmed.Substring(0, MaxPresetNameLength) : trimmed;
    }

    private static string Plane(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null";
}
