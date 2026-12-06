using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Farvane.BuildTools;

public sealed class Settings
{
    public bool HotkeysEnabled { get; set; } = true;

    /// <summary>Conveyor view: opacity of everything that is not a conveyor block, 0 (hidden) to 1 (solid).</summary>
    public float GhostOpacity { get; set; } = 0.25f;

    /// <summary>Outline the blocks in the way when a placement fails (toggled in game; remembered here).</summary>
    public bool MarkPlacementBlockers { get; set; }

    /// <summary>Home Grid refuses to land on other grids at the origin.</summary>
    public bool HomeClearanceCheck { get; set; } = true;

    /// <summary>Named symmetry plane sets: distances per axis in doubled cells (null = off).</summary>
    public Dictionary<string, int?[]> PlanePresets { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Action name → chord. Missing actions use <see cref="HotkeyActions.Defaults"/>; "" disables one.</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new(StringComparer.Ordinal);

    public string HotkeyFor(string action) =>
        Hotkeys.TryGetValue(action, out var chord) ? chord : HotkeyActions.Defaults[action];

    public static Settings Load(string file)
    {
        if (!File.Exists(file)) return new Settings();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file))
            ?? throw new JsonException("Expected a settings object");
        settings.Hotkeys = new Dictionary<string, string>(settings.Hotkeys ?? new(), StringComparer.Ordinal);
        settings.PlanePresets = new Dictionary<string, int?[]>(settings.PlanePresets ?? new(), StringComparer.Ordinal);
        return settings;
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, file, overwrite: true);
    }
}
