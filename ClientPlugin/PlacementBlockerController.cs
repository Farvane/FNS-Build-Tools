using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Input;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;

namespace Farvane.BuildTools;

/// <summary>
/// Placement blocker marks: while on, a place click the game refuses outlines the blocks that are in the way. The
/// marks stay until the next refused click, which replaces them (or clears them when no block is in the way).
/// <para>
/// A refused click is read in a prefix on the block placer's <c>Build</c> input handler, with the handler's own
/// conditions (<c>OnPrefabCannotPlace</c> is too small to patch safely: the JIT may inline it). Blockers are found the
/// way the game's validation finds them: the placement's occupied cell groups against the target grid's block storage,
/// and the placement's colliders against the physics scene (other grids, and moving parts on the same grid).
/// Drawing runs in the block placer's draw job from an immutable snapshot, so marks show while a block is equipped.
/// </para>
/// </summary>
internal sealed class PlacementBlockerController : IDisposable
{
    private const string Label = "[FNS Build Tools] ";
    private const string HarmonyId = SymmetryController.OwnerId + ".blockers";
    private const int MaxDrawn = 200;
    private const int MaxLabels = 12;
    private const long MaxCells = 2_000_000;
    private const long NoteMs = 8000;
    private const int MaxHookFailures = 3;

    private static readonly AccessTools.FieldRef<BlockPlacerEntityComponent, UI3DSessionComponent> Ui3d =
        Reflect.FieldRef<BlockPlacerEntityComponent, UI3DSessionComponent>("_ui3D");
    private static readonly AccessTools.FieldRef<GridPlacementTarget, CubeGridComponent> TargetGrid =
        Reflect.FieldRef<GridPlacementTarget, CubeGridComponent>("_grid");

    private static readonly ColorSRGB ColorBlock = new(0xE0, 0x3C, 0x31, 0xFF);
    private static readonly ColorSRGB ColorCells = new(0xF2, 0xC9, 0x4C, 0xFF);
    private static readonly ColorSRGB ColorNote = new(0xE9, 0x65, 0x12, 0xFF);
    private static readonly ColorSRGB ColorBehind = new(0xF2, 0xF2, 0xF2, 0x50);

    private static PlacementBlockerController? _instance;
    private readonly Harmony? _harmony;
    private readonly string? _unavailable;
    private Snapshot? _snapshot;
    private volatile bool _enabled;
    private int _hookFailures;
    private int _collisionFailed;
    private int _drawFailed;

    public PlacementBlockerController(SymmetryController context, bool enabled)
    {
        if (!context.IsSupported)
        {
            _unavailable = "Placement blocker marks need the block placer hooks, which are off in this game build";
            return;
        }
        try
        {
            var build = AccessTools.Method(typeof(BlockPlacerEntityComponent), "Build", new[] { typeof(bool), typeof(ControlActivation) })
                ?? throw new InvalidOperationException("Block placer build hook not found");
            var draw = AccessTools.Method(typeof(BlockPlacerEntityComponent), "DrawBlockPlacement", Type.EmptyTypes)
                ?? throw new InvalidOperationException("Block placer draw hook not found");
            _harmony = new Harmony(HarmonyId);
            _harmony.Patch(build, prefix: new HarmonyMethod(typeof(PlacementBlockerController), nameof(OnBuild)));
            _harmony.Patch(draw, postfix: new HarmonyMethod(typeof(PlacementBlockerController), nameof(OnDraw)));
            _instance = this;
            _enabled = enabled;
        }
        catch (Exception error)
        {
            _unavailable = "Placement blocker marks unavailable in this game build (" + error.Message + ")";
            Log.Default.WriteLine(Label + _unavailable);
            _harmony?.UnpatchAll(HarmonyId);
        }
    }

    public bool IsOn => _enabled;

    /// <summary>What the last refused placement found, for the tools screen; null when off or nothing was refused yet.</summary>
    public string? Summary => _enabled ? Volatile.Read(ref _snapshot)?.Summary : null;

    /// <summary>Turns the marks on or off. Off also removes the marks that are showing.</summary>
    public string Toggle()
    {
        if (_unavailable is not null) throw new InvalidOperationException(_unavailable);
        _enabled = !_enabled;
        Volatile.Write(ref _snapshot, null);
        Volatile.Write(ref _hookFailures, 0);
        return _enabled
            ? "Placement blocker marks on: when a placement fails, the blocks in the way are outlined red until the next failed placement"
            : "Placement blocker marks off";
    }

    // ---- The refused click (block placer input handler; not the UI thread) ----

    // Never throw here: an exception in a prefix would stop the game's own Build from running.
    private static void OnBuild(BlockPlacerEntityComponent __instance, bool __0, ControlActivation __1)
    {
        var self = _instance;
        if (self is null || !self._enabled || !__0 || __1 != ControlActivation.Start) return;
        if (Volatile.Read(ref self._hookFailures) >= MaxHookFailures) return;
        try
        {
            // Names come from the block catalog, which belongs to the UI thread like every other scan.
            if (self.Examine(__instance) is { } finding) Dispatcher.UIThread.Post(() => self.Publish(finding));
        }
        catch (Exception error)
        {
            var failures = Interlocked.Increment(ref self._hookFailures);
            Log.Default.WriteLine(Label + "Placement blocker check failed (" + failures + " of " + MaxHookFailures + " before it turns off): " + error);
        }
    }

    private static readonly FieldInfo? PendingPaste = AccessTools.Field(typeof(BlockPlacerEntityComponent), "_pendingPaste");

    /// <summary>A paste the server has not answered yet: the game ignores clicks until it has.</summary>
    private static bool PasteInFlight(BlockPlacerEntityComponent placer)
    {
        // _pendingPaste is a nullable engine Task struct; boxed, it is the task or null.
        if (!placer.IsPasteMode || PendingPaste?.GetValue(placer) is not { } task) return false;
        return task.GetType().GetProperty("IsCompleted")?.GetValue(task) is false;
    }

    /// <summary>What is in the way of the placement the placer shows now, or null when the game would place it.</summary>
    private Finding? Examine(BlockPlacerEntityComponent placer)
    {
        // The game's Build returns before placing in these cases; they are not placements.
        if (PasteInFlight(placer)) return null;
        if (placer.Building is { Mode: BlockPlacementBuilding.BuildModeEnum.Delete }) return null;
        if (placer.Symmetry?.Setup is not null) return null;
        var validation = placer.Validation;
        var prefab = placer.ActivePrefab;
        if (validation is null || prefab is null) return null;
        var result = validation.CanPlace;
        // The second case is a free-floating preview without new-grid mode: nothing to build on.
        var refused = result != BuildResultEnum.Success ||
            (placer.Building is null && !placer.NewGridMode && validation.NewGrid && !validation.SupportedInVoxel && !placer.IsPasteMode);
        if (!refused) return null;

        var transforms = placer.Transforms;
        var target = placer.AlignedGrid?.Target;
        var grid = target is GridPlacementTarget gridTarget && TargetGrid(gridTarget) is { GridClosing: false } found ? found : null;
        var hits = new List<Hit>();
        var flags = (int)result;
        var truncated = false;
        bool cellBlockers = false, collisionBlockers = false;

        if (result.HasFlag(BuildResultEnum.FailedOccupiedGridCells) && grid is not null)
        {
            // As BlockPlacementValidation.CheckGridPositionsAreEmpty: each occupied cell group, rotated and moved to the mounted position.
            var matrix = transforms.Rotation;
            matrix.Translation = transforms.GetMountedPosition();
            var footprint = new List<CellBox>();
            foreach (var group in prefab.OccupiedGridCellsGroups)
                footprint.Add(BlockCatalog.Box(BoundingBoxI.TransformMaxInclusive(group, matrix)));
            var storage = grid.CubeBlockStorage;
            foreach (var conflict in PlacementBlockers.Find(footprint, (x, y, z) => storage.TryGetCubeBlock(new Vector3I(x, y, z)), MaxCells, out truncated))
            {
                var c = conflict.Cells;
                hits.Add(new Hit(conflict.Occupant, new BoundingBoxI(new Vector3I(c.MinX, c.MinY, c.MinZ), new Vector3I(c.MaxX, c.MaxY, c.MaxZ)), false));
            }
            cellBlockers = hits.Count > 0;
        }

        if (result.HasFlag(BuildResultEnum.FailedOccupiedCollision) && Volatile.Read(ref _collisionFailed) == 0)
        {
            try
            {
                // As BlockPlacementValidation.CheckCollision: a placement that starts a new grid ignores no grid.
                var targetRoot = validation.NewGrid ? null : target?.RootEntity;
                var before = hits.Count;
                PlacementCollision.Find(placer.Entity, prefab, transforms.SnappedTransform, targetRoot, hits);
                collisionBlockers = hits.Count > before;
            }
            catch (Exception error)
            {
                // Engine internals moved: cell blockers still work.
                if (Interlocked.Exchange(ref _collisionFailed, 1) == 0)
                    Log.Default.WriteLine(Label + "Collision blockers are off in this game build: " + error);
            }
        }

        return new Finding(hits, flags, cellBlockers, collisionBlockers, truncated, transforms.SnappedTransform.Position);
    }

    /// <summary>Replaces the marks with this finding's (none when no block is in the way). UI thread.</summary>
    private void Publish(Finding finding)
    {
        if (!_enabled) return;
        try
        {
            var marks = new List<Mark>();
            var names = new List<string>();
            var seen = new Dictionary<CubeBlockComponent, int>(ReferenceEqualityComparer.Instance);
            foreach (var hit in finding.Hits)
            {
                if (hit.Block.Grid is not { GridClosing: false } grid) continue;
                if (seen.TryGetValue(hit.Block, out var index))
                {
                    // The same block through both checks: keep the cell box, note the moving part.
                    if (hit.MovingPart && !marks[index].Label.EndsWith(MovingPartSuffix, StringComparison.Ordinal))
                        marks[index] = marks[index] with { Label = marks[index].Label + MovingPartSuffix };
                    continue;
                }
                var name = BlockCatalog.NameOf(hit.Block);
                names.Add(name);
                seen[hit.Block] = marks.Count;
                marks.Add(new Mark(new WeakReference<CubeGridComponent>(grid), new WeakReference<CubeBlockComponent>(hit.Block),
                    hit.Block.AABB, hit.Cells, name + (hit.MovingPart ? MovingPartSuffix : "")));
            }
            var reasons = PlacementBlockers.OtherReasons(finding.Flags, finding.CellBlockers, finding.CollisionBlockers);
            var summary = PlacementBlockers.Summary(names, reasons, finding.Truncated);
            var note = marks.Count == 0 ? "Blocked: " + summary : reasons.Count > 0 ? "Also: " + string.Join("; ", reasons) : null;
            Volatile.Write(ref _snapshot, new Snapshot(marks.ToArray(), note, finding.NoteAt, Environment.TickCount64 + NoteMs, summary));
        }
        catch (Exception error)
        {
            Log.Default.WriteLine(Label + "Placement blocker marks failed: " + error);
        }
    }

    private const string MovingPartSuffix = " (moving part)";

    /// <summary>
    /// Script seam for the in-game test: runs the check as a place click on <paramref name="placer"/> would, shows
    /// its marks and returns what it found ("would place" when the game would accept the click).
    /// </summary>
    internal string CheckNow(BlockPlacerEntityComponent placer)
    {
        if (Examine(placer) is not { } finding) return "would place";
        Publish(finding);
        return Volatile.Read(ref _snapshot)?.Summary ?? "(marks are off)";
    }

    /// <summary>Script seam: the marks now showing, as "label @ block box / shared cells".</summary>
    internal IReadOnlyList<string> DescribeMarks() =>
        (Volatile.Read(ref _snapshot)?.Marks ?? Array.Empty<Mark>())
            .Select(m => m.Label + " @ " + m.Box.Min + ".." + m.Box.Max + (m.Cells is { } c ? " / cells " + c.Min + ".." + c.Max : "")).ToList();

    // ---- Drawing (block placer draw job; never throw, never mutate state) ----

    private static void OnDraw(BlockPlacerEntityComponent __instance)
    {
        var self = _instance;
        if (self is null || !self._enabled || Volatile.Read(ref self._drawFailed) != 0) return;
        try
        {
            self.Draw(__instance);
        }
        catch (Exception error)
        {
            if (Interlocked.Exchange(ref self._drawFailed, 1) == 0)
                Log.Default.WriteLine(Label + "Placement blocker marks disabled after an error: " + error);
        }
    }

    private void Draw(BlockPlacerEntityComponent placer)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        if (snapshot is null) return;
        var ui3d = Ui3d(placer);
        if (ui3d is null) return;
        Font font = placer.Definition.BuildDimensionsFont;
        int drawn = 0, labels = 0;
        foreach (var mark in snapshot.Marks)
        {
            if (drawn >= MaxDrawn) break;
            // A blocker that was removed since no longer needs its mark.
            if (!mark.Grid.TryGetTarget(out var grid) || grid.GridClosing) continue;
            if (!mark.Block.TryGetTarget(out var block) || block.IsDestroyed || !ReferenceEquals(block.Grid, grid)) continue;
            drawn++;
            var wt = EntityTransformFunctions.GetWorldTransform(grid.Entity.Data);
            UI3DDefaultRendering.DrawSelectionOutline(ui3d, CubeGridCoords.GridToWorldOriented(mark.Box, wt), ColorBlock, 3f, ColorBehind, 0.75f, 0.2f);
            if (mark.Cells is { } cells && cells != mark.Box)
                UI3DDefaultRendering.DrawSelectionOutline(ui3d, CubeGridCoords.GridToWorldOriented(cells, wt), ColorCells, 1.5f, ColorBehind, 0.5f, 0.2f);
            if (labels++ >= MaxLabels) continue;
            const float c = (float)GridMath.CellSize;
            var top = new Vector3((mark.Box.Min.X + mark.Box.Max.X) / 2f * c, (mark.Box.Max.Y + 1.5f) * c, (mark.Box.Min.Z + mark.Box.Max.Z) / 2f * c);
            var position = CubeGridCoords.LocalToWorld(top, wt);
            ui3d.AddText(in position, mark.Label, ColorBlock, font, 1.2f, IMeshConsumer.TextAlignmentEnum.AlignCenter, false, false, default);
        }
        if (snapshot.Note is { } note && Environment.TickCount64 < snapshot.NoteUntilMs)
        {
            var at = snapshot.NoteAt;
            ui3d.AddText(in at, note, ColorNote, font, 1.2f, IMeshConsumer.TextAlignmentEnum.AlignCenter, false, false, default);
        }
    }

    public void Dispose()
    {
        _enabled = false;
        Volatile.Write(ref _snapshot, null);
        _harmony?.UnpatchAll(HarmonyId);
        if (ReferenceEquals(_instance, this)) _instance = null;
    }

    /// <summary>A block in the way: the placement cells it takes (cell check) or a collider hit (collision check).</summary>
    internal sealed record Hit(CubeBlockComponent Block, BoundingBoxI? Cells, bool MovingPart);

    private sealed record Mark(WeakReference<CubeGridComponent> Grid, WeakReference<CubeBlockComponent> Block, BoundingBoxI Box, BoundingBoxI? Cells, string Label);

    private sealed record Snapshot(Mark[] Marks, string? Note, Vector3D NoteAt, long NoteUntilMs, string Summary);

    private sealed record Finding(List<Hit> Hits, int Flags, bool CellBlockers, bool CollisionBlockers, bool Truncated, Vector3D NoteAt);
}

/// <summary>
/// The collision half of the blocker check, as BlockPlacementTester.CanBlockBePlaced runs it: the placement's
/// colliders queried against the physics scene, each hit mapped back to its block. Kept in its own class so a game
/// update that moves one of these engine types fails this call only (the caller catches it and keeps cell blockers).
/// </summary>
internal static class PlacementCollision
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Find(Entity placer, ActiveBundleData prefab, WorldTransform transform, Entity? targetRoot, List<PlacementBlockerController.Hit> hits)
    {
        var session = placer.GetSession();
        var physics = session.Get<IPhysics>();
        var config = Singleton<DefinitionManager>.Instance.GetConfiguration<BlockPlacerConfiguration>();
        var filter = config.CollisionCheckLayers.Filter;
        var found = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
        // The block itself: blocks of the target grid touch it by design, so there only moving parts count.
        Query(session, physics, prefab.MainCollider, transform, config.BuildCollisionCheckSeparatingDistance, filter, targetRoot, found, hits);
        // Its own moving part (a rotor head, a piston top) may touch nothing at all.
        if (prefab.SubgridCollider is { } subgrid && subgrid.GetInstanceCount() > 0)
            Query(session, physics, subgrid, transform, 0f, filter, null, found, hits);
    }

    private static void Query(Session session, IPhysics physics, IPhysicsCollider collider, WorldTransform transform, float maxDistance,
        EntityLayerFilter filter, Entity? targetRoot, HashSet<CubeBlockComponent> found, List<PlacementBlockerController.Hit> hits)
    {
        using var buffer = Keen.VRage.Library.Memory.Buffer.Inline16<NearestQueryHit>("FNSBuildToolsBlockers");
        var args = new ColliderQueryArgs
        {
            Collider = collider,
            Transform = transform,
            MaxDistance = maxDistance,
            EntityFilter = filter,
        };
        physics.QueryCollider(buffer, in args, targetRoot is not null ? CollisionPreset.Default : CollisionPreset.Bodies);
        HashSet<CubeGridComponent>? armourGrids = null;
        foreach (var hit in buffer)
        {
            var data = new DEntityContext(session.Scene, hit.Body);
            if (data.Has<StagingTag>()) continue;
            if (Entity.TryGetFromDataEntity(data)?.TryGet<CubeGridComponent>(default) is not { GridClosing: false } hitGrid) continue;
            if (hitGrid.Entity.TryGet<GridPhysicsComponent>(default) is not { } gridPhysics) continue;
            var onTarget = targetRoot is not null && hit.Body == targetRoot.DEntity;
            if (gridPhysics.TryGetEntityFromSubCollider(hit.SubCollider) is not { } blockEntity)
            {
                // Armour: its collider belongs to the grid's armour mesh, not to a block. Found by position below.
                if (!onTarget) (armourGrids ??= new HashSet<CubeGridComponent>(ReferenceEqualityComparer.Instance)).Add(hitGrid);
                continue;
            }
            var movingPart = false;
            if (onTarget)
            {
                if (BlockParts.Components(blockEntity).OfType<IBlockPhysicsColliderProvider>().FirstOrDefault() is not { } provider) continue;
                if (gridPhysics.TryGetBlockSubColliderKey(hit.SubCollider) is not { } key || !provider.IsSubpart(key)) continue;
                movingPart = true;
            }
            if (blockEntity.TryGet<CubeBlockComponent>(default) is not { IsDestroyed: false } block || !found.Add(block)) continue;
            hits.Add(new PlacementBlockerController.Hit(block, null, movingPart));
        }
        if (armourGrids is null) return;
        var box = collider.GetBoundingBox(Quaternion.Identity);
        foreach (var grid in armourGrids) ArmourIn(grid, box, transform, found, hits);
    }

    private const long MaxArmourCells = 500_000;

    /// <summary>
    /// The armour blocks of <paramref name="grid"/> with a cell centre inside the placement collider's bounding
    /// <paramref name="box"/> (in the placement's own space, at <paramref name="transform"/>). The physics hit says
    /// only that this grid's armour is touched; a hit position on a shared face cannot say which block.
    /// </summary>
    private static void ArmourIn(CubeGridComponent grid, BoundingBox box, WorldTransform transform,
        HashSet<CubeBlockComponent> found, List<PlacementBlockerController.Hit> hits)
    {
        var gridTransform = EntityTransformFunctions.GetWorldTransform(grid.Entity.Data);
        // The box's corners in this grid's cells.
        var low = new Vector3D(double.MaxValue, double.MaxValue, double.MaxValue);
        var high = new Vector3D(double.MinValue, double.MinValue, double.MinValue);
        for (var corner = 0; corner < 8; corner++)
        {
            var local = new Vector3D((corner & 1) == 0 ? box.Min.X : box.Max.X, (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z);
            var cell = WorldTransform.TransformInv(WorldTransform.Transform(local, in transform), gridTransform) / GridMath.CellSize;
            low = Vector3D.Min(low, cell);
            high = Vector3D.Max(high, cell);
        }
        int x0 = (int)Math.Floor(low.X), y0 = (int)Math.Floor(low.Y), z0 = (int)Math.Floor(low.Z);
        int x1 = (int)Math.Ceiling(high.X), y1 = (int)Math.Ceiling(high.Y), z1 = (int)Math.Ceiling(high.Z);
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > MaxArmourCells) return;
        var storage = grid.CubeBlockStorage;
        var isArmour = new Dictionary<CubeBlockComponent, bool>(ReferenceEqualityComparer.Instance);
        for (var x = x0; x <= x1; x++)
        for (var y = y0; y <= y1; y++)
        for (var z = z0; z <= z1; z++)
        {
            var cell = new Vector3I(x, y, z);
            if (storage.TryGetCubeBlock(cell) is not { IsDestroyed: false } block || found.Contains(block)) continue;
            // A block with its own model has its own collider: for those the physics hits above are the answer.
            if (!isArmour.TryGetValue(block, out var armour))
                isArmour[block] = armour = block.Entity.TryGet<BlockRenderComponent>(default) is null;
            if (!armour) continue;
            var centre = WorldTransform.TransformInv(CubeGridCoords.GridToWorld(cell, gridTransform), transform);
            if (centre.X < box.Min.X || centre.X > box.Max.X || centre.Y < box.Min.Y || centre.Y > box.Max.Y || centre.Z < box.Min.Z || centre.Z > box.Max.Z) continue;
            found.Add(block);
            hits.Add(new PlacementBlockerController.Hit(block, null, false));
        }
    }
}
