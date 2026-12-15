// FNS Build Tools (vanilla mod): placement blocker marks. Port of the plugin's PlacementBlockerController.cs: while on, a
// place click the game refuses outlines the blocks in the way, until the next refused click. The plugin read the click in
// a Harmony prefix on the block placer's Build handler; the mod watches the left mouse button and the placer's own
// validation result instead (a gamepad or a rebound place control is not seen). Blockers are found the way the game's
// validation finds them: the placement's occupied cells against the target grid's storage, and its colliders against the
// physics scene (other grids, and moving parts on the same grid).
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fns.ModUi;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools.Mod;

/// <summary>Placement blocker marks (UI thread).</summary>
internal sealed class BlockerTool
{
    private const string MovingPart = " (moving part)";
    private const int MaxDrawn = 200;
    private const int MaxLabels = 12;
    private const long MaxCells = 2_000_000;
    private const int MaxFailures = 3;

    private readonly List<Mark> _marks = new List<Mark>();
    private string? _note;
    private Vector3D _noteAt;
    private DateTime _noteUntil;
    private bool _wasDown;
    private bool _wasRefused;
    private int _failures;
    private bool _collisionOff;

    public BlockerTool()
    {
        Ui3dDraw.Session.Add(Draw);
    }

    public bool IsOn { get; private set; }

    /// <summary>What the last refused placement found, or null.</summary>
    public string? Summary { get; private set; }

    public int MarkCount => _marks.Count;

    /// <summary>The physics half failed in this game build; cell blockers still work.</summary>
    public bool CollisionOff => _collisionOff;

    public string Toggle()
    {
        IsOn = !IsOn;
        _failures = 0;
        Reset();
        return IsOn ? "Placement blocker marks on: when a placement fails, the blocks in the way are outlined red until the next failed one" : "Placement blocker marks off";
    }

    public void Reset()
    {
        _marks.Clear();
        _note = null;
        Summary = null;
        _wasRefused = false;
    }

    /// <summary>Once per frame: a left click while the placer refused the spot both last frame and now.</summary>
    public void Tick(FnsUi ui)
    {
        if (!IsOn || _failures >= MaxFailures)
            return;

        try
        {
            bool down = MouseInputs.Left.IsActive(Mouse());
            bool clicked = down && !_wasDown;
            _wasDown = down;

            // Two frames in a row: right after a successful click the preview overlaps the block it just placed.
            object? placer = BtGame.Placer();
            bool refused = placer != null && Refusal(placer) != null;
            if (clicked && refused && _wasRefused && !ui.AnyOpen && PlacerHasInput(ui, placer!))
                CheckNow(placer!);

            _wasRefused = refused;
        }
        catch (Exception error)
        {
            _failures++;
            BtLog.Info("Placement blocker check failed (" + _failures + " of " + MaxFailures + " before it turns off): " + error);
        }
    }

    /// <summary>Runs the check as a refused click would, shows the marks and returns what it found.</summary>
    public string CheckNow(object placer)
    {
        if (Refusal(placer) is not { } flags)
            return "would place";

        object transforms = Rf.Get(placer, "Transforms")!;
        object prefab = Rf.Get(placer, "ActivePrefab")!;
        object validation = Rf.Get(placer, "Validation")!;
        object? target = Rf.TryGetValue(Rf.TryGetValue(placer, "AlignedGrid"), "Target");
        GridRef? grid = Rf.TryGetValue(target, "_grid") is { } component && BtGame.TypeGrid.IsInstanceOfType(component) ? new GridRef(component) : null;
        if (Rf.Get(transforms, "SnappedTransform") is not WorldTransform snapped)
            throw new MissingMemberException(transforms.GetType().Name, "SnappedTransform");

        var hits = new List<Mark>();
        bool truncated = false, cells = false, collision = false;
        if ((flags & PlacementBlockers.OccupiedCells) != 0 && grid is { Closing: false })
        {
            // As BlockPlacementValidation.CheckGridPositionsAreEmpty: each occupied cell group, rotated and moved to the mounted position.
            if (Rf.Get(transforms, "Rotation") is not MatrixI matrix || Rf.Call(transforms, "GetMountedPosition") is not Vector3I mounted)
                throw new MissingMemberException(transforms.GetType().Name, "Rotation/GetMountedPosition");

            matrix.Translation = mounted;
            var footprint = new List<CellBox>();
            foreach (object? group in (IEnumerable)Rf.Get(prefab, "OccupiedGridCellsGroups")!)
                if (group is BoundingBoxI box)
                    footprint.Add(BtGame.ToCellBox(BoundingBoxI.TransformMaxInclusive(box, matrix)));

            Func<Vector3I, object?> at = grid.BlockAtTest();
            foreach (PlacementConflict<object> conflict in PlacementBlockers.Find<object>(footprint, (x, y, z) => at(new Vector3I(x, y, z)), MaxCells, out truncated))
                hits.Add(new Mark(grid, conflict.Occupant, conflict.Cells, BlockInfo.TypeName(conflict.Occupant)));

            cells = hits.Count > 0;
        }

        if ((flags & PlacementBlockers.Collision) != 0 && !_collisionOff)
        {
            try
            {
                int before = hits.Count;
                Entity? root = Rf.Get(validation, "NewGrid") is true ? null : Rf.TryGetValue(target, "RootEntity") as Entity;
                PlacementCollision.Find(prefab, snapped, root, (hitGrid, block, moving) =>
                {
                    foreach (Mark known in hits)
                    {
                        if (!ReferenceEquals(known.Block, block))
                            continue;

                        // The same block through both checks: keep the cell box, note the moving part.
                        if (moving && !known.Label.EndsWith(MovingPart, StringComparison.Ordinal))
                            known.Label += MovingPart;

                        collision = true;
                        return;
                    }

                    hits.Add(new Mark(hitGrid, block, null, BlockInfo.TypeName(block) + (moving ? MovingPart : string.Empty)));
                });
                collision |= hits.Count > before;
            }
            catch (Exception error)
            {
                // Engine internals moved: cell blockers still work.
                _collisionOff = true;
                BtLog.Info("Collision blockers are off in this game build: " + error);
            }
        }

        _marks.Clear();
        _marks.AddRange(hits);

        // Without the physics check, a collision can also be a block: do not claim otherwise.
        bool unknown = _collisionOff && (flags & PlacementBlockers.Collision) != 0;
        List<string> reasons = PlacementBlockers.OtherReasons(unknown ? flags & ~PlacementBlockers.Collision : flags, cells, collision);
        if (unknown)
            reasons.Add("something else is in the way");

        Summary = PlacementBlockers.Summary(hits.Select(h => BlockInfo.TypeName(h.Block)).ToList(), reasons, truncated);
        _note = hits.Count == 0 ? "Blocked: " + Summary : reasons.Count > 0 ? "Also: " + string.Join("; ", reasons) : null;
        _noteAt = snapped.Position;
        _noteUntil = DateTime.UtcNow + TimeSpan.FromSeconds(8);
        return Summary;
    }

    /// <summary>The failure flags when a click now would be refused; null when it would place, or is not a placement at all.</summary>
    private static int? Refusal(object placer)
    {
        if (Rf.Invoke0(placer, "IsActive") is not true)
            return null;

        object? building = Rf.TryGetValue(placer, "Building");
        if (Rf.TryGetValue(building, "Mode")?.ToString() == "Delete" || Rf.TryGetValue(Rf.TryGetValue(placer, "Symmetry"), "Setup") != null)
            return null;

        object? validation = Rf.TryGetValue(placer, "Validation");
        if (validation == null || Rf.TryGetValue(placer, "ActivePrefab") == null)
            return null;

        // A paste the server has not answered yet: the game ignores clicks until it has.
        bool paste = Rf.Get(placer, "IsPasteMode") is true;
        if (paste && Rf.TryGetValue(Rf.TryGetValue(placer, "_pendingPaste"), "IsCompleted") is false)
            return null;

        object result = Rf.Get(validation, "CanPlace") ?? throw new MissingMemberException("BlockPlacementValidation", "CanPlace");
        int flags = Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
        if (flags != 0)
            return flags;

        // A free-floating preview without new-grid mode: nothing to build on.
        bool floating = building == null && !paste && Rf.Get(placer, "NewGridMode") is not true
            && Rf.Get(validation, "NewGrid") is true && Rf.Get(validation, "SupportedInVoxel") is not true;
        return floating ? 0 : null;
    }

    /// <summary>
    /// False while a game screen (inventory, build menu, terminal) takes the clicks: those need general UI input, the HUD
    /// does not. AllowsInputBelowUI does not tell them apart (false on the HUD too, 4.1.1.97).
    /// </summary>
    public static bool PlacerHasInput(FnsUi ui, object placer)
    {
        if (Rf.TryGetValue(placer, "Controller") == null)
            return false;

        object? shared = ui.SharedUi();
        object? top = shared == null ? null : FnsReflect.Call(shared, "TryGetTopScreen");
        return Rf.TryGetValue(Rf.TryGetValue(top, "DataContext"), "NeedsGeneralUIInput") is not true;
    }

    private static IInputDevice Mouse()
    {
        Type manager = Rf.TypeOf("Keen.VRage.Input.InputDeviceManager", "VRage.Input");
        object devices = Rf.GetStatic(manager, "Instance") ?? throw new InvalidOperationException("input devices unavailable");
        return Rf.Get(devices, "Mouse") as IInputDevice ?? throw new InvalidOperationException("no mouse");
    }

    private void Draw(Ui3dDraw draw)
    {
        if (!IsOn)
            return;

        int drawn = 0;
        foreach (Mark mark in _marks)
        {
            if (drawn >= MaxDrawn)
                break;

            // A blocker that was removed since no longer needs its mark.
            if (mark.Grid.Closing || Rf.TryGetValue(mark.Block, "IsDestroyed") is true || !ReferenceEquals(Rf.TryGetValue(mark.Block, "Grid"), mark.Grid.Grid))
                continue;

            WorldTransform wt = mark.Grid.Transform;
            draw.Box(BtGame.CellBoxWorld(mark.Box, wt), Palette.Red, 3f, Palette.Behind);
            if (mark.Cells is { } cells && cells != mark.Box)
                draw.Box(BtGame.CellBoxWorld(cells, wt), Palette.Yellow, 1.5f, Palette.Behind);

            if (drawn++ < MaxLabels)
                draw.Text(BtGame.CellToWorld((mark.Box.MinX + mark.Box.MaxX) / 2.0, mark.Box.MaxY + 1.5, (mark.Box.MinZ + mark.Box.MaxZ) / 2.0, wt), mark.Label, Palette.Red, 1.2f);
        }

        if (_note != null && DateTime.UtcNow < _noteUntil)
            draw.Text(_noteAt, _note, Palette.Orange, 1.2f);
    }

    private sealed class Mark
    {
        public Mark(GridRef grid, object block, CellBox? cells, string label)
        {
            Grid = grid;
            Block = block;
            Box = BlockInfo.Box(block);
            Cells = cells;
            Label = label;
        }

        public GridRef Grid { get; }

        public object Block { get; }

        public CellBox Box { get; }

        /// <summary>The placement's cells it takes (cell check only).</summary>
        public CellBox? Cells { get; }

        public string Label { get; set; }
    }
}

/// <summary>
/// The collision half, as the game's BlockPlacementTester.CanBlockBePlaced runs it: the placement's colliders queried
/// against the physics scene, each hit mapped back to its block. VRage.Physics cannot be named by a script Keen's Builder
/// compiles, so its types are generic parameters closed at run time.
/// </summary>
internal static class PlacementCollision
{
    private const long MaxArmourCells = 500_000;

    private delegate void QueryCall<THit, TArgs, TPreset>(BufferReference<THit> hits, in TArgs args, TPreset preset);

    /// <param name="found">Called once per block in the way: its grid, the block, and whether only its moving part is hit.</param>
    public static void Find(object prefab, WorldTransform transform, Entity? targetRoot, Action<GridRef, object, bool> found)
    {
        Session session = BtGame.Session ?? throw new InvalidOperationException("no session");
        Type configType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.Tools.BlockPlacerConfiguration", BtGame.Sim);
        object config = Singleton<DefinitionManager>.Instance.GetConfiguration(configType);
        object filter = Rf.Get(Rf.Get(config, "CollisionCheckLayers")!, "Filter")!;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);

        // The block itself: blocks of the target grid touch it by design, so there only moving parts count.
        if (Rf.Get(prefab, "MainCollider") is { } main)
            Query(session, main, transform, (float)Rf.Num(Rf.Get(config, "BuildCollisionCheckSeparatingDistance")), filter, targetRoot, seen, found);

        // Its own moving part (a rotor head, a piston top) may touch nothing at all.
        if (Rf.Get(prefab, "SubgridCollider") is { } subgrid && Rf.Call(subgrid, "GetInstanceCount") is int count && count > 0)
            Query(session, subgrid, transform, 0f, filter, null, seen, found);
    }

    private static void Query(Session session, object collider, WorldTransform transform, float maxDistance, object filter, Entity? targetRoot,
        HashSet<object> seen, Action<GridRef, object, bool> found)
    {
        Type physicsType = Rf.TypeOf("Keen.VRage.Physics.IPhysics", "VRage.Physics");
        Type argsType = Rf.TypeOf("Keen.VRage.Physics.Queries.ColliderQueryArgs", "VRage.Physics");
        Type hitType = Rf.TypeOf("Keen.VRage.Physics.Queries.NearestQueryHit", "VRage.Physics");
        Type presetType = Rf.TypeOf("Keen.VRage.Physics.CollisionPreset", "VRage.Physics");
        Type bodyType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss.GridPhysicsComponent", BtGame.Sim);
        Type providerType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss.IBlockPhysicsColliderProvider", BtGame.Sim);
        object physics = BtGame.SessionTryGet(session, physicsType) ?? throw new InvalidOperationException("physics unavailable");
        object args = Activator.CreateInstance(argsType)!;
        Rf.Set(args, "Collider", collider);
        Rf.Set(args, "Transform", transform);
        Rf.Set(args, "MaxDistance", maxDistance);
        Rf.Set(args, "EntityFilter", filter);
        MethodInfo query = physicsType.GetMethod("QueryCollider") ?? throw new MissingMemberException(physicsType.Name, "QueryCollider");
        object preset = Rf.GetStatic(presetType, targetRoot != null ? "Default" : "Bodies") ?? throw new MissingMemberException(presetType.Name, "Default/Bodies");
        MethodInfo collect = typeof(PlacementCollision).GetMethod(nameof(Collect), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(hitType, argsType, presetType);
        List<object> hits;
        try
        {
            hits = (List<object>)collect.Invoke(null, new[] { physics, query, args, preset })!;
        }
        catch (TargetInvocationException error) when (error.InnerException != null)
        {
            throw error.InnerException;
        }

        var armour = new List<GridRef>();
        foreach (object hit in hits)
        {
            if (Rf.Get(hit, "Body") is not DEntity body)
                throw new MissingMemberException(hitType.Name, "Body");

            var data = new DEntityContext(session.Scene, body);
            if (data.Has<StagingTag>() || Rf.Component(Entity.TryGetFromDataEntity(data), BtGame.TypeGrid) is not { } gridComponent)
                continue;

            var grid = new GridRef(gridComponent);
            if (grid.Closing || Rf.Component(grid.Entity, bodyType) is not { } gridBody)
                continue;

            bool onTarget = targetRoot != null && body == targetRoot.DEntity;
            object key = Rf.Get(hit, "SubCollider")!;
            if (Rf.Call(gridBody, "TryGetEntityFromSubCollider", key) is not Entity blockEntity)
            {
                // Armour: its collider belongs to the grid's armour mesh, not to a block. Found by position below.
                if (!onTarget && !armour.Contains(grid))
                    armour.Add(grid);

                continue;
            }

            if (onTarget)
            {
                object? provider = null;
                foreach (object component in BlockInfo.Components(blockEntity))
                    if (providerType.IsInstanceOfType(component))
                        provider ??= component;

                if (provider == null || Rf.Call(gridBody, "TryGetBlockSubColliderKey", key) is not { } blockKey || Rf.Call(provider, "IsSubpart", blockKey) is not true)
                    continue;
            }

            if (BtGame.BlockOf(blockEntity) is { } block && Rf.Get(block, "IsDestroyed") is not true && seen.Add(block))
                found(grid, block, onTarget);
        }

        if (armour.Count == 0 || Rf.Call(collider, "GetBoundingBox", Quaternion.Identity) is not BoundingBox box)
            return;

        foreach (GridRef grid in armour)
            ArmourIn(grid, box, transform, seen, found);
    }

    private static List<object> Collect<THit, TArgs, TPreset>(object physics, MethodInfo query, object args, object preset)
        where THit : struct
        where TArgs : struct
    {
        var call = (QueryCall<THit, TArgs, TPreset>)Delegate.CreateDelegate(typeof(QueryCall<THit, TArgs, TPreset>), physics, query);
        var list = new List<object>();
        var typed = (TArgs)args;
        using var buffer = Keen.VRage.Library.Memory.Buffer.Inline16<THit>("FNSBuildToolsBlockers");
        call(buffer, in typed, (TPreset)preset);
        foreach (THit hit in buffer)
            list.Add(hit);

        return list;
    }

    /// <summary>
    /// The armour blocks of a grid with a cell centre inside the placement collider's bounding box. The physics hit says
    /// only that this grid's armour is touched; a hit position on a shared face cannot say which block.
    /// </summary>
    private static void ArmourIn(GridRef grid, BoundingBox box, WorldTransform transform, HashSet<object> seen, Action<GridRef, object, bool> found)
    {
        WorldTransform gridTransform = grid.Transform;
        var low = new Vector3D(double.MaxValue, double.MaxValue, double.MaxValue);
        var high = new Vector3D(double.MinValue, double.MinValue, double.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            var local = new Vector3D((corner & 1) == 0 ? box.Min.X : box.Max.X, (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z);
            Vector3D cell = WorldTransform.TransformInv(WorldTransform.Transform(local, transform), gridTransform) / GridMath.CellSize;
            low = Vector3D.Min(low, cell);
            high = Vector3D.Max(high, cell);
        }

        int x0 = (int)Math.Floor(low.X), y0 = (int)Math.Floor(low.Y), z0 = (int)Math.Floor(low.Z);
        int x1 = (int)Math.Ceiling(high.X), y1 = (int)Math.Ceiling(high.Y), z1 = (int)Math.Ceiling(high.Z);
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > MaxArmourCells)
            return;

        Func<Vector3I, object?> at = grid.BlockAtTest();
        for (int x = x0; x <= x1; x++)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    object? block = at(new Vector3I(x, y, z));
                    if (block == null || seen.Contains(block) || BlockInfo.HasModel(block))
                        continue; // a block with its own model has its own collider: the physics hits are the answer there

                    Vector3D centre = WorldTransform.TransformInv(BtGame.CellToWorld(x, y, z, gridTransform), transform);
                    if (centre.X < box.Min.X || centre.X > box.Max.X || centre.Y < box.Min.Y || centre.Y > box.Max.Y || centre.Z < box.Min.Z || centre.Z > box.Max.Z)
                        continue;

                    seen.Add(block);
                    found(grid, block, false);
                }
            }
        }
    }
}
