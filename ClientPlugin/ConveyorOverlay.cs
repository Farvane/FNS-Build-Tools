using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Data;

namespace Farvane.BuildTools;

/// <summary>Colours shared by the overlays (FNS blue and OPC orange lead the network colours).</summary>
internal static class Palette
{
    public static readonly ColorSRGB[] Networks =
    {
        new(0x35, 0x84, 0xC4, 0xFF), new(0xE9, 0x65, 0x12, 0xFF), new(0xF2, 0xC9, 0x4C, 0xFF), new(0x42, 0xB7, 0x7B, 0xFF),
        new(0xC0, 0x40, 0xD0, 0xFF), new(0x3C, 0xD0, 0xD0, 0xFF), new(0x9A, 0xD0, 0x3C, 0xFF), new(0x80, 0x60, 0xE0, 0xFF),
    };
    public static readonly ColorSRGB Red = new(0xE0, 0x3C, 0x31, 0xFF);
    public static readonly ColorSRGB Yellow = new(0xF2, 0xC9, 0x4C, 0xFF);
    public static readonly ColorSRGB Orange = new(0xE9, 0x65, 0x12, 0xFF);
    public static readonly ColorSRGB Grey = new(0xC8, 0xC8, 0xC8, 0xFF);
    public static readonly ColorSRGB Cyan = new(0x23, 0xD2, 0xFF, 0xFF);
    public static readonly ColorSRGB Magenta = new(0xE0, 0x40, 0xE0, 0xFF);
    public static readonly ColorSRGB White = new(0xF2, 0xF2, 0xF2, 0xFF);
    public static readonly ColorSRGB Green = new(0x42, 0xB7, 0x7B, 0xFF);

    public static HighlightProperties Steady(ColorSRGB color) => new(color, 0f);
    public static HighlightProperties Pulse(ColorSRGB color) => new(color, 1f);
}

/// <summary>
/// Conveyor view: everything but conveyor blocks is a ghost, each conveyor network has its own highlight colour
/// (largest first, linked across subgrids and docked grids), isolated blocks pulse red, and port problems are
/// outlined: red = touching but not linked, yellow = waiting for construction, orange = near miss, grey = tube
/// open end. Verified in game (Quick Start Survival, 2026-12-04): ghosts, opacity, colours through walls, restore.
/// </summary>
internal sealed class ConveyorOverlay : Overlay
{
    public ConveyorOverlay(CubeGridComponent root) : base(root) { }

    public override string Name => "Conveyor view";

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var scans = ConveyorScan.Scan(grids);
        var conveyors = new HashSet<CubeBlockComponent>(scans.SelectMany(s => s.Blocks), ReferenceEqualityComparer.Instance);
        var frame = new OverlayFrame
        {
            BlockLook = block => conveyors.Contains(block) ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
        };
        var allBlocks = scans.SelectMany(s => s.Info).ToList();
        var ranks = ConveyorAnalysis.RankNetworks(allBlocks);
        foreach (var scan in scans)
        {
            for (var i = 0; i < scan.Blocks.Count; i++)
            {
                if (scan.Renders[i] is not IHighlightable target) continue;
                var rank = ranks[scan.Info[i].Network];
                frame.Highlights.Add((target, rank < 0 ? Palette.Pulse(Palette.Red) : Palette.Steady(Palette.Networks[rank % Palette.Networks.Length])));
            }
            var marks = scan.Verdicts
                .Where(v => v.State is PortState.NotLinked or PortState.UnderConstruction or PortState.NearMiss or PortState.OpenEnd)
                .Select(v => (Cell: new Vector3I(v.CellX, v.CellY, v.CellZ), v.State))
                .Distinct();
            foreach (var (cell, state) in marks)
            {
                var color = state switch
                {
                    PortState.NotLinked => Palette.Red,
                    PortState.UnderConstruction => Palette.Yellow,
                    PortState.NearMiss => Palette.Orange,
                    _ => Palette.Grey,
                };
                frame.DrawingFor(scan.Grid).Boxes.Add((new BoundingBoxI(cell, cell), color, 3f));
            }
        }
        var verdicts = scans.SelectMany(s => s.Verdicts).ToList();
        frame.Summary = ConveyorAnalysis.Summarize(allBlocks, verdicts);
        // Touching pairs are seen from both ports; near misses once. Open ends are normal (unused ports).
        // Isolated blocks (a conveyor-capable block linked to nothing, when there are other networks) count too.
        var sizes = allBlocks.GroupBy(b => b.Network).Select(g => g.Count()).ToList();
        var isolated = sizes.Count > 1 ? sizes.Count(s => s == 1) : 0;
        frame.Issues = verdicts.Count(v => v.State is PortState.NotLinked or PortState.UnderConstruction) / 2 + verdicts.Count(v => v.State == PortState.NearMiss) + isolated;
        if (grids.Count > 1) frame.Summary += " (" + grids.Count + " grids: the target and its subgrids or docked ships)";
        return frame;
    }
}
