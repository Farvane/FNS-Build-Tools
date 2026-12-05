using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools;

/// <summary>
/// Block prefabs and definitions by block name ("CargoContainer150"), read from the loaded definitions
/// ("…\Name_Server.def", "…\Name_StructuralCubeBlockDefinition.def" and the like), and left/right counterparts:
/// a block whose name has Left/Right or LH/RH and whose swapped name is also loaded. The counterpart's chirality
/// axis is the local axis that mirrors one block's occupied cells onto the other's (X when ambiguous).
/// </summary>
internal static class BlockCatalog
{
    private static Dictionary<string, PrefabDefinition>? _prefabs;
    private static Dictionary<string, CubeBlockDefinition>? _definitions;
    private static readonly Dictionary<string, (string Name, int Axis)?> _counterparts = new(StringComparer.Ordinal);

    private static DefinitionManager Definitions => Singleton<DefinitionManager>.Instance;

    public static PrefabDefinition? Prefab(string name)
    {
        _prefabs ??= ByName<PrefabDefinition>(file => file.EndsWith("_Server.def", StringComparison.Ordinal) ? file.Substring(0, file.Length - "_Server.def".Length) : null);
        return _prefabs.TryGetValue(name, out var p) ? p : null;
    }

    public static CubeBlockDefinition? Definition(string name)
    {
        _definitions ??= ByName<CubeBlockDefinition>(file =>
        {
            var cut = file.LastIndexOf('_');
            return cut > 0 && file.EndsWith("Definition.def", StringComparison.Ordinal) ? file.Substring(0, cut) : null;
        });
        return _definitions.TryGetValue(name, out var d) ? d : null;
    }

    /// <summary>The block's left/right counterpart name and chirality axis, or null.</summary>
    public static (string Name, int Axis)? Counterpart(string name)
    {
        if (_counterparts.TryGetValue(name, out var known)) return known;
        (string, int)? result = null;
        if (MirrorMath.CounterpartName(name) is { } other && Prefab(other) is not null && Definition(name) is { } left && Definition(other) is { } right)
            result = (other, MirrorMath.ChiralAxis(Boxes(left), Box(left.BoundingBox), Boxes(right), Box(right.BoundingBox)) ?? 0);
        _counterparts[name] = result;
        return result;
    }

    /// <summary>The definition expected in a block's mirror: its counterpart's, or null for its own.</summary>
    public static object? MirrorDefinition(CubeBlockComponent block)
    {
        try
        {
            return Counterpart(BlockFilter.BlockName(block.Entity.DebugName)) is { } c ? Definition(c.Name) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static List<CubeBlockComponent> AllBlocks(CubeGridComponent grid)
    {
        var list = new List<CubeBlockComponent>();
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            if (block is not null) list.Add(block);
        return list;
    }

    public static CellBox Box(BoundingBoxI b) => new(b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z);

    private static List<CellBox> Boxes(CubeBlockDefinition definition) =>
        definition.OccupiedGridCellsGroups.IsDefaultOrEmpty ? new List<CellBox> { Box(definition.BoundingBox) } : definition.OccupiedGridCellsGroups.Select(Box).ToList();

    private static Dictionary<string, T> ByName<T>(Func<string, string?> nameOf) where T : Definition
    {
        var map = new Dictionary<string, T>(StringComparer.Ordinal);
        var duplicate = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in Definitions.GetDefinitionsOfType<T>())
        {
            var text = definition.ToString() ?? "";
            var file = text.Substring(text.LastIndexOfAny(new[] { '\\', '/' }) + 1);
            if (nameOf(file) is not { Length: > 0 } name) continue;
            if (!map.TryAdd(name, definition)) duplicate.Add(name); // a name in two mods: ambiguous, leave it out
        }
        foreach (var name in duplicate) map.Remove(name);
        return map;
    }
}

/// <summary>One block fix asymmetry would place.</summary>
internal sealed record MirrorPlacement(string Name, PrefabDefinition Prefab, BoundingBoxI Box, Vector3I Pivot, IntegerOrientation Orientation,
    ColorHSV? Color, bool Counterpart, string Source);

/// <summary>Plans mirror blocks for the missing mirrors the asymmetry finder reports, the way vanilla symmetry places them.</summary>
internal static class MirrorPlanner
{
    private static readonly Guid GridPrefab = Guid.Parse("672d6382-207a-498f-a51c-58b370aa96cb");

    /// <summary>
    /// The block (name, prefab, orientation, pivot) that mirrors <paramref name="source"/> across the plane on
    /// <paramref name="axis"/> into <paramref name="expected"/>. Ordinary blocks: vanilla's rotation (the block's
    /// symmetries definition, then the axis reflection). Left/right blocks: the counterpart, oriented P·O·S.
    /// </summary>
    public static (MirrorPlacement? Placement, string? Problem) Predict(CubeBlockComponent source, int axis, CellBox expected)
    {
        var name = BlockFilter.BlockName(source.Entity.DebugName);
        var orientation = source.BlockOrientation;
        IntegerOrientation mirrored;
        string placeName;
        var counterpart = BlockCatalog.Counterpart(name);
        if (counterpart is { } c)
        {
            placeName = c.Name;
            var o = MirrorMath.CounterpartOrientation(ToOrient(orientation), axis, c.Axis);
            mirrored = FromOrient(o);
        }
        else
        {
            placeName = name;
            var sign = new Vector3I(axis == 0 ? -1 : 1, axis == 1 ? -1 : 1, axis == 2 ? -1 : 1);
            var symmetry = source.Definition.PlacerDefinition?.OverrideSymmetries ??
                Singleton<DefinitionManager>.Instance.GetConfiguration<BlockPlacerConfiguration>().DefaultBlockSymmetry;
            var toMirror = symmetry.GetRotationToMirror(sign);
            mirrored = new IntegerOrientation((orientation * toMirror).GetQuaternion().ReflectRotationFromSign(sign));
        }
        var prefab = BlockCatalog.Prefab(placeName);
        if (prefab is null) return (null, placeName + ": no server prefab loaded");
        var definition = counterpart is null ? source.Definition : BlockCatalog.Definition(placeName);
        if (definition is null) return (null, placeName + ": no block definition loaded");
        var box = definition.BoundingBox;
        var pivot = MirrorMath.Pivot(expected, (box.Min.X, box.Min.Y, box.Min.Z), (box.Max.X, box.Max.Y, box.Max.Z), ToOrient(mirrored));
        if (pivot is not { } p) return (null, placeName + ": its size does not fit the mirrored space");
        var cells = new BoundingBoxI(new Vector3I(expected.MinX, expected.MinY, expected.MinZ), new Vector3I(expected.MaxX, expected.MaxY, expected.MaxZ));
        return (new MirrorPlacement(placeName, prefab, cells, new Vector3I(p.X, p.Y, p.Z), mirrored, source.Color, counterpart is not null, name), null);
    }

    public static Orient ToOrient(IntegerOrientation o)
    {
        var f = Base6Directions.GetIntVector(o.Forward);
        var u = Base6Directions.GetIntVector(o.Up);
        return Orient.FromForwardUp((f.X, f.Y, f.Z), (u.X, u.Y, u.Z));
    }

    public static IntegerOrientation FromOrient(Orient o)
    {
        var (fx, fy, fz) = o.Forward;
        var (ux, uy, uz) = o.Up;
        return new IntegerOrientation(Base6Directions.GetDirection(new Vector3I(fx, fy, fz)), Base6Directions.GetDirection(new Vector3I(ux, uy, uz)));
    }

    public static bool SameOrientation(IntegerOrientation a, IntegerOrientation b) => a.Forward == b.Forward && a.Up == b.Up;

    /// <summary>Runs on the in-process server: places the planned blocks in one commit; blocked spaces are skipped.</summary>
    internal sealed class PlaceJob
    {
        private readonly Entity _grid;
        private readonly IReadOnlyList<MirrorPlacement> _placements;
        public PlaceJob(Entity serverGrid, IReadOnlyList<MirrorPlacement> placements)
        {
            _grid = serverGrid;
            _placements = placements;
        }

        public List<BoundingBoxI> Placed { get; } = new();
        public int Blocked { get; private set; }
        public string? Error { get; private set; }
        public volatile bool Done;

        public void Run<TContext>(TContext context)
        {
            try
            {
                var grid = _grid.TryGet<CubeGridComponent>(default) ?? throw new InvalidOperationException("server grid missing");
                if (!Singleton<DefinitionManager>.Instance.TryGetDefinition(GridPrefab, out Definition? gridDefinition) || gridDefinition is not PrefabDefinition gridPrefab)
                    throw new InvalidOperationException("grid prefab not loaded");
                var builder = new GridBuilder(_grid.GetSession(), gridPrefab.Get());
                foreach (var p in _placements)
                {
                    if (!grid.IsAreaEmpty(p.Box))
                    {
                        Blocked++;
                        continue;
                    }
                    var index = builder.AddBlock(p.Pivot, p.Orientation, p.Prefab);
                    builder.SetBlockColor(index, p.Color);
                    GridBuilder.AddBlockToGrid(_grid, p.Pivot, p.Orientation, builder.IterateBlocks().ElementAt(index));
                    Placed.Add(p.Box);
                }
                // Commit now: otherwise the grid registers the new blocks only when something else changes.
                grid.CommitBlockChanges();
            }
            catch (Exception error)
            {
                Error = error.GetType().Name + ": " + error.Message;
                Diag.Failed("Fix asymmetry placement", error);
            }
            Done = true;
        }
    }

    /// <summary>Runs on the in-process server: removes exactly the blocks a fix placed (same cell box).</summary>
    internal sealed class RemoveJob
    {
        private readonly Entity _grid;
        private readonly IReadOnlyList<BoundingBoxI> _boxes;
        public RemoveJob(Entity serverGrid, IReadOnlyList<BoundingBoxI> boxes)
        {
            _grid = serverGrid;
            _boxes = boxes;
        }

        public int Removed { get; private set; }
        public string? Error { get; private set; }
        public volatile bool Done;

        public void Run<TContext>(TContext context)
        {
            try
            {
                var grid = _grid.TryGet<CubeGridComponent>(default) ?? throw new InvalidOperationException("server grid missing");
                foreach (var box in _boxes)
                {
                    if (grid.CubeBlockStorage.TryGetCubeBlock(box.Min) is not { } block || block.AABB != box) continue;
                    grid.RemoveBlock(block);
                    Removed++;
                }
                grid.CommitBlockChanges();
            }
            catch (Exception error)
            {
                Error = error.GetType().Name + ": " + error.Message;
                Diag.Failed("Fix asymmetry undo", error);
            }
            Done = true;
        }
    }
}

/// <summary>Fix-asymmetry preview: planned blocks outlined (cyan, magenta for left/right swaps), skipped spaces red.</summary>
internal sealed class FixPlanOverlay : Overlay
{
    public FixPlanOverlay(CubeGridComponent root) : base(root) { }

    public override string Name => "Fix asymmetry plan";
    public override bool IncludeGroup => false;
    public List<MirrorPlacement> Plan { get; } = new();

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        Plan.Clear();
        var frame = new OverlayFrame();
        var drawing = frame.DrawingFor(grid);
        var planes = grid.GetPlanes();
        if (planes.All(p => p is null))
        {
            frame.Summary = "No symmetry planes on this grid. Set them first (Ctrl+Alt+N for CoG)";
            return frame;
        }
        var blocks = BlockCatalog.AllBlocks(grid);
        var boxes = blocks.Select(b => BlockCatalog.Box(b.AABB)).ToList();
        var issues = Asymmetry.Find(boxes, blocks.Select(b => (object?)b.Definition).ToList(), blocks.Select(b => (object?)b.Color).ToList(), planes,
            i => BlockCatalog.MirrorDefinition(blocks[i]));
        var byBox = new Dictionary<CellBox, MirrorPlacement>();
        var conflicts = new HashSet<CellBox>();
        var problems = new List<string>();
        var storage = grid.CubeBlockStorage;
        foreach (var issue in issues.Where(i => i.Kind == AsymmetryKind.Missing))
        {
            if (conflicts.Contains(issue.Expected)) continue;
            var (placement, problem) = MirrorPlanner.Predict(blocks[issue.Block], issue.Axis, issue.Expected);
            if (placement is null)
            {
                problems.Add(problem!);
                continue;
            }
            if (byBox.TryGetValue(issue.Expected, out var existing))
            {
                // Two sources want this space; keep it only if they agree.
                if (existing.Name != placement.Name || !MirrorPlanner.SameOrientation(existing.Orientation, placement.Orientation))
                {
                    byBox.Remove(issue.Expected);
                    conflicts.Add(issue.Expected);
                }
                continue;
            }
            if (!IsEmpty(storage, placement.Box))
            {
                problems.Add(placement.Name + " at " + placement.Box.Min + ": space partly taken");
                drawing.Boxes.Add((placement.Box, Palette.Red, 2f));
                continue;
            }
            byBox[issue.Expected] = placement;
        }
        foreach (var box in conflicts) drawing.Boxes.Add((new BoundingBoxI(new Vector3I(box.MinX, box.MinY, box.MinZ), new Vector3I(box.MaxX, box.MaxY, box.MaxZ)), Palette.Red, 2f));
        Plan.AddRange(byBox.Values);
        var c = GridMath.CellSize;
        foreach (var p in Plan)
        {
            drawing.Boxes.Add((p.Box, p.Counterpart ? Palette.Magenta : Palette.Cyan, 2.5f));
            if (p.Counterpart)
                drawing.Texts.Add((new Vector3((float)((p.Box.Min.X + p.Box.Max.X) / 2.0 * c), (float)((p.Box.Max.Y + 1.5) * c), (float)((p.Box.Min.Z + p.Box.Max.Z) / 2.0 * c)),
                    p.Source + " → " + p.Name, Palette.Magenta));
        }
        var swaps = Plan.Count(p => p.Counterpart);
        var skipped = problems.Count + conflicts.Count;
        frame.Summary = Plan.Count == 0 && skipped == 0
            ? "Nothing to fix: every block has its mirror"
            : Plan.Count + " block" + (Plan.Count == 1 ? "" : "s") + " to place" + (swaps > 0 ? " (" + swaps + " left/right swap" + (swaps == 1 ? "" : "s") + ", magenta)" : "") +
              (skipped > 0 ? "; " + skipped + " skipped (red): " + string.Join("; ", problems.Concat(conflicts.Select(_ => "conflicting mirrors")).Distinct().Take(3)) : "") +
              ". Apply to place them";
        return frame;
    }

    private static bool IsEmpty(ICubeBlockStorage storage, BoundingBoxI box)
    {
        for (var x = box.Min.X; x <= box.Max.X; x++)
        for (var y = box.Min.Y; y <= box.Max.Y; y++)
        for (var z = box.Min.Z; z <= box.Max.Z; z++)
            if (!storage.IsPositionEmpty(new Vector3I(x, y, z))) return false;
        return true;
    }
}

internal sealed partial class InspectTools
{
    private const int MaxFixBlocks = 500;
    private const int MaxUndoBlocks = 64;
    private (WeakReference<CubeGridComponent> Client, WeakReference<Entity> Server, List<BoundingBoxI> Boxes)? _lastFix;

    /// <summary>Shows what fix asymmetry would place on the looked-at grid (nothing changes yet).</summary>
    public string PlanFix() => _overlays.Start(new FixPlanOverlay(TargetGrid())) + ". Live until turned off";

    internal string PlanFixFor(CubeGridComponent grid) => _overlays.Start(new FixPlanOverlay(grid));

    /// <summary>Places the planned blocks on the in-process server (single-player or host). Plan first.</summary>
    public void ApplyFix(Action<string> report)
    {
        var plan = _overlays.CurrentAs<FixPlanOverlay>() ?? throw new InvalidOperationException("Plan the fix first (Fix asymmetry: plan) and check the outlines");
        if (!plan.Root.TryGetTarget(out var grid)) throw new InvalidOperationException("The grid is gone");
        var placements = plan.Plan.ToList();
        if (placements.Count == 0) throw new InvalidOperationException("Nothing to place");
        if (placements.Count > MaxFixBlocks) throw new InvalidOperationException(placements.Count + " blocks is more than one fix places (" + MaxFixBlocks + "); fix part of the grid by hand first");
        var (replication, replay) = ServerRename.ClientReplication(grid.Entity.GetSession(), "Fix asymmetry");
        var server = ServerRename.ServerEntityOf(replay, grid.Entity);
        var job = new MirrorPlanner.PlaceJob(server, placements);
        ServerRename.Post(replication, job);
        Await(() => job.Done, () =>
        {
            if (job.Error is not null) return "Fix failed: " + job.Error + ". Nothing may have been placed; check the SE2 log";
            _lastFix = (new WeakReference<CubeGridComponent>(grid), new WeakReference<Entity>(server), job.Placed.ToList());
            _overlays.Stop();
            return "Placed " + job.Placed.Count + " mirror block" + (job.Placed.Count == 1 ? "" : "s") +
                (job.Blocked > 0 ? "; " + job.Blocked + " skipped (space taken on the server)" : "") +
                (job.Placed.Count <= MaxUndoBlocks ? ". Undo is available" : ". Too many to undo automatically");
        }, report);
    }

    /// <summary>Removes the blocks the last fix placed (up to 64; small batches only, see the README).</summary>
    public void UndoFix(Action<string> report)
    {
        if (_lastFix is not { } last || !last.Server.TryGetTarget(out var server) || !last.Client.TryGetTarget(out var client))
            throw new InvalidOperationException("No fix to undo");
        if (last.Boxes.Count > MaxUndoBlocks) throw new InvalidOperationException("The last fix placed " + last.Boxes.Count + " blocks; undo handles up to " + MaxUndoBlocks);
        var (replication, _) = ServerRename.ClientReplication(client.Entity.GetSession(), "Undo fix");
        var job = new MirrorPlanner.RemoveJob(server, last.Boxes);
        ServerRename.Post(replication, job);
        _lastFix = null;
        Await(() => job.Done, () => job.Error is not null ? "Undo failed: " + job.Error : "Removed " + job.Removed + " block(s) the fix placed", report);
    }

    /// <summary>
    /// Self-check: predicts the mirror of every block that already has its twin and compares block type and
    /// orientation with the twin. Use it on a ship built with vanilla symmetry: mismatches show where the
    /// mirror rules differ from the game (symmetric blocks may legitimately differ in orientation only).
    /// </summary>
    public string CheckMirrors() => CheckMirrorsFor(TargetGrid());

    internal string CheckMirrorsFor(CubeGridComponent grid)
    {
        var planes = grid.GetPlanes();
        if (planes.All(p => p is null)) throw new InvalidOperationException("No symmetry planes on this grid");
        var blocks = BlockCatalog.AllBlocks(grid);
        var index = new Dictionary<CellBox, CubeBlockComponent>();
        foreach (var b in blocks) index[BlockCatalog.Box(b.AABB)] = b;
        int checkedPairs = 0, typeMismatch = 0, orientationMismatch = 0, unpredictable = 0;
        var worst = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var axis = 0; axis < 3; axis++)
        {
            if (planes[axis] is not { } distance) continue;
            foreach (var block in blocks)
            {
                var expected = Asymmetry.Mirror(BlockCatalog.Box(block.AABB), axis, distance);
                if (!index.TryGetValue(expected, out var twin) || ReferenceEquals(twin, block)) continue;
                checkedPairs++;
                var (placement, _) = MirrorPlanner.Predict(block, axis, expected);
                if (placement is null)
                {
                    unpredictable++;
                    continue;
                }
                var name = BlockFilter.BlockName(block.Entity.DebugName);
                if (placement.Name != BlockFilter.BlockName(twin.Entity.DebugName))
                {
                    typeMismatch++;
                    worst[name] = worst.GetValueOrDefault(name) + 1;
                }
                else if (!MirrorPlanner.SameOrientation(placement.Orientation, twin.BlockOrientation))
                {
                    orientationMismatch++;
                    worst[name] = worst.GetValueOrDefault(name) + 1;
                }
            }
        }
        var top = string.Join(", ", worst.OrderByDescending(w => w.Value).Take(5).Select(w => w.Key + " ×" + w.Value));
        return checkedPairs + " mirrored pairs checked: " + typeMismatch + " block type, " + orientationMismatch + " orientation mismatches" +
            (unpredictable > 0 ? ", " + unpredictable + " not predictable" : "") + (top.Length > 0 ? ". Most: " + top : "");
    }

    /// <summary>Polls <paramref name="done"/> on the UI thread, then reports <paramref name="result"/>; gives up after 10 s.</summary>
    private static void Await(Func<bool> done, Func<string> result, Action<string> report)
    {
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (done())
            {
                timer.Stop();
                report(result());
            }
            else if (DateTime.UtcNow - started > TimeSpan.FromSeconds(10))
            {
                timer.Stop();
                report("No reply from the server after 10 s; check the grid and the SE2 log");
            }
        };
        timer.Start();
    }
}
