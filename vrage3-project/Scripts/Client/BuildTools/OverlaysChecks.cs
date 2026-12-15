// FNS Build Tools (vanilla mod): construction view, exhaust check and turret arcs. Ports of the plugin's
// ConstructionOverlay.cs, ExhaustOverlay.cs and TurretOverlay.cs.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Construction view: unfinished blocks yellow, damaged red, and the components still needed.</summary>
internal sealed class ConstructionOverlay : Overlay
{
    private const double Done = 0.999;
    private const int MaxOutlines = 400;

    public ConstructionOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Construction view";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Yellow, "Not finished"),
        (Palette.Red, "Damaged"),
    };

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        var flagged = new HashSet<object>(ReferenceEqualityComparer.Instance);
        OverlayFrame frame = OverlayFrame.Ghosting(flagged.Contains);
        var missing = new List<(string, double)>();
        int unfinished = 0, damaged = 0;
        foreach (GridRef grid in grids)
        {
            foreach (object block in grid.Blocks())
            {
                bool isUnfinished = BlockInfo.Float(block, "BuildProgress") < Done;
                if (!isUnfinished && BlockInfo.Float(block, "EffectiveIntegrity") >= Done)
                    continue;

                flagged.Add(block);
                if (isUnfinished)
                    unfinished++;
                else
                    damaged++;

                if (frame.Boxes.Count < MaxOutlines || BlockInfo.HasModel(block))
                    frame.Mark(grid, block, isUnfinished ? Palette.Yellow : Palette.Red);

                Missing(block, missing);
            }
        }

        frame.Issues = unfinished + damaged;
        if (unfinished + damaged == 0)
        {
            frame.Summary = "every block is finished and undamaged";
            return frame;
        }

        List<(string Key, double Amount)> totals = GridStats.Totals(missing);
        string needed = string.Join(", ", totals.Take(8).Select(t => t.Key + " ×" + Math.Ceiling(t.Amount).ToString("0", CultureInfo.InvariantCulture)));
        frame.Summary = unfinished + " unfinished (yellow), " + damaged + " damaged (red). Still needed: " +
            (totals.Count == 0 ? "nothing (components are in place)" : needed + (totals.Count > 8 ? " and " + (totals.Count - 8) + " more" : string.Empty));
        return frame;
    }

    /// <summary>
    /// Items between the block's effective progress and full. The game's CubeBlockDefinition.GetItemsForProgress fills a ref
    /// struct a script cannot pass, so this walks the recipe the same way: the items present at a progress are the first
    /// GetItemPresenceForCurrentBuildProgress(progress) of them, in recipe order.
    /// </summary>
    private static void Missing(object block, List<(string, double)> into)
    {
        object definition = BlockInfo.DefinitionOf(block);
        double have = Presence(definition, BlockInfo.Float(block, "EffectiveBuildProgress"));
        double full = Presence(definition, 1f);
        double before = 0;
        foreach ((string name, double amount) in Items(definition))
        {
            double need = Math.Clamp(full - before, 0, amount) - Math.Clamp(have - before, 0, amount);
            if (need > 0.0001)
                into.Add((name, need));

            before += amount;
        }
    }

    private static double Presence(object definition, float progress) => Rf.Num(Rf.Call(definition, "GetItemPresenceForCurrentBuildProgress", progress));

    /// <summary>A block definition's component list.</summary>
    public static List<(string Name, double Amount)> Items(object definition)
    {
        var list = new List<(string, double)>();
        if (Rf.Get(definition, "Items") is IEnumerable items)
            foreach (object? item in items)
                if (item != null)
                    list.Add((BlockInfo.ItemName(Rf.Get(item, "Item")), Rf.Num(Rf.Get(item, "Amount"))));

        return list;
    }
}

/// <summary>
/// Exhaust check: each thruster's flame volume is outlined and blocks of the same grid inside it are red. SE2 has no flame
/// damage; this finds flames that pass through your own hull.
/// </summary>
internal sealed class ExhaustOverlay : Overlay
{
    private const int MaxCellsPerFlame = 200_000;

    public ExhaustOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Exhaust check";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Green, "Flame is clear"),
        (Palette.Orange, "Flame passes through your blocks"),
        (Palette.Red, "Blocks in a flame"),
    };

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        Type thrusterType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement.ThrusterComponent", BtGame.Sim);
        var keep = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var hit = new HashSet<object>(ReferenceEqualityComparer.Instance);
        OverlayFrame frame = OverlayFrame.Ghosting(keep.Contains);
        int thrusters = 0, blocked = 0, unknown = 0;
        foreach (GridRef grid in grids)
        {
            var found = new List<object>();
            BtGame.VisitBlocks(grid.Grid, thrusterType, found);
            Func<Vector3I, object?> at = grid.BlockAtTest();
            foreach (object thruster in found)
            {
                object? block = Rf.TryGetValue(thruster, "_cubeBlock");
                object? definition = Rf.TryGetValue(thruster, "Definition");
                if (block == null || definition == null || Rf.Get(definition, "ThrustDirection") is not Base6Directions.Direction thrust)
                    continue;

                thrusters++;
                keep.Add(block);
                object? effects = BlockInfo.Find(BlockInfo.Definitions(BlockInfo.EntityOf(block)), "ThrusterEffectsComponentDefinition");
                double length = Rf.Num(Rf.TryGetValue(effects, "FlameLength"));
                if (length <= 0)
                {
                    unknown++;
                    continue;
                }

                // ThrustDirection is the push; the flame leaves through the opposite face.
                Base6Directions.Direction exhaust = Base6Directions.GetOppositeDirection(BlockInfo.Orientation(block).TransformDirection(thrust));
                CellBox flame = ExhaustMath.FlameBox(BlockInfo.Box(block), (int)exhaust, (float)length, GridMath.CellSize);
                var inFlame = new HashSet<object>(ReferenceEqualityComparer.Instance);
                int cells = 0;
                for (int x = flame.MinX; x <= flame.MaxX && cells < MaxCellsPerFlame; x++)
                    for (int y = flame.MinY; y <= flame.MaxY && cells < MaxCellsPerFlame; y++)
                        for (int z = flame.MinZ; z <= flame.MaxZ && cells < MaxCellsPerFlame; z++, cells++)
                            if (at(new Vector3I(x, y, z)) is { } other && !ReferenceEquals(other, block))
                                inFlame.Add(other);

                bool clear = inFlame.Count == 0;
                ColorSRGB color = clear ? Palette.Green : Palette.Orange;
                if (!clear)
                    blocked++;

                frame.Boxes.Add((grid, flame, color, clear ? 1f : 2f));
                frame.Mark(grid, block, color);
                foreach (object other in inFlame)
                {
                    if (!hit.Add(other))
                        continue;

                    keep.Add(other);
                    frame.Mark(grid, other, Palette.Red, pulse: true, thickness: 3f);
                }
            }
        }

        frame.Issues = blocked;
        frame.Summary = thrusters == 0 ? "no thrusters"
            : (blocked == 0 ? thrusters + (thrusters == 1 ? " thruster, its flame is clear of your blocks" : " thrusters, every flame clear of your blocks")
                : blocked + " of " + thrusters + " thrusters fire through " + hit.Count + " of your blocks (red; flame volumes orange). Flames do not damage blocks in SE2, but they clip through them")
              + (unknown > 0 ? "; " + unknown + " without a flame length" : string.Empty);
        return frame;
    }
}

/// <summary>
/// Turret arcs: each auto-targeting turret's field of fire is sampled every 10 degrees and marched through your own grid;
/// rays your hull blocks are red, and directions no turret covers 50 m beyond the hull are magenta spokes. Turret
/// definitions are server-side: single player or a game you host. Refreshes on request.
/// </summary>
internal sealed class TurretOverlay : Overlay
{
    private const double StepDegrees = 10;
    private const int MaxLines = 2500;
    private const int SphereSamples = 600;
    private const float Beyond = 50;

    public TurretOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Turret arcs";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Green, "Turret with a clear view"),
        (Palette.Orange, "Turret your hull gets in the way of"),
        (Palette.Red, "Shots your own hull blocks"),
        (Palette.Magenta, "Directions no turret covers"),
    };

    public override bool IncludeGroup => false;

    public override bool RecomputeOnChange => false;

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        Func<Entity, Entity?> twins = ServerGate.ServerTwins("Turret arcs")
            ?? throw new InvalidOperationException("Turret arcs need single-player or a game you host (turret definitions are server-side)");
        var turrets = new List<Turret>();
        foreach (object block in grid.Blocks())
        {
            if (!BlockInfo.IsFunctional(block))
                continue;

            Entity entity = BlockInfo.EntityOf(block);
            object? targeting = twins(entity) is { } server ? BlockInfo.Find(BlockInfo.Definitions(server), "AutoTargetingDefinition") : null;
            if (targeting != null)
                turrets.Add(new Turret(block, targeting));
        }

        var keep = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (Turret t in turrets)
            keep.Add(t.Block);

        OverlayFrame frame = OverlayFrame.Ghosting(keep.Contains);
        if (turrets.Count == 0)
        {
            frame.Summary = "no auto-targeting turrets on this grid";
            frame.Issues = 0;
            return frame;
        }

        const float c = (float)GridMath.CellSize;
        GridSpans spans = grid.Bounds();
        var bounds = new CellBox(spans.X.Min, spans.Y.Min, spans.Z.Min, spans.X.Max, spans.Y.Max, spans.Z.Max);
        Func<Vector3I, object?> at = grid.BlockAtTest();
        float? March(Turret t, Vector3 direction) => TurretMath.March(t.Centre, direction, c, bounds,
            cell => at(new Vector3I(cell.X, cell.Y, cell.Z)) is { } hit && !ReferenceEquals(hit, t.Block));
        void Line(Vector3 a, Vector3 b, ColorSRGB color)
        {
            if (frame.Lines.Count < MaxLines)
                frame.Lines.Add((grid, Cells(a), Cells(b), color));
        }

        double worst = 1;
        foreach (Turret t in turrets)
        {
            int clear = 0, total = 0;
            Vector3 right = Vector3.Cross(t.Forward, t.Up);
            for (double el = t.MinElevation; el <= t.MaxElevation + 0.01; el += StepDegrees)
            {
                for (double az = 0; az < 360; az += StepDegrees)
                {
                    total++;
                    double e = el * Math.PI / 180, a = az * Math.PI / 180;
                    Vector3 d = (float)(Math.Cos(e) * Math.Cos(a)) * t.Forward + (float)(Math.Cos(e) * Math.Sin(a)) * right + (float)Math.Sin(e) * t.Up;
                    if (March(t, d) is { } blockedAt)
                        Line(t.Centre, t.Centre + d * blockedAt, Palette.Red);
                    else
                        clear++;
                }
            }

            double share = total == 0 ? 1 : (double)clear / total;
            worst = Math.Min(worst, share);
            ColorSRGB color = share >= 0.9 ? Palette.Green : Palette.Orange;
            frame.Texts.Add((grid, Cells(t.Centre + t.Up * 1.5f), string.Format(CultureInfo.InvariantCulture, "{0:0}% clear", share * 100), color));
            frame.Mark(grid, t.Block, color);
        }

        // Ship blind spots: points on a sphere 50 m beyond the hull that no turret covers.
        Vector3 centre = new Vector3((bounds.MinX + bounds.MaxX) * 0.5f, (bounds.MinY + bounds.MaxY) * 0.5f, (bounds.MinZ + bounds.MaxZ) * 0.5f) * c;
        float radius = 0.5f * c * new Vector3(bounds.MaxX - bounds.MinX + 1, bounds.MaxY - bounds.MinY + 1, bounds.MaxZ - bounds.MinZ + 1).Length();
        int uncovered = 0;
        foreach ((double X, double Y, double Z) direction in TurretMath.SphereDirections(SphereSamples))
        {
            var d = new Vector3((float)direction.X, (float)direction.Y, (float)direction.Z);
            Vector3 point = centre + d * (radius + Beyond);
            bool covered = false;
            foreach (Turret t in turrets)
            {
                Vector3 to = point - t.Centre;
                float distance = to.Length();
                Vector3 n = to / distance;
                double elevation = Math.Asin(Math.Clamp(Vector3.Dot(n, t.Up), -1f, 1f)) * 180 / Math.PI;
                if (distance > t.Range || elevation < t.MinElevation - 0.01 || elevation > t.MaxElevation + 0.01 || March(t, n) != null)
                    continue;

                covered = true;
                break;
            }

            if (covered)
                continue;

            uncovered++;
            Line(centre + d * (radius + 2), centre + d * (radius + 12), Palette.Magenta);
        }

        frame.Issues = uncovered > 0 ? 1 : 0;
        frame.Summary = string.Format(CultureInfo.InvariantCulture,
            "{0} turret{1}; worst field of fire {2:0}% clear of your hull (red rays). Coverage {3:0.#}% of directions {4:0} m beyond the hull{5}",
            turrets.Count, turrets.Count == 1 ? string.Empty : "s", worst * 100, 100 - 100.0 * uncovered / SphereSamples, Beyond,
            uncovered > 0 ? "; blind spots as magenta spokes" : ": no blind spots");
        return frame;
    }

    private static Vector3D Cells(Vector3 metres) => new Vector3D(metres) / GridMath.CellSize;

    private sealed class Turret
    {
        public Turret(object block, object targeting)
        {
            Block = block;
            CellBox b = BlockInfo.Box(block);
            Centre = new Vector3(b.MinX + b.MaxX, b.MinY + b.MaxY, b.MinZ + b.MaxZ) * (0.5f * (float)GridMath.CellSize);
            IntegerOrientation o = BlockInfo.Orientation(block);
            Forward = Base6Directions.GetVector(o.Forward);
            Up = Base6Directions.GetVector(o.Up);
            MinElevation = Rf.Num(Rf.Get(targeting, "MinElevation"));
            MaxElevation = Rf.Num(Rf.Get(targeting, "MaxElevation"));
            Range = Rf.Num(Rf.Get(targeting, "MaxEngagementRange"));
        }

        public object Block { get; }

        public Vector3 Centre { get; }

        public Vector3 Forward { get; }

        public Vector3 Up { get; }

        public double MinElevation { get; }

        public double MaxElevation { get; }

        public double Range { get; }
    }
}
