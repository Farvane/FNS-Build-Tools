// FNS Build Tools (vanilla mod): fix asymmetry. Port of the plugin's FixAsymmetry.cs: plans the missing mirror blocks the
// way vanilla symmetry places them, shows the plan, then places it on the in-process server; undo for small fixes; and a
// self-check of the mirror rules against blocks that already have their twin.
#nullable enable
using System;
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools.Mod;

/// <summary>Plans mirror blocks for the missing mirrors the asymmetry finder reports.</summary>
internal static class MirrorPlanner
{
    /// <summary>
    /// The block that mirrors <paramref name="source"/> across the plane on <paramref name="axis"/> into
    /// <paramref name="expected"/>. Ordinary blocks: vanilla's rotation (the block's symmetries definition, then the axis
    /// reflection). Left/right blocks: the counterpart, oriented P·O·S (MirrorMath).
    /// </summary>
    public static (MirrorPlacement? Placement, string? Problem) Predict(object source, int axis, CellBox expected)
    {
        BlockCatalog catalog = BlockCatalog.Session;
        string name = catalog.NameOf(source);
        IntegerOrientation orientation = BlockInfo.Orientation(source);
        object sourceDefinition = BlockInfo.DefinitionOf(source);
        (string Name, int Axis, bool Guessed)? counterpart = catalog.Counterpart(name);
        string placeName = counterpart?.Name ?? name;
        IntegerOrientation mirrored;
        if (counterpart is { } c)
        {
            mirrored = FromOrient(MirrorMath.CounterpartOrientation(ToOrient(orientation), axis, c.Axis));
        }
        else
        {
            var sign = new Vector3I(axis == 0 ? -1 : 1, axis == 1 ? -1 : 1, axis == 2 ? -1 : 1);
            object symmetry = Rf.TryGetValue(Rf.TryGetValue(sourceDefinition, "PlacerDefinition"), "OverrideSymmetries") ?? DefaultSymmetry();
            if (Rf.Call(symmetry, "GetRotationToMirror", sign) is not IntegerOrientation toMirror)
                throw new MissingMemberException(symmetry.GetType().Name, "GetRotationToMirror");

            mirrored = new IntegerOrientation((orientation * toMirror).GetQuaternion().ReflectRotationFromSign(sign));
        }

        PrefabDefinition? prefab = catalog.Prefab(placeName);
        if (prefab == null)
            return (null, placeName + ": no server prefab loaded");

        object? definition = counterpart == null ? sourceDefinition : catalog.Definition(placeName);
        if (definition == null)
            return (null, placeName + ": no block definition loaded");

        if (PivotOf(BlockCatalog.Bounds(definition), expected, mirrored) is not { } pivot)
            return (null, placeName + ": its size does not fit the mirrored space");

        return (new MirrorPlacement(placeName, prefab, expected, pivot, mirrored, source, name)
        {
            Counterpart = counterpart is { } swap ? (swap.Axis, swap.Guessed) : null,
        }, null);
    }

    /// <summary>True when the pivot maths puts this existing block exactly where it is (guards placement).</summary>
    public static bool PivotMathHolds(object block)
    {
        Vector3 position = BlockInfo.EntityOf(block).Data.Get<RelativeTransform>().Position;
        return PivotOf(BlockCatalog.Bounds(BlockInfo.DefinitionOf(block)), BlockInfo.Box(block), BlockInfo.Orientation(block)) is { } p
            && p == (Vector3I)(position / (float)GridMath.CellSize);
    }

    public static Orient ToOrient(IntegerOrientation o)
    {
        Vector3I f = Base6Directions.GetIntVector(o.Forward), u = Base6Directions.GetIntVector(o.Up);
        return Orient.FromForwardUp((f.X, f.Y, f.Z), (u.X, u.Y, u.Z));
    }

    public static bool SameOrientation(IntegerOrientation a, IntegerOrientation b) => a.Forward == b.Forward && a.Up == b.Up;

    private static Vector3I? PivotOf(CellBox bounds, CellBox expected, IntegerOrientation orientation) =>
        MirrorMath.Pivot(expected, (bounds.MinX, bounds.MinY, bounds.MinZ), (bounds.MaxX, bounds.MaxY, bounds.MaxZ), ToOrient(orientation)) is { } p
            ? new Vector3I(p.X, p.Y, p.Z)
            : null;

    private static IntegerOrientation FromOrient(Orient o)
    {
        (int fx, int fy, int fz) = o.Forward;
        (int ux, int uy, int uz) = o.Up;
        return new IntegerOrientation(Base6Directions.GetDirection(new Vector3I(fx, fy, fz)), Base6Directions.GetDirection(new Vector3I(ux, uy, uz)));
    }

    private static object DefaultSymmetry()
    {
        Type type = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.Tools.BlockPlacerConfiguration", BtGame.Sim);
        return Rf.Get(Singleton<DefinitionManager>.Instance.GetConfiguration(type), "DefaultBlockSymmetry")
            ?? throw new InvalidOperationException("Default block symmetry unavailable");
    }
}

/// <summary>Fix-asymmetry plan: planned blocks outlined (cyan, magenta for left/right swaps), skipped spaces red.</summary>
internal sealed class FixPlanOverlay : Overlay
{
    public FixPlanOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Fix asymmetry plan";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Cyan, "Block to place"),
        (Palette.Magenta, "Left/right partner to place"),
        (Palette.Red, "Skipped: no room or two mirrors disagree"),
    };

    public override bool IncludeGroup => false;

    public List<MirrorPlacement> Plan { get; } = new List<MirrorPlacement>();

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        Plan.Clear();
        var frame = new OverlayFrame();
        (List<object> blocks, List<AsymmetryIssue> issues) = AsymmetryOverlay.Find(grid, grid.Planes());
        var byBox = new Dictionary<CellBox, MirrorPlacement>();
        var conflicts = new HashSet<CellBox>();
        var problems = new List<string>();
        Func<int, int, int, bool> empty = grid.EmptyTest();
        foreach (AsymmetryIssue issue in issues)
        {
            if (issue.Kind != AsymmetryKind.Missing || conflicts.Contains(issue.Expected))
                continue;

            (MirrorPlacement? placement, string? problem) = MirrorPlanner.Predict(blocks[issue.Block], issue.Axis, issue.Expected);
            if (placement == null)
            {
                problems.Add(problem!);
                continue;
            }

            if (byBox.TryGetValue(issue.Expected, out MirrorPlacement? existing))
            {
                // Two sources want this space; keep it only if they agree.
                if (existing.Name != placement.Name || !MirrorPlanner.SameOrientation(existing.Orientation, placement.Orientation))
                {
                    byBox.Remove(issue.Expected);
                    conflicts.Add(issue.Expected);
                }

                continue;
            }

            if (!IsEmpty(empty, placement.Box))
            {
                problems.Add(ShownName(placement.Name) + " at " + placement.Box.MinX + ", " + placement.Box.MinY + ", " + placement.Box.MinZ + ": space partly taken");
                frame.Boxes.Add((grid, placement.Box, Palette.Red, 2f));
                continue;
            }

            byBox[issue.Expected] = placement;
        }

        // Two mirrors can also overlap without sharing a box: the first keeps the space.
        var taken = new HashSet<(int, int, int)>();
        foreach (MirrorPlacement p in byBox.Values)
        {
            if (Claim(taken, p.Box))
            {
                Plan.Add(p);
                continue;
            }

            problems.Add(ShownName(p.Name) + ": overlaps another planned block");
            frame.Boxes.Add((grid, p.Box, Palette.Red, 2f));
        }

        foreach (CellBox box in conflicts)
        {
            problems.Add("conflicting mirrors");
            frame.Boxes.Add((grid, box, Palette.Red, 2f));
        }

        int swaps = 0;
        foreach (MirrorPlacement p in Plan)
        {
            frame.Boxes.Add((grid, p.Box, p.Counterpart != null ? Palette.Magenta : Palette.Cyan, 2.5f));
            if (p.Counterpart is not { } swap)
                continue;

            swaps++;
            frame.Label(grid, p.Box, ShownName(p.SourceName) + " → " + ShownName(p.Name) + " (mirror axis " + "XYZ"[swap.Axis] + (swap.Guessed ? ", guessed" : string.Empty) + ")", Palette.Magenta);
        }

        frame.Summary = Plan.Count == 0 && problems.Count == 0
            ? "nothing to fix, every block has its mirror"
            : Plan.Count + " block" + (Plan.Count == 1 ? string.Empty : "s") + " to place" +
              (swaps > 0 ? " (" + swaps + " left/right swap" + (swaps == 1 ? string.Empty : "s") + ", magenta)" : string.Empty) +
              (problems.Count > 0 ? "; " + problems.Count + " skipped (red): " + string.Join("; ", problems.Distinct().Take(3)) : string.Empty) +
              (Plan.Count > 0 ? ". To place them: radial, Edit, Fix asymmetry: place" : string.Empty);
        return frame;
    }

    private static string ShownName(string name) => BlockCatalog.Session.Shown(BlockCatalog.Session.Definition(name)) ?? name;

    private static bool IsEmpty(Func<int, int, int, bool> empty, CellBox box)
    {
        for (int x = box.MinX; x <= box.MaxX; x++)
            for (int y = box.MinY; y <= box.MaxY; y++)
                for (int z = box.MinZ; z <= box.MaxZ; z++)
                    if (!empty(x, y, z))
                        return false;

        return true;
    }

    // Takes the box's cells, or nothing when one is already taken.
    private static bool Claim(HashSet<(int, int, int)> taken, CellBox box)
    {
        var cells = new List<(int, int, int)>();
        for (int x = box.MinX; x <= box.MaxX; x++)
            for (int y = box.MinY; y <= box.MaxY; y++)
                for (int z = box.MinZ; z <= box.MaxZ; z++)
                {
                    if (taken.Contains((x, y, z)))
                        return false;

                    cells.Add((x, y, z));
                }

        taken.UnionWith(cells);
        return true;
    }
}

/// <summary>Plan, apply, undo and check (UI thread).</summary>
internal sealed class FixTool
{
    private const int MaxFixBlocks = 500;
    private const int MaxUndoBlocks = 64;

    private readonly Overlays _overlays;
    private (Entity Server, List<CellBox> Boxes)? _last;

    public FixTool(Overlays overlays) => _overlays = overlays;

    public bool CanUndo => _last != null;

    public bool HasPlan => _overlays.Current is FixPlanOverlay { Plan.Count: > 0 };

    public void Reset() => _last = null;

    /// <summary>Shows what fix asymmetry would place (nothing changes yet).</summary>
    public string Plan() => _overlays.Toggle(() => new FixPlanOverlay(BtGame.RequireTarget()));

    /// <summary>Places the planned blocks on the in-process server. Plan first.</summary>
    public void Apply(Action<string> report)
    {
        if (_overlays.Current is not FixPlanOverlay plan)
            throw new InvalidOperationException("Plan the fix first and check the outlines");

        var placements = new List<MirrorPlacement>(plan.Plan);
        if (placements.Count == 0)
            throw new InvalidOperationException("Nothing to place");

        if (placements.Count > MaxFixBlocks)
            throw new InvalidOperationException(placements.Count + " blocks is more than one fix places (" + MaxFixBlocks + "); fix part of the grid by hand first");

        // Guard: the pivot maths must reproduce where each source block already is, or placements would land offset.
        var wrong = new HashSet<string>(StringComparer.Ordinal);
        foreach (MirrorPlacement p in placements)
            if (!MirrorPlanner.PivotMathHolds(p.Source))
                wrong.Add(p.SourceName);

        if (wrong.Count > 0)
            throw new InvalidOperationException("Not placed: the pivot maths does not match " + string.Join(", ", wrong.Take(4)) + ". Run Check mirror rules and report it");

        (object replication, object replay) = ServerGate.ClientReplication("Fix asymmetry");
        Entity server = ServerGate.ServerEntityOf(replay, plan.Root.Entity);
        var job = new PlaceJob(server, placements);
        ServerJob.Post(replication, job, "Fix asymmetry", () =>
        {
            _last = (server, job.Placed);
            if (_overlays.Current is FixPlanOverlay)
                _overlays.Stop();

            return "Placed " + job.Placed.Count + " mirror block" + (job.Placed.Count == 1 ? string.Empty : "s") +
                (job.Blocked > 0 ? "; " + job.Blocked + " skipped (space taken on the server)" : string.Empty) +
                (job.Misplaced > 0 ? "; WARNING " + job.Misplaced + " not where planned (see the SE2 log)" : string.Empty) +
                (job.Placed.Count <= MaxUndoBlocks ? ". Undo is available" : ". Too many to undo automatically");
        }, message =>
        {
            // An error part-way still placed blocks: keep them undoable.
            if (job.Error != null && job.Placed.Count > 0)
                _last = (server, job.Placed);

            report(message);
        });
    }

    /// <summary>Removes the blocks the last fix placed (up to 64: bulk removal has crashed the game's autosave).</summary>
    public void Undo(Action<string> report)
    {
        if (_last is not { } last)
            throw new InvalidOperationException("No fix to undo");

        if (last.Boxes.Count > MaxUndoBlocks)
            throw new InvalidOperationException("The last fix placed " + last.Boxes.Count + " blocks; undo handles up to " + MaxUndoBlocks);

        (object replication, _) = ServerGate.ClientReplication("Undo fix");
        var job = new RemoveJob(last.Server, last.Boxes);
        ServerJob.Post(replication, job, "Undo fix", () =>
        {
            _last = null;
            return "Removed " + BtUi.Blocks(job.Changed) + " the fix placed";
        }, report);
    }

    /// <summary>
    /// Self-check: predicts the mirror of every block that already has its twin and compares type and orientation. Use it
    /// on a ship built with vanilla symmetry: mismatches show where the mirror rules differ from the game.
    /// </summary>
    public string CheckMirrors()
    {
        GridRef grid = BtGame.RequireTarget();
        int?[] planes = grid.Planes();
        if (planes[0] == null && planes[1] == null && planes[2] == null)
            throw new InvalidOperationException("No symmetry planes on this grid");

        BlockCatalog catalog = BlockCatalog.Session;
        List<object> blocks = grid.Blocks();
        var index = new Dictionary<CellBox, object>();
        foreach (object block in blocks)
            index[BlockInfo.Box(block)] = block;

        int pairs = 0, type = 0, orientation = 0, footprint = 0, unpredictable = 0;
        var worst = new List<string>();
        for (int axis = 0; axis < 3; axis++)
        {
            if (planes[axis] is not { } distance)
                continue;

            foreach (object block in blocks)
            {
                CellBox expected = Asymmetry.Mirror(BlockInfo.Box(block), axis, distance);
                if (!index.TryGetValue(expected, out object? twin) || ReferenceEquals(twin, block))
                    continue;

                pairs++;
                (MirrorPlacement? placement, _) = MirrorPlanner.Predict(block, axis, expected);
                if (placement == null)
                {
                    unpredictable++;
                }
                else if (placement.Name != catalog.NameOf(twin))
                {
                    type++;
                    worst.Add(catalog.NameOf(block));
                }
                else if (!MirrorPlanner.SameOrientation(placement.Orientation, BlockInfo.Orientation(twin)))
                {
                    // Same footprint both ways (a symmetric block turned): likely equivalent, counted apart.
                    List<CellBox> cells = BlockCatalog.Cells(BlockInfo.DefinitionOf(twin));
                    if (MirrorMath.RotatedCells(cells, MirrorPlanner.ToOrient(placement.Orientation))
                        .SetEquals(MirrorMath.RotatedCells(cells, MirrorPlanner.ToOrient(BlockInfo.Orientation(twin)))))
                    {
                        footprint++;
                    }
                    else
                    {
                        orientation++;
                        worst.Add(catalog.NameOf(block));
                    }
                }
            }
        }

        // Catalog and pivot self-checks over every block type on the grid.
        var noDefinition = new SortedSet<string>(StringComparer.Ordinal);
        var noPrefab = new SortedSet<string>(StringComparer.Ordinal);
        var counterparts = new SortedSet<string>(StringComparer.Ordinal);
        var pivotWrong = new SortedSet<string>(StringComparer.Ordinal);
        foreach (object block in blocks)
        {
            string name = catalog.NameOf(block);
            if (!ReferenceEquals(catalog.Definition(name), BlockInfo.DefinitionOf(block)))
                noDefinition.Add(name);

            if (catalog.Prefab(name) == null)
                noPrefab.Add(name);

            if (catalog.Counterpart(name) is { } c)
                counterparts.Add(name + "→" + c.Name + " axis " + "XYZ"[c.Axis] + (c.Guessed ? " (guessed)" : string.Empty));

            if (!MirrorPlanner.PivotMathHolds(block))
                pivotWrong.Add(name);
        }

        return pairs + " mirrored pairs checked: " + type + " block type, " + orientation + " orientation mismatches" +
            (footprint > 0 ? " (+" + footprint + " turned but same footprint)" : string.Empty) +
            (unpredictable > 0 ? ", " + unpredictable + " not predictable" : string.Empty) +
            (worst.Count > 0 ? ". Most: " + BlockFilter.Types(worst) : string.Empty) +
            Listed("no or another definition", noDefinition) + Listed("no prefab", noPrefab) + Listed("left/right pairs", counterparts) + Listed("PIVOT WRONG", pivotWrong);
    }

    private static string Listed(string label, SortedSet<string> set) =>
        set.Count == 0 ? string.Empty : "; " + label + " " + set.Count + ": " + string.Join(", ", set.Take(4));
}
