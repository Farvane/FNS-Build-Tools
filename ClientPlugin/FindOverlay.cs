using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.UI.Shared.Extensions;

namespace Farvane.BuildTools;

/// <summary>
/// Find blocks: matching blocks stay solid (functional ones highlighted cyan, armour outlined), everything else
/// is a ghost. Matches can be added to the naming selection. Covers the target grid's ship group.
/// </summary>
internal sealed class FindOverlay : Overlay
{
    private const int MaxOutlines = 400;
    private readonly FindMode _mode;
    private readonly string _query;
    private readonly IReadOnlyList<(byte R, byte G, byte B)> _palette;

    public FindOverlay(CubeGridComponent root, FindMode mode, string query, IReadOnlyList<(byte R, byte G, byte B)> palette) : base(root)
    {
        _mode = mode;
        _query = query;
        _palette = palette;
    }

    public override string Name => "Find blocks";

    /// <summary>Every match of the last computation (for repaint).</summary>
    public List<CubeBlockComponent> Matched { get; } = new();

    /// <summary>Functional matches of the last computation, for the naming selection.</summary>
    public List<(Entity Entity, FunctionalBlockComponent Component, Entity Grid, BoundingBoxI Cells)> Functional { get; } = new();

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var matched = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
        var frame = new OverlayFrame
        {
            BlockLook = block => matched.Contains(block) ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
        };
        Functional.Clear();
        Matched.Clear();
        var types = new List<string>();
        var unpainted = 0;
        var outlines = 0;
        foreach (var grid in grids)
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is null) continue;
            var name = BlockCatalog.NameOf(block);
            bool hit;
            switch (_mode)
            {
                case FindMode.Type:
                    hit = BlockFilter.MatchesWords(_query, name, DisplayName(block));
                    break;
                case FindMode.Name:
                    hit = block is FunctionalBlockComponent f && BlockFilter.MatchesWords(_query, f.DisplayName.RawText);
                    break;
                default:
                    if (Paint(block) is not { } paint)
                    {
                        unpainted++;
                        hit = false;
                        break;
                    }
                    hit = _mode == FindMode.Colour ? _palette.Count > 0 && BlockFilter.Near(paint, _palette[0]) : !BlockFilter.NearAny(paint, _palette);
                    break;
            }
            if (!hit) continue;
            matched.Add(block);
            Matched.Add(block);
            types.Add(name);
            if (block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable target)
                frame.Highlights.Add((target, Palette.Steady(Palette.Cyan)));
            else if (outlines++ < MaxOutlines)
                frame.DrawingFor(grid).Boxes.Add((block.AABB, Palette.Cyan, 2f));
            if (block is FunctionalBlockComponent functional)
                Functional.Add((block.Entity, functional, grid.Entity, block.AABB));
        }
        var what = _mode switch
        {
            FindMode.Type => "type \"" + _query + "\"",
            FindMode.Name => "name \"" + _query + "\"",
            FindMode.Colour => "paint " + (_palette.Count > 0 ? BlockFilter.Hex(_palette[0]) : "?"),
            _ => "paint off the palette (" + _palette.Count + " colours)",
        };
        frame.Issues = _mode == FindMode.OffPalette ? matched.Count : null;
        frame.Summary = what + ": " + BlockFilter.Summarize(types) +
            (unpainted > 0 && _mode is FindMode.Colour or FindMode.OffPalette ? "; " + unpainted + " unpainted blocks skipped" : "");
        return frame;
    }

    private static string? DisplayName(CubeBlockComponent block)
    {
        try
        {
            return block.Definition.LocalizableBlockTypeDisplayName.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The block's paint as sRGB bytes, converted the way FNS Paint Color Picker does (ColorHSV.ToAvalonia).</summary>
    public static (byte R, byte G, byte B)? Paint(CubeBlockComponent block)
    {
        if (block.Color is not { } hsv) return null;
        var c = hsv.ToAvalonia();
        return (c.R, c.G, c.B);
    }
}

internal sealed partial class InspectTools
{
    /// <summary>Set by the plugin: adds found functional blocks to the naming selection.</summary>
    public Func<IEnumerable<(Entity, FunctionalBlockComponent, Entity, BoundingBoxI)>, int>? AddToSelection { get; set; }

    /// <summary>Set by the plugin: the Pulsar data folder holding each plugin's settings (for Paint Color Picker presets).</summary>
    public string? DataFolder { get; set; }

    public string Find(FindMode mode, string query) => FindFor(TargetGrid(), mode, query);

    internal string FindFor(CubeGridComponent grid, FindMode mode, string query)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) throw new InvalidOperationException(mode switch
        {
            FindMode.Colour => "Type a colour as #RRGGBB",
            FindMode.OffPalette => "Type a Paint Color Picker preset name or a list of #RRGGBB colours",
            _ => "Type what to look for",
        });
        var palette = new List<(byte R, byte G, byte B)>();
        if (mode == FindMode.Colour)
        {
            if (!BlockFilter.TryParseHex(query, out var c)) throw new InvalidOperationException("Type the colour as #RRGGBB");
            palette.Add(c);
        }
        else if (mode == FindMode.OffPalette)
        {
            palette = ResolvePalette(query);
            LastPalette = query;
        }
        return _overlays.Start(new FindOverlay(grid, mode, query, palette)) + ". Live until turned off";
    }

    /// <summary>The palette of the last off-palette find (a preset name or #RRGGBB list), for preflight and snap.</summary>
    public string? LastPalette { get; set; }

    /// <summary>A list of #RRGGBB colours, or else the colours of the Paint Color Picker preset of that name.</summary>
    internal List<(byte R, byte G, byte B)> ResolvePalette(string query)
    {
        var palette = BlockFilter.ParseHexList(query);
        return palette.Count > 0 ? palette : PaintPickerPreset(query.Trim());
    }

    public string SelectFound()
    {
        var find = _overlays.CurrentAs<FindOverlay>() ?? throw new InvalidOperationException("Find blocks first");
        if (find.Functional.Count == 0) throw new InvalidOperationException("No functional blocks among the matches (only those can be named)");
        var add = AddToSelection ?? throw new InvalidOperationException("Naming selection is unavailable");
        var added = add(find.Functional.Select(f => (f.Entity, f.Component, f.Grid, f.Cells)));
        return added + " block(s) added to the naming selection. Open the naming window to name them";
    }

    /// <summary>Colours of a preset saved in FNS Paint Color Picker (its settings.json, "Presets": name → ["#RRGGBB", ...]).</summary>
    internal List<(byte R, byte G, byte B)> PaintPickerPreset(string name)
    {
        var file = DataFolder is null ? null : Path.Combine(DataFolder, "FNSPaintColorPicker", "settings.json");
        if (file is null || !File.Exists(file))
            throw new InvalidOperationException("FNS Paint Color Picker settings not found; type the palette as #RRGGBB colours instead");
        using var document = JsonDocument.Parse(File.ReadAllText(file));
        if (!document.RootElement.TryGetProperty("Presets", out var presets) || presets.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("No Paint Color Picker presets saved");
        foreach (var preset in presets.EnumerateObject())
        {
            if (!string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            var colors = preset.Value.EnumerateArray().Select(e => e.GetString()).Where(s => s is not null)
                .Select(s => BlockFilter.TryParseHex(s, out var c) ? c : ((byte, byte, byte)?)null).Where(c => c is not null).Select(c => c!.Value).ToList();
            if (colors.Count == 0) throw new InvalidOperationException("Preset " + preset.Name + " has no colours");
            return colors;
        }
        throw new InvalidOperationException("No Paint Color Picker preset named " + name + ". Saved: " +
            string.Join(", ", presets.EnumerateObject().Select(p => p.Name)));
    }
}
