using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// Turret arcs: for every auto-targeting turret, its field of fire (a full turn in azimuth between the definition's
/// minimum and maximum elevation) is sampled every 10 degrees and each ray marched through your own grid; rays your
/// hull blocks are drawn red to the block they hit, and each turret is labelled with its clear share. Then the ship's
/// blind spots: directions 50 m beyond the hull that no turret can reach in range with a clear line, drawn as red
/// spokes. Turret definitions are server-side, so this needs single-player or a game you host. Refresh on request.
/// </summary>
internal sealed class TurretOverlay : Overlay
{
    private const double StepDegrees = 10;
    private const int MaxLines = 2500;
    private const int SphereSamples = 600;
    private const double Beyond = 50;

    public TurretOverlay(CubeGridComponent root) : base(root) { }

    public override string Name => "Turret arcs";
    public override bool IncludeGroup => false;
    public override bool RecomputeOnChange => false;

    private sealed record Turret(CubeBlockComponent Block, Vector3 Centre, Vector3 Forward, Vector3 Up, float MinElevation, float MaxElevation, float Range);

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var twins = BlockParts.ServerTwins(grid, "Turret arcs")
            ?? throw new InvalidOperationException("Turret arcs need single-player or a game you host (turret definitions are server-side)");
        var c = (float)GridMath.CellSize;
        var turrets = new List<Turret>();
        foreach (var block in BlockCatalog.AllBlocks(grid))
        {
            if (twins(block.Entity) is not { } server) continue;
            if (BlockParts.Definitions(server).OfType<AutoTargetingDefinition>().FirstOrDefault() is not { } targeting) continue;
            var b = block.AABB;
            var centre = new Vector3((b.Min.X + b.Max.X) * 0.5f * c, (b.Min.Y + b.Max.Y) * 0.5f * c, (b.Min.Z + b.Max.Z) * 0.5f * c);
            var o = block.BlockOrientation;
            turrets.Add(new Turret(block, centre, Base6Directions.GetVector(o.Forward), Base6Directions.GetVector(o.Up),
                targeting.MinElevation, targeting.MaxElevation, targeting.MaxEngagementRange));
        }
        var keep = new HashSet<CubeBlockComponent>(turrets.Select(t => t.Block), ReferenceEqualityComparer.Instance);
        var frame = new OverlayFrame
        {
            BlockLook = block => keep.Contains(block) ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
        };
        if (turrets.Count == 0)
        {
            frame.Summary = "No auto-targeting turrets on this grid";
            frame.Issues = 0;
            return frame;
        }
        var spans = SymmetryController.Bounds(grid);
        var storage = grid.CubeBlockStorage;
        var bounds = new CellBox(spans.X.Min, spans.Y.Min, spans.Z.Min, spans.X.Max, spans.Y.Max, spans.Z.Max);
        bool Solid(Vector3I cell, CubeBlockComponent self) =>
            storage.TryGetCubeBlock(cell) is { } hit && !ReferenceEquals(hit, self);
        var drawing = frame.DrawingFor(grid);
        var lines = 0;
        var worst = 1.0;
        foreach (var t in turrets)
        {
            int clear = 0, total = 0;
            var right = Vector3.Cross(t.Forward, t.Up);
            for (var el = t.MinElevation; el <= t.MaxElevation + 0.01; el += (float)StepDegrees)
            for (var az = 0.0; az < 360; az += StepDegrees)
            {
                total++;
                var e = el * Math.PI / 180;
                var a = az * Math.PI / 180;
                var d = (float)(Math.Cos(e) * Math.Cos(a)) * t.Forward + (float)(Math.Cos(e) * Math.Sin(a)) * right + (float)Math.Sin(e) * t.Up;
                var blockedAt = TurretMath.March(t.Centre, d, c, bounds, cell => Solid(new Vector3I(cell.X, cell.Y, cell.Z), t.Block));
                if (blockedAt is null)
                {
                    clear++;
                    continue;
                }
                if (lines++ < MaxLines) drawing.Lines.Add((t.Centre, t.Centre + d * blockedAt.Value, Palette.Red));
            }
            var share = total == 0 ? 1 : (double)clear / total;
            worst = Math.Min(worst, share);
            drawing.Texts.Add((t.Centre + t.Up * 1.5f, string.Format(CultureInfo.InvariantCulture, "{0:0}% clear", share * 100), share >= 0.9 ? Palette.Green : Palette.Orange));
            if (t.Block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable h) frame.Highlights.Add((h, Palette.Steady(share >= 0.9 ? Palette.Green : Palette.Orange)));
        }
        // Ship blind spots: points on a sphere 50 m beyond the hull that no turret covers.
        var centreShip = new Vector3((bounds.MinX + bounds.MaxX) * 0.5f * c, (bounds.MinY + bounds.MaxY) * 0.5f * c, (bounds.MinZ + bounds.MaxZ) * 0.5f * c);
        var radius = 0.5f * c * new Vector3(bounds.MaxX - bounds.MinX + 1, bounds.MaxY - bounds.MinY + 1, bounds.MaxZ - bounds.MinZ + 1).Length();
        var sphere = radius + (float)Beyond;
        var uncovered = 0;
        foreach (var dir in TurretMath.SphereDirections(SphereSamples))
        {
            var d = new Vector3((float)dir.X, (float)dir.Y, (float)dir.Z);
            var point = centreShip + d * sphere;
            var covered = false;
            foreach (var t in turrets)
            {
                var to = point - t.Centre;
                var distance = to.Length();
                if (distance > t.Range) continue;
                var n = to / distance;
                var elevation = Math.Asin(Math.Clamp(Vector3.Dot(n, t.Up), -1f, 1f)) * 180 / Math.PI;
                if (elevation < t.MinElevation - 0.01 || elevation > t.MaxElevation + 0.01) continue;
                if (TurretMath.March(t.Centre, n, c, bounds, cell => Solid(new Vector3I(cell.X, cell.Y, cell.Z), t.Block)) is not null) continue;
                covered = true;
                break;
            }
            if (covered) continue;
            uncovered++;
            if (lines++ < MaxLines) drawing.Lines.Add((centreShip + d * (radius + 2), centreShip + d * (radius + 12), Palette.Magenta));
        }
        var coveredShare = 1 - (double)uncovered / SphereSamples;
        frame.Issues = uncovered > 0 ? 1 : 0;
        frame.Summary = string.Format(CultureInfo.InvariantCulture,
            "{0} turret{1}; worst field of fire {2:0}% clear of your hull (red rays). Coverage {3:0.#}% of directions {4:0} m beyond the hull{5}",
            turrets.Count, turrets.Count == 1 ? "" : "s", worst * 100, coveredShare * 100, Beyond,
            uncovered > 0 ? "; blind spots as magenta spokes" : ": no blind spots");
        return frame;
    }
}

/// <summary>Turret ray maths (game-independent).</summary>
public static class TurretMath
{
    /// <summary>
    /// Marches a ray from <paramref name="from"/> (grid-local metres; cell i spans (i ± 0.5) × cell size) along the
    /// unit direction in half-cell steps until it leaves <paramref name="bounds"/>. Returns the distance (m) to the
    /// first solid cell, or null when it gets out clear.
    /// </summary>
    public static float? March(Vector3 from, Vector3 direction, float cellSize, CellBox bounds, Func<(int X, int Y, int Z), bool> solid)
    {
        var step = cellSize * 0.5f;
        var last = (int.MinValue, int.MinValue, int.MinValue);
        for (var s = step; s < 100_000; s += step)
        {
            var p = from + direction * s;
            var cell = ((int)Math.Round(p.X / cellSize), (int)Math.Round(p.Y / cellSize), (int)Math.Round(p.Z / cellSize));
            if (cell.Item1 < bounds.MinX || cell.Item2 < bounds.MinY || cell.Item3 < bounds.MinZ ||
                cell.Item1 > bounds.MaxX || cell.Item2 > bounds.MaxY || cell.Item3 > bounds.MaxZ) return null;
            if (cell == last) continue;
            last = cell;
            if (solid(cell)) return s;
        }
        return null;
    }

    /// <summary>Evenly spread unit directions (Fibonacci sphere).</summary>
    public static IEnumerable<(double X, double Y, double Z)> SphereDirections(int count)
    {
        var golden = Math.PI * (3 - Math.Sqrt(5));
        for (var i = 0; i < count; i++)
        {
            var y = 1 - 2 * (i + 0.5) / count;
            var r = Math.Sqrt(1 - y * y);
            var theta = golden * i;
            yield return (Math.Cos(theta) * r, y, Math.Sin(theta) * r);
        }
    }
}

internal sealed partial class InspectTools
{
    public string ToggleTurrets() => Toggle(grid => new TurretOverlay(grid));

    internal string TurretsFor(CubeGridComponent grid) => _overlays.Start(new TurretOverlay(grid));
}
