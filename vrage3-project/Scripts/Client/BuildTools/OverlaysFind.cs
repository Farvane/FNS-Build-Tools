// FNS Build Tools (vanilla mod): find blocks and snapshot diff. Ports of the plugin's FindOverlay.cs and SnapshotOverlay.cs;
// the matching and comparing are Shared/BlockFilter.cs and Shared/SnapshotDiff.cs.
#nullable enable
using System;
using System.Collections.Generic;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Find blocks: matching blocks stay solid (highlighted cyan, armour outlined), everything else is a ghost. Covers the ship group.</summary>
internal sealed class FindOverlay : Overlay
{
    private const int MaxOutlines = 400;

    private readonly FindMode _mode;
    private readonly string _query;
    private readonly List<(byte R, byte G, byte B)> _palette;

    public FindOverlay(GridRef root, FindMode mode, string query, List<(byte R, byte G, byte B)> palette)
        : base(root)
    {
        _mode = mode;
        _query = query;
        _palette = palette;
    }

    public override string Name => "Find blocks";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Cyan, "Matches"),
    };

    /// <summary>Every match of the last computation (for repaint and the naming selection).</summary>
    public List<(GridRef Grid, object Block)> Matched { get; } = new List<(GridRef, object)>();

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        var matched = new HashSet<object>(ReferenceEqualityComparer.Instance);
        OverlayFrame frame = OverlayFrame.Ghosting(matched.Contains);
        Matched.Clear();
        var types = new List<string>();
        int unpainted = 0;
        foreach (GridRef grid in grids)
        {
            foreach (object block in grid.Blocks())
            {
                string name = BlockInfo.NameOf(block);
                bool hit;
                if (_mode == FindMode.Type)
                {
                    hit = BlockFilter.MatchesWords(_query, name, Rf.TryGetValue(BlockInfo.DefinitionOf(block), "LocalizableBlockTypeDisplayName")?.ToString());
                }
                else if (_mode == FindMode.Name)
                {
                    hit = BlockInfo.IsFunctional(block) && BlockFilter.MatchesWords(_query, BlockInfo.CustomName(block), BlockInfo.ShownName(block));
                }
                else if (PaintMath.Session.Of(block) is { } paint)
                {
                    hit = _mode == FindMode.Colour ? _palette.Count > 0 && BlockFilter.Near(paint, _palette[0]) : !BlockFilter.NearAny(paint, _palette);
                }
                else
                {
                    unpainted++;
                    hit = false;
                }

                if (!hit)
                    continue;

                matched.Add(block);
                Matched.Add((grid, block));
                types.Add(BlockInfo.TypeName(block));
                if (frame.Boxes.Count < MaxOutlines || BlockInfo.HasModel(block))
                    frame.Mark(grid, block, Palette.Cyan);
            }
        }

        bool byPaint = _mode == FindMode.Colour || _mode == FindMode.OffPalette;
        string what = _mode == FindMode.Type ? "type \"" + _query + "\""
            : _mode == FindMode.Name ? "name \"" + _query + "\""
            : _mode == FindMode.Colour ? "paint " + (_palette.Count > 0 ? BlockFilter.Hex(_palette[0]) : "?")
            : "paint not on the palette (" + _palette.Count + (_palette.Count == 1 ? " color)" : " colors)");
        frame.Issues = _mode == FindMode.OffPalette ? matched.Count : null;
        frame.Summary = what + ": " + BlockFilter.Summarize(types) + (unpainted > 0 && byPaint ? "; " + unpainted + " unpainted blocks skipped" : string.Empty);
        return frame;
    }
}

/// <summary>
/// Snapshot diff: compares the grid with the snapshot saved under its name. Added blocks green, replaced or turned ones
/// yellow, repainted ones cyan, removed ones outlined red; the rest ghost.
/// </summary>
internal sealed class SnapshotOverlay : Overlay
{
    private const int MaxRemovedOutlines = 400;

    private readonly SnapshotFile _snapshot;

    public SnapshotOverlay(GridRef root, SnapshotFile snapshot)
        : base(root) => _snapshot = snapshot;

    public override string Name => "Changes since snapshot";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Green, "Added"),
        (Palette.Red, "Removed"),
        (Palette.Yellow, "Replaced or turned"),
        (Palette.Cyan, "Repainted"),
    };

    public override bool IncludeGroup => false;

    public static SnapBlock Snap(object block)
    {
        IntegerOrientation o = BlockInfo.Orientation(block);
        return new SnapBlock(BlockInfo.NameOf(block), BlockInfo.Box(block), (int)o.Forward, (int)o.Up,
            PaintMath.Session.Of(block) is { } paint ? BlockFilter.Hex(paint) : null);
    }

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        var byBox = new Dictionary<CellBox, object>();
        var now = new List<SnapBlock>();
        foreach (object block in grid.Blocks())
        {
            byBox[BlockInfo.Box(block)] = block;
            now.Add(Snap(block));
        }

        List<DiffEntry> diff = SnapshotDiff.Compare(_snapshot.Blocks, now);
        var changed = new HashSet<object>(ReferenceEqualityComparer.Instance);
        OverlayFrame frame = OverlayFrame.Ghosting(changed.Contains);
        frame.Issues = diff.Count;
        int removed = 0;
        foreach (DiffEntry entry in diff)
        {
            if (entry.Kind == DiffKind.Removed)
            {
                if (removed++ < MaxRemovedOutlines)
                    frame.Boxes.Add((grid, entry.Block.Box, Palette.Red, 2f));

                continue;
            }

            if (!byBox.TryGetValue(entry.Block.Box, out object? block))
                continue;

            changed.Add(block);
            frame.Mark(grid, block, entry.Kind == DiffKind.Added ? Palette.Green : entry.Kind == DiffKind.Replaced ? Palette.Yellow : Palette.Cyan);
        }

        frame.Summary = (diff.Count == 0 ? "no changes" : SnapshotDiff.Describe(diff)) + " since " + _snapshot.TakenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) +
            (removed > MaxRemovedOutlines ? " (" + MaxRemovedOutlines + " removed outlined)" : string.Empty);
        return frame;
    }
}
