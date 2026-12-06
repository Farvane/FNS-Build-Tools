using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Effects;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// Exhaust check: each thruster's flame volume (its nozzle face pushed out by the flame length of its effects
/// definition) is outlined, and blocks of the same grid inside it are highlighted red. SE2 4.0 has no flame
/// damage; this finds flames that pass through your own hull. Thrusters with a clear flame are green, others orange.
/// </summary>
internal sealed class ExhaustOverlay : Overlay
{
    private static readonly AccessTools.FieldRef<ThrusterComponent, CubeBlockComponent> ThrusterBlock =
        Reflect.FieldRef<ThrusterComponent, CubeBlockComponent>("_cubeBlock");
    private const int MaxCellsPerFlame = 200_000;

    public ExhaustOverlay(CubeGridComponent root) : base(root) { }

    public override string Name => "Exhaust check";

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var keep = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
        var frame = new OverlayFrame
        {
            BlockLook = block => keep.Contains(block) ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
        };
        int thrusters = 0, blocked = 0, unknown = 0;
        var hit = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
        foreach (var grid in grids)
        {
            var flames = new List<(CubeBlockComponent Block, BoundingBoxI Flame)>();
            grid.VisitAllBlocksWithComponent<ThrusterComponent>(thruster =>
            {
                var block = ThrusterBlock(thruster);
                if (block is null || thruster.Definition is not { } definition) return;
                thrusters++;
                keep.Add(block);
                var length = BlockParts.Definitions(block.Entity).OfType<ThrusterEffectsComponentDefinition>().FirstOrDefault()?.FlameLength;
                if (length is not > 0f)
                {
                    unknown++;
                    return;
                }
                // ThrustDirection is the push; the flame leaves through the opposite face (verified in game: see DESIGN.md).
                var exhaust = Base6Directions.GetOppositeDirection(block.BlockOrientation.TransformDirection(definition.ThrustDirection));
                var f = ExhaustMath.FlameBox(BlockCatalog.Box(block.AABB), (int)exhaust, length.Value, GridMath.CellSize);
                flames.Add((block, new BoundingBoxI(new Vector3I(f.MinX, f.MinY, f.MinZ), new Vector3I(f.MaxX, f.MaxY, f.MaxZ))));
            }, false);
            var storage = grid.CubeBlockStorage;
            var drawing = frame.DrawingFor(grid);
            foreach (var (block, flame) in flames)
            {
                var inFlame = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
                long cells = 0;
                for (var x = flame.Min.X; x <= flame.Max.X && cells < MaxCellsPerFlame; x++)
                for (var y = flame.Min.Y; y <= flame.Max.Y && cells < MaxCellsPerFlame; y++)
                for (var z = flame.Min.Z; z <= flame.Max.Z && cells < MaxCellsPerFlame; z++, cells++)
                    if (storage.TryGetCubeBlock(new Vector3I(x, y, z)) is { } other && !ReferenceEquals(other, block)) inFlame.Add(other);
                var clear = inFlame.Count == 0;
                if (!clear) blocked++;
                drawing.Boxes.Add((flame, clear ? Palette.Green : Palette.Orange, clear ? 1f : 2f));
                if (block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable t)
                    frame.Highlights.Add((t, Palette.Steady(clear ? Palette.Green : Palette.Orange)));
                foreach (var other in inFlame)
                {
                    if (!hit.Add(other)) continue;
                    keep.Add(other);
                    if (other.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable target) frame.Highlights.Add((target, Palette.Pulse(Palette.Red)));
                    else drawing.Boxes.Add((other.AABB, Palette.Red, 3f));
                }
            }
        }
        frame.Issues = blocked;
        frame.Summary = thrusters == 0 ? "No thrusters" :
            blocked == 0 ? thrusters + " thrusters, every flame clear of your blocks" :
            blocked + " of " + thrusters + " thrusters fire through " + hit.Count + " of your blocks (red; flame volumes orange)" +
            (unknown > 0 ? "; " + unknown + " without a flame length" : "") + ". Flames do not damage blocks in SE2 4.0, but they clip through them";
        return frame;
    }
}

internal sealed partial class InspectTools
{
    public string ToggleExhaust() => Toggle(grid => new ExhaustOverlay(grid));

    internal string ExhaustFor(CubeGridComponent grid) => _overlays.Start(new ExhaustOverlay(grid));
}
