using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// Snapshot diff: compares the target grid with the snapshot saved under its name. Added blocks are highlighted
/// green, replaced or turned ones yellow, repainted ones cyan, and removed ones outlined red; the rest ghost.
/// </summary>
internal sealed class SnapshotOverlay : Overlay
{
    private const int MaxRemovedOutlines = 400;
    private readonly SnapshotFile _snapshot;

    public SnapshotOverlay(CubeGridComponent root, SnapshotFile snapshot) : base(root) => _snapshot = snapshot;

    public override string Name => "Snapshot diff";
    public override bool IncludeGroup => false;

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var blocks = BlockCatalog.AllBlocks(grid);
        var byBox = new Dictionary<CellBox, CubeBlockComponent>();
        foreach (var b in blocks) byBox[BlockCatalog.Box(b.AABB)] = b;
        var diff = SnapshotDiff.Compare(_snapshot.Blocks, blocks.Select(InspectTools.Snap).ToList());
        var changed = new Dictionary<CubeBlockComponent, DiffKind>(ReferenceEqualityComparer.Instance);
        var frame = new OverlayFrame
        {
            BlockLook = block => changed.ContainsKey(block) ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
            Issues = diff.Count,
        };
        var drawing = frame.DrawingFor(grid);
        var removed = 0;
        foreach (var entry in diff)
        {
            var box = entry.Block.Box;
            if (entry.Kind == DiffKind.Removed)
            {
                if (removed++ < MaxRemovedOutlines)
                    drawing.Boxes.Add((new BoundingBoxI(new Vector3I(box.MinX, box.MinY, box.MinZ), new Vector3I(box.MaxX, box.MaxY, box.MaxZ)), Palette.Red, 2f));
                continue;
            }
            if (!byBox.TryGetValue(box, out var block)) continue;
            changed[block] = entry.Kind;
            var color = entry.Kind switch { DiffKind.Added => Palette.Green, DiffKind.Replaced => Palette.Yellow, _ => Palette.Cyan };
            if (block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable target) frame.Highlights.Add((target, Palette.Steady(color)));
            else drawing.Boxes.Add((block.AABB, color, 2f));
        }
        frame.Summary = SnapshotDiff.Describe(diff) + " since " + _snapshot.TakenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") +
            (removed > MaxRemovedOutlines ? " (" + MaxRemovedOutlines + " removed outlined)" : "");
        return frame;
    }
}

internal sealed partial class InspectTools
{
    /// <summary>Set by the plugin: folder for grid snapshots (in the plugin's settings folder).</summary>
    public string? SnapshotFolder { get; set; }

    internal static SnapBlock Snap(CubeBlockComponent block)
    {
        var o = block.BlockOrientation;
        var paint = FindOverlay.Paint(block) is { } p ? BlockFilter.Hex(p) : null;
        return new SnapBlock(BlockCatalog.NameOf(block), BlockCatalog.Box(block.AABB), (int)o.Forward, (int)o.Up, paint);
    }

    private string SnapshotPath(string grid)
    {
        var folder = SnapshotFolder ?? throw new InvalidOperationException("The settings folder is unavailable, so snapshots cannot be saved");
        return Path.Combine(folder, SnapshotDiff.FileName(grid));
    }

    private static string GridName(CubeGridComponent grid)
    {
        var name = grid.DisplayName.ToString();
        return string.IsNullOrWhiteSpace(name) ? "Grid" : name.Trim();
    }

    /// <summary>Saves the looked-at grid's blocks under its name (replacing an older snapshot of that name).</summary>
    public string TakeSnapshot() => TakeSnapshotFor(TargetGrid());

    internal string TakeSnapshotFor(CubeGridComponent grid)
    {
        var name = GridName(grid);
        var blocks = BlockCatalog.AllBlocks(grid).Select(Snap).ToList();
        var path = SnapshotPath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var replaced = File.Exists(path);
        File.WriteAllText(path, SnapshotDiff.Serialize(new SnapshotFile(1, name, DateTime.UtcNow, blocks)));
        var others = CountGridsNamed(grid, name);
        return "Snapshot of \"" + name + "\" saved (" + blocks.Count + " blocks)" + (replaced ? ", replacing the older one" : "") +
            (others > 0 ? ". Warning: " + others + " other grid(s) nearby share this name; rename the grid to keep snapshots apart" : "");
    }

    /// <summary>Shows what changed on the looked-at grid since its snapshot.</summary>
    public string ToggleSnapshotDiff()
    {
        if (_overlays.Current is SnapshotOverlay) return _overlays.Stop();
        return SnapshotDiffFor(TargetGrid());
    }

    internal string SnapshotDiffFor(CubeGridComponent grid)
    {
        var name = GridName(grid);
        var path = SnapshotPath(name);
        if (!File.Exists(path)) throw new InvalidOperationException("No snapshot of \"" + name + "\" yet. Take one first");
        var snapshot = SnapshotDiff.Deserialize(File.ReadAllText(path)) ?? throw new InvalidOperationException("The snapshot of \"" + name + "\" could not be read");
        return _overlays.Start(new SnapshotOverlay(grid, snapshot));
    }

    private static int CountGridsNamed(CubeGridComponent grid, string name)
    {
        try
        {
            return grid.Entity.GetSession().GetEntitiesOfType<CubeGridComponent>()
                .Count(e => e.TryGet<CubeGridComponent>(default) is { } g && !ReferenceEquals(g, grid) && GridName(g) == name);
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
