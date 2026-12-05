using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// Conveyor path trace between two marked blocks: the shortest chain of blocks whose ports link (same grid) is
/// highlighted and everything else ghosts. Without a route it says why: different networks (both shown), or the
/// same network through a connector, piston or rotor (a link the per-grid port check cannot follow).
/// </summary>
internal sealed class TraceOverlay : Overlay
{
    private readonly CubeBlockComponent _a;
    private readonly CubeBlockComponent _b;

    public TraceOverlay(CubeGridComponent root, CubeBlockComponent a, CubeBlockComponent b) : base(root)
    {
        _a = a;
        _b = b;
    }

    public override string Name => "Conveyor trace";

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var scans = ConveyorScan.Scan(grids);
        var keep = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance) { _a, _b };
        var frame = new OverlayFrame
        {
            BlockLook = block => keep.Contains(block) ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
        };
        var (scanA, ia) = Locate(scans, _a);
        var (scanB, ib) = Locate(scans, _b);
        Label(frame, scanA?.Grid ?? _a.Grid, _a, "A", Palette.Green);
        Label(frame, scanB?.Grid ?? _b.Grid, _b, "B", Palette.Magenta);
        if (scanA is null || scanB is null)
        {
            frame.Summary = (scanA is null ? "A (" + BlockCatalog.NameOf(_a) + ")" : "B (" + BlockCatalog.NameOf(_b) + ")") +
                " has no conveyor ports";
            return frame;
        }
        var netA = scanA.Info[ia].Network;
        var netB = scanB.Info[ib].Network;
        if (ReferenceEquals(scanA, scanB))
        {
            var links = ConveyorAnalysis.Links(scanA.Info, scanA.Ports, scanA.Verdicts, scanA.Partners);
            if (ConveyorAnalysis.Route(scanA.Blocks.Count, links, ia, ib) is { } route)
            {
                foreach (var i in route)
                {
                    keep.Add(scanA.Blocks[i]);
                    if (scanA.Renders[i] is IHighlightable target) frame.Highlights.Add((target, Palette.Steady(Palette.Yellow)));
                }
                var via = route.Skip(1).Take(route.Count - 2).Select(i => BlockCatalog.NameOf(scanA.Blocks[i])).ToList();
                frame.Summary = "Route of " + route.Count + " blocks from A to B" + (via.Count > 0 ? " via " + BlockFilter.Summarize(via).Split(": ", 2).Last() : "");
                return frame;
            }
        }
        // No drawable route: show both networks.
        ShowNetwork(frame, scans, netA, Palette.Networks[0], keep);
        if (netB != netA) ShowNetwork(frame, scans, netB, Palette.Networks[1], keep);
        frame.Summary = netA == netB
            ? "A and B are on one network, linked through a connector, piston or rotor; the route is not drawn across grids"
            : "Not connected: A's network (" + Count(scans, netA) + " blocks, blue) and B's network (" + Count(scans, netB) + " blocks, orange) do not meet";
        return frame;
    }

    private static (ConveyorGrid? Scan, int Index) Locate(List<ConveyorGrid> scans, CubeBlockComponent block)
    {
        foreach (var scan in scans)
            if (scan.Index.TryGetValue(block, out var i)) return (scan, i);
        return (null, -1);
    }

    private static int Count(List<ConveyorGrid> scans, int network) => scans.Sum(s => s.Info.Count(b => b.Network == network));

    private static void ShowNetwork(OverlayFrame frame, List<ConveyorGrid> scans, int network, Keen.VRage.Library.Mathematics.ColorSRGB color,
        HashSet<CubeBlockComponent> keep)
    {
        foreach (var scan in scans)
            for (var i = 0; i < scan.Blocks.Count; i++)
            {
                if (scan.Info[i].Network != network) continue;
                keep.Add(scan.Blocks[i]);
                if (scan.Renders[i] is IHighlightable target) frame.Highlights.Add((target, Palette.Steady(color)));
            }
    }

    private static void Label(OverlayFrame frame, CubeGridComponent grid, CubeBlockComponent block, string text, Keen.VRage.Library.Mathematics.ColorSRGB color)
    {
        var drawing = frame.DrawingFor(grid);
        drawing.Boxes.Add((block.AABB, color, 3f));
        var b = block.AABB;
        var c = GridMath.CellSize;
        drawing.Texts.Add((new Vector3((float)((b.Min.X + b.Max.X) / 2.0 * c), (float)((b.Max.Y + 1.5) * c), (float)((b.Min.Z + b.Max.Z) / 2.0 * c)),
            text + ": " + BlockCatalog.NameOf(block), color));
    }
}

internal sealed partial class InspectTools
{
    private static readonly AccessTools.FieldRef<GridPlacementTarget, CubeGridComponent> PlacementGrid =
        Reflect.FieldRef<GridPlacementTarget, CubeGridComponent>("_grid");

    private WeakReference<CubeBlockComponent>? _traceA;

    /// <summary>The block under the crosshair (block placer aim) and its grid.</summary>
    internal (CubeGridComponent Grid, CubeBlockComponent Block) AimedBlock()
    {
        _overlays.RequireAvailable();
        var placer = _context.Placer ?? throw new InvalidOperationException("Equip a block and aim at a built block");
        var aimed = placer.AlignedBlock?.Target ?? throw new InvalidOperationException("Aim at a built block (keep a block equipped)");
        if (aimed.Grid is not GridPlacementTarget target || PlacementGrid(target) is not { GridClosing: false } grid)
            throw new InvalidOperationException("Aim at a block of a built grid");
        var block = BlockAt(grid, aimed.AABB) ?? throw new InvalidOperationException("The aimed block could not be resolved");
        return (grid, block);
    }

    /// <summary>
    /// The block filling <paramref name="box"/>: the first of its cells the block storage resolves. Occupancy comes
    /// from colliders, so the box's minimum corner can be empty (a slope's missing corner).
    /// </summary>
    internal static CubeBlockComponent? BlockAt(CubeGridComponent grid, BoundingBoxI box)
    {
        var storage = grid.CubeBlockStorage;
        for (var x = box.Min.X; x <= box.Max.X; x++)
        for (var y = box.Min.Y; y <= box.Max.Y; y++)
        for (var z = box.Min.Z; z <= box.Max.Z; z++)
            if (storage.TryGetCubeBlock(new Vector3I(x, y, z)) is { } block) return block;
        return null;
    }

    /// <summary>First call marks A, the second marks B and traces; a third starts over with a new A.</summary>
    public string MarkTrace()
    {
        var (grid, block) = AimedBlock();
        if (_traceA is null || !_traceA.TryGetTarget(out var a) || _overlays.Current is TraceOverlay)
        {
            if (_overlays.Current is TraceOverlay) _overlays.Stop();
            _traceA = new WeakReference<CubeBlockComponent>(block);
            return "Trace A: " + BlockCatalog.NameOf(block) + ". Aim at B and mark again";
        }
        _traceA = null;
        if (ReferenceEquals(a, block)) throw new InvalidOperationException("A and B are the same block; aim at another block for B");
        return TraceFor(a.Grid, a, block);
    }

    internal string TraceFor(CubeGridComponent grid, CubeBlockComponent a, CubeBlockComponent b) =>
        _overlays.Start(new TraceOverlay(grid, a, b));
}
