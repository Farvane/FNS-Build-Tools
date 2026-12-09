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
    private static Dictionary<CubeBlockDefinition, string>? _names;
    private static readonly Dictionary<string, (string Name, int Axis, bool Guessed)?> _counterparts = new(StringComparer.Ordinal);

    /// <summary>Forgets everything; called when a world loads (its mods may differ).</summary>
    public static void Reset()
    {
        _prefabs = null;
        _definitions = null;
        _names = null;
        _counterparts.Clear();
    }

    private static DefinitionManager Definitions => Singleton<DefinitionManager>.Instance;

    public static PrefabDefinition? Prefab(string name)
    {
        // Trim: Keen ships "ConveyorCrossJunction50 _Server.def".
        _prefabs ??= ByName<PrefabDefinition>(file => file.EndsWith("_Server.def", StringComparison.Ordinal) ? file.Substring(0, file.Length - "_Server.def".Length).Trim() : null);
        return _prefabs.TryGetValue(name, out var p) ? p : null;
    }

    public static CubeBlockDefinition? Definition(string name)
    {
        _definitions ??= ByName<CubeBlockDefinition>(DefinitionFileName);
        return _definitions.TryGetValue(name, out var d) ? d : null;
    }

    /// <summary>
    /// The block's type name from its definition's file ("ConveyorStraight50_ConveyorFunctionalBlockDefinition.def" →
    /// "ConveyorStraight50"). Blocks spawned from prefabs or blueprints carry the debug name "Root Entity", so the
    /// entity name is only the fallback.
    /// </summary>
    public static string NameOf(CubeBlockComponent block)
    {
        if (_names is null)
        {
            _names = new Dictionary<CubeBlockDefinition, string>(ReferenceEqualityComparer.Instance);
            foreach (var definition in Definitions.GetDefinitionsOfTypeAndDescendants<CubeBlockDefinition>())
                if (DefinitionFileName(FileOf(definition)) is { Length: > 0 } n) _names[definition] = n;
        }
        try
        {
            if (_names.TryGetValue(block.Definition, out var name)) return name;
        }
        catch (Exception)
        {
            // fall through to the entity name
        }
        return BlockFilter.BlockName(block.Entity.DebugName);
    }

    private static string? DefinitionFileName(string file)
    {
        var cut = file.LastIndexOf('_');
        return cut > 0 && file.EndsWith("Definition.def", StringComparison.Ordinal) ? file.Substring(0, cut).Trim() : null;
    }

    private static string FileOf(Definition definition)
    {
        var text = definition.ToString() ?? "";
        return text.Substring(text.LastIndexOfAny(new[] { '\\', '/' }) + 1);
    }

    /// <summary>
    /// The block's left/right counterpart name and chirality axis, or null. Guessed: the shapes did not single
    /// out one axis (symmetric occupancy or no fit), so X (left/right) was assumed.
    /// </summary>
    public static (string Name, int Axis, bool Guessed)? Counterpart(string name)
    {
        if (_counterparts.TryGetValue(name, out var known)) return known;
        (string, int, bool)? result = null;
        if (MirrorMath.CounterpartName(name) is { } other && Prefab(other) is not null && Definition(name) is { } left && Definition(other) is { } right)
        {
            var axes = MirrorMath.ChiralAxes(Boxes(left), Box(left.BoundingBox), Boxes(right), Box(right.BoundingBox));
            result = (other, axes.Contains(0) || axes.Count == 0 ? 0 : axes[0], axes.Count != 1);
        }
        _counterparts[name] = result;
        return result;
    }

    /// <summary>The cell SE2 takes as the block's pivot: its grid-relative position / 0.25 (ComputeBlockBoundsAndRotation).</summary>
    public static Vector3I PivotOf(CubeBlockComponent block) => (Vector3I)(block.Entity.Data.Get<Keen.VRage.Core.RelativeTransform>().Position / 0.25f);

    /// <summary>True when the pivot maths puts this existing block exactly where it is (guards placement).</summary>
    public static bool PivotMathHolds(CubeBlockComponent block)
    {
        var box = block.Definition.BoundingBox;
        var pivot = MirrorMath.Pivot(Box(block.AABB), (box.Min.X, box.Min.Y, box.Min.Z), (box.Max.X, box.Max.Y, box.Max.Z), MirrorPlanner.ToOrient(block.BlockOrientation));
        var actual = PivotOf(block);
        return pivot is { } p && p.X == actual.X && p.Y == actual.Y && p.Z == actual.Z;
    }

    /// <summary>The definition expected in a block's mirror: its counterpart's, or null for its own.</summary>
    public static object? MirrorDefinition(CubeBlockComponent block)
    {
        try
        {
            return Counterpart(BlockCatalog.NameOf(block)) is { } c ? Definition(c.Name) : null;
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

    internal static List<CellBox> Boxes(CubeBlockDefinition definition) =>
        definition.OccupiedGridCellsGroups.IsDefaultOrEmpty ? new List<CellBox> { Box(definition.BoundingBox) } : definition.OccupiedGridCellsGroups.Select(Box).ToList();

    private static Dictionary<string, T> ByName<T>(Func<string, string?> nameOf) where T : Definition
    {
        var map = new Dictionary<string, T>(StringComparer.Ordinal);
        var duplicate = new HashSet<string>(StringComparer.Ordinal);
        // Descendants too: functional blocks use subclasses of CubeBlockDefinition (GetDefinitionsOfType is exact).
        foreach (var definition in Definitions.GetDefinitionsOfTypeAndDescendants<T>())
        {
            if (nameOf(FileOf(definition)) is not { Length: > 0 } name) continue;
            if (!map.TryAdd(name, definition)) duplicate.Add(name); // a name in two mods: ambiguous, leave it out
        }
        foreach (var name in duplicate) map.Remove(name);
        return map;
    }
}

/// <summary>One block fix asymmetry would place.</summary>
internal sealed record MirrorPlacement(string Name, PrefabDefinition Prefab, BoundingBoxI Box, Vector3I Pivot, IntegerOrientation Orientation,
    ColorHSV? Color, bool Counterpart, string Source, CubeBlockComponent SourceBlock, int? ChiralAxis, bool AxisGuessed);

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
        var name = BlockCatalog.NameOf(source);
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
        return (new MirrorPlacement(placeName, prefab, cells, new Vector3I(p.X, p.Y, p.Z), mirrored, source.Color, counterpart is not null, name, source,
            counterpart?.Axis, counterpart?.Guessed ?? false), null);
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
        /// <summary>Placed blocks whose cell box differs from the plan (pivot convention wrong).</summary>
        public int Misplaced { get; private set; }
        public string? Error { get; private set; }
        /// <summary>Why the game's rules refused the fix (creative only, owner, safe zone); nothing was placed.</summary>
        public string? Refused { get; private set; }
        public volatile bool Done;

        public void Run<TContext>(TContext context)
        {
            Refused = ServerRules.Check(_grid, ServerRules.Need.Creative | ServerRules.Need.Owner | ServerRules.Need.PlaceBlocks,
                _placements.Select(p => p.Box));
            if (Refused is null) Place();
            Done = true;
        }

        private void Place()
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
                foreach (var box in Placed)
                    if (grid.CubeBlockStorage.TryGetCubeBlock(box.Min) is not { } placed || placed.AABB != box) Misplaced++;
                if (Misplaced > 0) Diag.Info("Fix asymmetry: " + Misplaced + " placed block(s) are not where the plan put them");
            }
            catch (Exception error)
            {
                Error = error.GetType().Name + ": " + error.Message;
                Diag.Failed("Fix asymmetry placement", error);
            }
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
        /// <summary>Why the game's rules refused the undo; nothing was removed.</summary>
        public string? Refused { get; private set; }
        public volatile bool Done;

        public void Run<TContext>(TContext context)
        {
            Refused = ServerRules.Check(_grid, ServerRules.Need.Creative | ServerRules.Need.Owner | ServerRules.Need.RemoveBlocks, _boxes);
            if (Refused is null) Remove();
            Done = true;
        }

        private void Remove()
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
                    p.Source + " → " + p.Name + " (mirror axis " + "XYZ"[p.ChiralAxis ?? 0] + (p.AxisGuessed ? ", guessed" : "") + ")", Palette.Magenta));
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
        // Guard: the pivot maths must reproduce where each source block already is, or placements would land offset.
        var unsafeSources = placements.Where(p => !BlockCatalog.PivotMathHolds(p.SourceBlock)).Select(p => p.Source).Distinct().ToList();
        if (unsafeSources.Count > 0)
            throw new InvalidOperationException("Not placed: the pivot maths does not match " + string.Join(", ", unsafeSources.Take(4)) +
                ". Run Check mirror rules and report it");
        var (replication, replay) = ServerRename.ClientReplication(grid.Entity.GetSession(), "Fix asymmetry");
        var server = ServerRename.ServerEntityOf(replay, grid.Entity);
        var job = new MirrorPlanner.PlaceJob(server, placements);
        ServerRename.Post(replication, job);
        Await(() => job.Done, () =>
        {
            if (job.Refused is not null) return "Fix not applied: " + job.Refused + ". Nothing was placed";
            if (job.Error is not null) return "Fix failed: " + job.Error + ". Nothing may have been placed; check the SE2 log";
            _lastFix = (new WeakReference<CubeGridComponent>(grid), new WeakReference<Entity>(server), job.Placed.ToList());
            _overlays.Stop();
            return "Placed " + job.Placed.Count + " mirror block" + (job.Placed.Count == 1 ? "" : "s") +
                (job.Blocked > 0 ? "; " + job.Blocked + " skipped (space taken on the server)" : "") +
                (job.Misplaced > 0 ? "; WARNING " + job.Misplaced + " not where planned (see the SE2 log)" : "") +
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
        Await(() => job.Done, () =>
        {
            if (job.Refused is not null) return "Undo refused: " + job.Refused + ". Nothing was removed";
            _lastFix = null;
            return job.Error is not null ? "Undo failed: " + job.Error : "Removed " + job.Removed + " block(s) the fix placed";
        }, report);
    }

    /// <summary>
    /// Self-check: predicts the mirror of every block that already has its twin and compares block type and
    /// orientation with the twin. Use it on a ship built with vanilla symmetry: mismatches show where the
    /// mirror rules differ from the game (symmetric blocks may legitimately differ in orientation only).
    /// </summary>
    public string CheckMirrors() => CheckMirrorsFor(TargetGrid());

    /// <param name="planes">Planes to check against instead of the grid's own (test seam: planes at CoG without writing them).</param>
    internal string CheckMirrorsFor(CubeGridComponent grid, int?[]? planes = null)
    {
        planes ??= grid.GetPlanes();
        if (planes.All(p => p is null)) throw new InvalidOperationException("No symmetry planes on this grid");
        var blocks = BlockCatalog.AllBlocks(grid);
        var index = new Dictionary<CellBox, CubeBlockComponent>();
        foreach (var b in blocks) index[BlockCatalog.Box(b.AABB)] = b;
        int checkedPairs = 0, typeMismatch = 0, orientationMismatch = 0, sameFootprint = 0, unpredictable = 0;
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
                var name = BlockCatalog.NameOf(block);
                if (placement.Name != BlockCatalog.NameOf(twin))
                {
                    typeMismatch++;
                    worst[name] = worst.GetValueOrDefault(name) + 1;
                }
                else if (!MirrorPlanner.SameOrientation(placement.Orientation, twin.BlockOrientation))
                {
                    // Same footprint in both orientations (a symmetric block turned): likely equivalent, counted apart.
                    var boxes = BlockCatalog.Boxes(twin.Definition);
                    if (MirrorMath.RotatedCells(boxes, MirrorPlanner.ToOrient(placement.Orientation))
                        .SetEquals(MirrorMath.RotatedCells(boxes, MirrorPlanner.ToOrient(twin.BlockOrientation))))
                        sameFootprint++;
                    else
                    {
                        orientationMismatch++;
                        worst[name] = worst.GetValueOrDefault(name) + 1;
                    }
                }
            }
        }
        var top = string.Join(", ", worst.OrderByDescending(w => w.Value).Take(5).Select(w => w.Key + " ×" + w.Value));
        // Catalog and pivot self-checks over every block type on the grid.
        var noDefinition = new SortedSet<string>(StringComparer.Ordinal);
        var otherDefinition = new SortedSet<string>(StringComparer.Ordinal);
        var noPrefab = new SortedSet<string>(StringComparer.Ordinal);
        var pairs = new SortedSet<string>(StringComparer.Ordinal);
        var pivotWrong = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var block in blocks)
        {
            var name = BlockCatalog.NameOf(block);
            var definition = BlockCatalog.Definition(name);
            if (definition is null) noDefinition.Add(name);
            else if (!ReferenceEquals(definition, block.Definition)) otherDefinition.Add(name);
            if (BlockCatalog.Prefab(name) is null) noPrefab.Add(name);
            if (BlockCatalog.Counterpart(name) is { } c) pairs.Add(name + "→" + c.Name + " axis " + "XYZ"[c.Axis] + (c.Guessed ? " (guessed)" : ""));
            if (!BlockCatalog.PivotMathHolds(block)) pivotWrong.Add(name);
        }
        string List(string label, SortedSet<string> set) => set.Count == 0 ? "" : "; " + label + " " + set.Count + ": " + string.Join(", ", set.Take(4));
        return checkedPairs + " mirrored pairs checked: " + typeMismatch + " block type, " + orientationMismatch + " orientation mismatches" +
            (sameFootprint > 0 ? " (+" + sameFootprint + " turned but same footprint)" : "") +
            (unpredictable > 0 ? ", " + unpredictable + " not predictable" : "") + (top.Length > 0 ? ". Most: " + top : "") +
            ". Pivot maths " + (pivotWrong.Count == 0 ? "matches every block" : "WRONG for") + List("", pivotWrong) +
            List("no definition", noDefinition) + List("different definition instance", otherDefinition) + List("no prefab", noPrefab) +
            List("left/right pairs", pairs);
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
