// FNS Build Tools (vanilla mod): the game facade. The plugin used Game2 types directly (SymmetryController and friends);
// Keen's SDK Builder compiles mod scripts without Game2, so this file reaches the same objects by reflection and hands the
// rest of the mod plain values: a GridRef per grid (transform, cells, planes, blocks), the local player's character,
// camera and block placer. The plugin learned of the block placer through Harmony hooks on its Init/Destroy; the mod asks
// the player controller for it instead. Every lookup fails with a clear message when a game update moved something.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fns.ModUi;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Per-axis cell spans of a grid's blocks.</summary>
internal readonly struct GridSpans
{
    public GridSpans(CellSpan x, CellSpan y, CellSpan z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public CellSpan X { get; }

    public CellSpan Y { get; }

    public CellSpan Z { get; }

    public CellSpan Get(int axis) => axis == 0 ? X : axis == 1 ? Y : Z;
}

/// <summary>One cube grid (a CubeGridComponent, by reflection).</summary>
internal sealed class GridRef
{
    private object? _target;

    public GridRef(object grid)
    {
        Grid = grid;
        Entity = (Entity)(Rf.Get(grid, "Entity") ?? throw new InvalidOperationException("Grid has no entity"));
    }

    /// <summary>The CubeGridComponent.</summary>
    public object Grid { get; }

    public Entity Entity { get; }

    public bool Closing => Rf.TryGetValue(Grid, "GridClosing") is true;

    public string Name
    {
        get
        {
            string name = Rf.TryGetValue(Grid, "DisplayName")?.ToString() ?? string.Empty;
            return string.IsNullOrWhiteSpace(name) ? "Grid" : name;
        }
    }

    public WorldTransform Transform => EntityTransformFunctions.GetWorldTransform(Entity.Data);

    public object Storage => Rf.Get(Grid, "CubeBlockStorage") ?? throw new InvalidOperationException("Grid storage unavailable");

    public int BlockCount => Rf.Get(Storage, "CubeBlockCount") is int n ? n : 0;

    /// <summary>Change counter of the block storage (blocks placed or removed).</summary>
    public int Version => Rf.TryGetValue(Storage, "Version") is int v ? v : 0;

    /// <summary>
    /// Every CubeBlockComponent of the grid. ICubeBlockStorage.GetAllCubeBlocks returns a Span (a ref struct reflection
    /// cannot invoke), so this goes through CubeGridComponent.VisitAllBlocksWithComponent&lt;CubeBlockComponent&gt;(Action, false).
    /// </summary>
    public List<object> Blocks()
    {
        var list = new List<object>();
        BtGame.VisitBlocks(Grid, BtGame.TypeBlock, list);
        return list;
    }

    /// <summary>True when the cell holds no block (ICubeBlockStorage.IsPositionEmpty, bound once: safe in per-cell loops).</summary>
    public Func<int, int, int, bool> EmptyTest()
    {
        object storage = Storage;
        var empty = (Func<Vector3I, bool>)Delegate.CreateDelegate(typeof(Func<Vector3I, bool>), storage,
            BtGame.Method(BtGame.TypeStorage, "IsPositionEmpty", typeof(Vector3I)));
        return (x, y, z) => empty(new Vector3I(x, y, z));
    }

    /// <summary>The CubeBlockComponent in a cell, or null (ICubeBlockStorage.TryGetCubeBlock, bound once).</summary>
    public Func<Vector3I, object?> BlockAtTest() =>
        (Func<Vector3I, object?>)Delegate.CreateDelegate(typeof(Func<Vector3I, object?>), Storage,
            BtGame.Method(BtGame.TypeStorage, "TryGetCubeBlock", typeof(Vector3I)));

    /// <summary>The union of every block's cell box (CubeGridComponent.ComputeBoundingBox).</summary>
    public GridSpans Bounds()
    {
        BoundingBoxI box = BoundingBoxI.CreateInvalid();
        foreach (object block in Blocks())
        {
            BoundingBoxI aabb = BtGame.Aabb(block);
            box.Include(in aabb);
        }

        return new GridSpans(new CellSpan(box.Min.X, box.Max.X), new CellSpan(box.Min.Y, box.Max.Y), new CellSpan(box.Min.Z, box.Max.Z));
    }

    /// <summary>A GridPlacementTarget for this grid (the object vanilla's symmetry setup edits).</summary>
    public object Target => _target ??= Activator.CreateInstance(BtGame.TypeGridTarget, Grid)
        ?? throw new InvalidOperationException("GridPlacementTarget unavailable");

    /// <summary>Current symmetry planes per axis in doubled cells; null where off.</summary>
    public int?[] Planes()
    {
        object info = Rf.Get(Target, "BuildingInfo") ?? throw new InvalidOperationException("Building info unavailable");
        object planes = Rf.Get(info, "SymmetryPlanes") ?? throw new InvalidOperationException("Symmetry planes unavailable");
        var result = new int?[3];
        string[] names = { "X", "Y", "Z" };
        for (int axis = 0; axis < 3; axis++)
        {
            int d = Rf.Get(planes, names[axis]) is int v ? v : GridMath.DisabledPlane;
            result[axis] = d == GridMath.DisabledPlane ? null : d;
        }

        return result;
    }

    /// <summary>Sets one plane (replicated, as vanilla's symmetry setup does).</summary>
    public void SetPlane(int axis, int distance) => Rf.Call(Target, "AddSymmetryPlane", BtGame.Axis(axis), distance);

    public void ClearPlane(int axis) => Rf.Call(Target, "RemoveSymmetryPlaneByAxis", BtGame.Axis(axis));

    /// <summary>Grids joined to this one by rotors, pistons, hinges and connectors (this one included).</summary>
    public List<GridRef> Ship()
    {
        var list = new List<GridRef>();
        if (Rf.Call(Grid, "GetAllGridsInShip") is IEnumerable entities)
        {
            foreach (object? e in entities)
            {
                if (e is Entity entity && Rf.Component(entity, BtGame.TypeGrid) is { } grid)
                    list.Add(ReferenceEquals(grid, Grid) ? this : new GridRef(grid));
            }
        }

        if (!list.Contains(this))
            list.Insert(0, this);

        return list;
    }

    /// <summary>Total mass and centre of mass (grid-local metres), or null for a static grid.</summary>
    public (float Mass, Vector3 CenterOfMass)? Mass()
    {
        Type? type = Rf.TypeOrNull("Keen.VRage.Physics.Data.RigidBodyMassProperties", "VRage.Physics");
        object? value = type == null ? null : BtGame.DataGet(Entity, type);
        if (value == null || Rf.TryGetValue(value, "Mass") is not float mass || mass <= 0)
            return null;

        return (mass, Rf.TryGetValue(value, "CenterOfMass") is Vector3 com ? com : Vector3.Zero);
    }

    /// <summary>The first block cell hit by the world-space segment, or null.</summary>
    public (Vector3I Cell, Entity? Block, double Fraction)? Raycast(Vector3D from, Vector3D to)
    {
        WorldTransform wt = Transform;
        Vector3D a = WorldTransform.TransformInv(from, wt);
        Vector3D b = WorldTransform.TransformInv(to, wt);
        MethodInfo method = BtGame.Method(Grid.GetType(), "TryGetClosestIntersectedBlock", typeof(Vector3), typeof(Vector3), typeof(float).MakeByRefType(), null);
        object?[] args = { new Vector3((float)a.X, (float)a.Y, (float)a.Z), new Vector3((float)b.X, (float)b.Y, (float)b.Z), 0f, null };
        if (method.Invoke(Grid, args) is not Vector3I cell)
            return null;

        Entity? block = args[3] == null ? null : Rf.TryGetValue(args[3], "Entity") as Entity;
        return (cell, block, args[2] is float f ? f : 0);
    }

    public override bool Equals(object? obj) => obj is GridRef other && ReferenceEquals(other.Grid, Grid);

    public override int GetHashCode() => ReferenceEqualityComparer.Instance.GetHashCode(Grid);
}

/// <summary>Game reads for the local player (UI thread).</summary>
internal static class BtGame
{
    public const string Sim = "Game2.Simulation";
    public const string Client = "Game2.Client";
    public const double CellSize = 0.25;

    private static readonly MethodCache Methods = new MethodCache();

    public static Type TypeGrid => Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent", Sim);

    public static Type TypeGridTarget => Rf.TypeOf("Keen.Game2.Simulation.GameSystems.BlockPlacement.GridPlacementTarget", Sim);

    public static Type TypeBlock => Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockComponent", Sim);

    public static Type TypeStorage => Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeGrids.ICubeBlockStorage", Sim);

    public static Type TypeFunctional => Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeBlocks.FunctionalBlockComponent", Sim);

    public static Type TypeRender => Rf.TypeOf("Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockRenderComponent", Client);

    public static Type TypePlacer => Rf.TypeOf("Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer.BlockPlacerEntityComponent", Client);

    /// <summary>The running SE2 build (Game2.Simulation version).</summary>
    public static string GameBuild => TypeGrid.Assembly.GetName().Version?.ToString() ?? "unknown";

    public static Session? Session => FnsUi.Session.GameSession;

    /// <summary>The in-process server session (single player or hosting), or null on a remote client.</summary>
    public static Session? Server
    {
        get
        {
            object? app = App();
            return app == null ? null : Rf.TryGetValue(app, "ServerSession") as Session;
        }
    }

    /// <summary>Keen.Game2.GameAppComponent, or null.</summary>
    public static object? App()
    {
        object? engine = Keen.VRage.Library.Utils.Singleton<VRageCore>.Instance?.Engine;
        Type? appType = null;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            appType ??= assembly.GetType("Keen.Game2.GameAppComponent", false);

        if (engine == null || appType == null)
            return null;

        foreach (MethodInfo m in engine.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public))
            if (m.Name == "Get" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 1)
                return m.MakeGenericMethod(appType).Invoke(engine, new object[] { default(Keen.VRage.Library.Utils.StringId) });

        return null;
    }

    /// <summary>ClientPlayersSessionComponent.LocalPlayerController, or null.</summary>
    public static object? Controller()
    {
        Type? playersType = Rf.TypeOrNull("Keen.Game2.Client.GameSystems.PlayerControl.ClientPlayersSessionComponent", Client);
        object? players = playersType == null ? null : Rf.SessionComponent(Session, playersType);
        return Rf.TryGetValue(players, "LocalPlayerController");
    }

    /// <summary>The locally controlled character (bottom of the control stack), or null.</summary>
    public static Entity? Character()
    {
        object? controller = Controller();
        if (controller == null)
            return null;

        object? bottom = Rf.Call(controller, "GetBottomControllable");
        return Rf.TryGetValue(bottom, "Entity") as Entity;
    }

    /// <summary>The render camera's world transform, or null.</summary>
    public static WorldTransform? Camera()
    {
        object? system = Rf.TryGetValue(Controller(), "CameraSystem");
        if (Rf.TryGetValue(system, "RenderCameraEntity") is not Entity camera)
            return null;

        return EntityTransformFunctions.GetWorldTransform(camera.Data);
    }

    /// <summary>
    /// The local block placer component, or null. It lives on a tool entity (CompositeBlockPlacerTool), a child of the
    /// character that exists only while a block is equipped.
    /// </summary>
    public static object? Placer()
    {
        Entity? character = Character();
        if (character == null)
            return null;

        if (character.TryGet<Keen.VRage.Core.Game.Components.HierarchyComponent>(default)?.Children is IEnumerable children)
            foreach (object? child in children)
                if (child is Entity tool && Rf.Component(tool, TypePlacer) is { } placer)
                    return placer;

        return Rf.Component(character, TypePlacer);
    }

    /// <summary>The grid the block placer is aligned to now; projections are not grids.</summary>
    public static GridRef? PlacerGrid(out string? reason)
    {
        reason = null;
        object? placer = Placer();
        if (placer == null)
            return null;

        object? candidate = Rf.TryGetValue(Rf.TryGetValue(placer, "AlignedGrid"), "Target");
        if (candidate == null)
            return null;

        if (candidate.GetType().Name.IndexOf("Projection", StringComparison.Ordinal) >= 0)
        {
            reason = "Projections are not supported yet: look at a built grid";
            return null;
        }

        object? grid = Rf.TryGetValue(candidate, "_grid");
        return grid == null ? null : new GridRef(grid);
    }

    /// <summary>Every live grid of the client session (scans entities: call on demand, not per frame).</summary>
    public static List<GridRef> AllGrids()
    {
        var list = new List<GridRef>();
        Session? session = Session;
        if (session == null)
            return list;

        Type gridType = TypeGrid;
        foreach (Entity e in session.Entities)
        {
            object? grid = Rf.Component(e, gridType);
            if (grid != null && Rf.TryGetValue(grid, "GridClosing") is not true)
                list.Add(new GridRef(grid));
        }

        return list;
    }

    /// <summary>The camera's aim: the nearest block hit within <paramref name="range"/> metres on any grid.</summary>
    public static (GridRef Grid, Vector3I Cell, Entity? Block)? Aim(double range = 60)
    {
        if (Camera() is not { } camera)
            return null;

        Vector3D from = camera.Position;
        Vector3D to = from + new Vector3D(Vector3.Transform(new Vector3(0, 0, -1), camera.Orientation)) * range;
        (GridRef Grid, Vector3I Cell, Entity? Block)? best = null;
        double bestFraction = double.MaxValue;
        foreach (GridRef grid in AllGrids())
        {
            Vector3D local = WorldTransform.TransformInv(from, grid.Transform);
            if (local.Length() > range + 500)
                continue;

            if (grid.Raycast(from, to) is { } hit && hit.Fraction < bestFraction)
            {
                bestFraction = hit.Fraction;
                best = (grid, hit.Cell, hit.Block);
            }
        }

        return best;
    }

    /// <summary>The block under the crosshair and its grid; throws a player-facing reason.</summary>
    public static (GridRef Grid, object Block) AimedBlock()
    {
        if (Aim() is not { } hit || hit.Grid.Closing)
            throw new InvalidOperationException("Aim at a built block");

        object block = hit.Grid.BlockAtTest()(hit.Cell) ?? BlockOf(hit.Block) ?? throw new InvalidOperationException("The aimed block could not be resolved");
        return (hit.Grid, block);
    }

    /// <summary>Self-test only: the grid every tool targets while set (null = normal aiming).</summary>
    public static GridRef? TestTarget { get; set; }

    /// <summary>
    /// The target grid: the one in the crosshair, else the one the block placer is aligned to now. Never a grid looked at
    /// earlier (the plugin's last fallback): Home Grid and Freeze must not act on something out of view.
    /// </summary>
    public static GridRef RequireTarget()
    {
        if (TestTarget is { Closing: false } test)
            return test;

        GridRef? grid = Aim()?.Grid;
        if (grid == null)
        {
            grid = PlacerGrid(out string? reason);
            if (grid == null && reason != null)
                throw new InvalidOperationException(reason);
        }

        if (grid == null || grid.Closing)
            throw new InvalidOperationException("Look at a grid first (crosshair on a block)");

        if (grid.BlockCount == 0)
            throw new InvalidOperationException("The target grid has no blocks");

        return grid;
    }

    /// <summary>The grid cell at the local character's torso (0.9 m along its up axis).</summary>
    public static Vector3I PlayerCell(GridRef grid)
    {
        Entity character = Character() ?? throw new InvalidOperationException("Your character is unavailable");
        WorldTransform body = EntityTransformFunctions.GetWorldTransform(character.Data);
        Vector3D torso = body.Position + WorldTransform.TransformDirection(new Vector3D(0, 1, 0), body) * 0.9;
        return WorldToCell(torso, grid.Transform);
    }

    /// <summary>Grid-local cell of a world point (cell i spans (i ± 0.5) × 0.25 m).</summary>
    public static Vector3I WorldToCell(Vector3D world, WorldTransform grid)
    {
        Vector3D local = WorldTransform.TransformInv(world, grid);
        return new Vector3I((int)Math.Round(local.X / CellSize), (int)Math.Round(local.Y / CellSize), (int)Math.Round(local.Z / CellSize));
    }

    /// <summary>World point of a grid-local position in cells.</summary>
    public static Vector3D CellToWorld(double x, double y, double z, WorldTransform grid) =>
        WorldTransform.Transform(new Vector3D(x * CellSize, y * CellSize, z * CellSize), grid);

    /// <summary>The world-oriented box of a cell box (inclusive cells).</summary>
    public static OrientedBoundingBoxD CellBoxWorld(CellBox box, WorldTransform grid)
    {
        var center = CellToWorld((box.MinX + box.MaxX) * 0.5, (box.MinY + box.MaxY) * 0.5, (box.MinZ + box.MaxZ) * 0.5, grid);
        var half = new Vector3D((box.MaxX - box.MinX + 1) * CellSize * 0.5, (box.MaxY - box.MinY + 1) * CellSize * 0.5, (box.MaxZ - box.MinZ + 1) * CellSize * 0.5);
        return new OrientedBoundingBoxD(center, half, grid.Orientation);
    }

    public static BoundingBoxI Aabb(object block) => Rf.Get(block, "AABB") is BoundingBoxI box ? box : throw new InvalidOperationException("Block AABB unavailable");

    public static CellBox ToCellBox(BoundingBoxI box) => new CellBox(box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z);

    /// <summary>Adds every block of <paramref name="grid"/> that has a component of <paramref name="component"/> (the component).</summary>
    public static void VisitBlocks(object grid, Type component, List<object> into)
    {
        string key = "Visit:" + component.FullName;
        if (!Methods.TryGetValue(key, out MethodInfo? visit) || visit == null)
        {
            MethodInfo? open = null;
            foreach (MethodInfo m in grid.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public))
                if (m.Name == "VisitAllBlocksWithComponent" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1)
                    open = m;

            visit = (open ?? throw new MissingMemberException(grid.GetType().Name, "VisitAllBlocksWithComponent<T>(Action<T>, bool)")).MakeGenericMethod(component);
            Methods[key] = visit;
        }

        var collector = new Collector(into);
        Delegate action = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(component), collector,
            typeof(Collector).GetMethod(nameof(Collector.Add))!);
        visit.Invoke(grid, new object[] { action, false });
    }

    /// <summary>
    /// Session.TryGet&lt;T&gt;() (GameEntityExtensions) for a runtime type: finds session components and services by
    /// interface too (IGameMode, IPlayerIdentityProvider, IGameServer), which SessionComponents.TryGet cannot.
    /// </summary>
    public static object? SessionTryGet(Session? session, Type type)
    {
        if (session == null)
            return null;

        string key = "SessionTryGet:" + type.FullName;
        if (!Methods.TryGetValue(key, out MethodInfo? method) || method == null)
        {
            MethodInfo? open = null;
            foreach (MethodInfo m in typeof(Keen.VRage.Core.Game.Components.GameEntityExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                ParameterInfo[] ps = m.GetParameters();
                if (m.Name == "TryGet" && m.IsGenericMethodDefinition && ps.Length == 1 && ps[0].ParameterType == typeof(Session))
                    open = m;
            }

            method = (open ?? throw new MissingMemberException("GameEntityExtensions", "TryGet<T>(Session)")).MakeGenericMethod(type);
            Methods[key] = method;
        }

        return method.Invoke(null, new object[] { session });
    }

    /// <summary>The cube block component of a block entity, or null.</summary>
    public static object? BlockOf(Entity? entity) => Rf.Component(entity, TypeBlock);

    /// <summary>SymmetryPlaneAxis.X/Y/Z.</summary>
    public static object Axis(int axis) =>
        Enum.Parse(Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeGrids.SymmetryPlaneAxis", Sim), "XYZ"[axis].ToString());

    /// <summary>Entity data of runtime type <paramref name="type"/> (DEntityContext.TryGet&lt;T&gt;(out T)), or null.</summary>
    public static object? DataGet(Entity entity, Type type)
    {
        object data = entity.Data;
        string key = "DataGet:" + type.FullName;
        if (!Methods.TryGetValue(key, out MethodInfo? method) || method == null)
        {
            MethodInfo? open = null;
            foreach (MethodInfo m in data.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                ParameterInfo[] ps = m.GetParameters();
                if (m.Name == "TryGet" && m.IsGenericMethodDefinition && ps.Length == 1 && ps[0].IsOut)
                    open = m;
            }

            method = (open ?? throw new MissingMemberException(data.GetType().Name, "TryGet<T>(out T)")).MakeGenericMethod(type);
            Methods[key] = method;
        }

        object?[] args = { null };
        return method.Invoke(data, args) is true ? args[0] : null;
    }

    /// <summary>An instance method by name and parameter types (null = any type at that position), cached.</summary>
    public static MethodInfo Method(Type type, string name, params Type?[] parameters)
    {
        string key = type.FullName + "::" + name + "/" + parameters.Length;
        if (Methods.TryGetValue(key, out MethodInfo? cached) && cached != null)
            return cached;

        foreach (MethodInfo m in type.GetMethods(Rf.Any))
        {
            ParameterInfo[] ps = m.GetParameters();
            if (m.Name != name || ps.Length != parameters.Length)
                continue;

            bool fits = true;
            for (int i = 0; i < ps.Length && fits; i++)
                fits = parameters[i] == null || ps[i].ParameterType == parameters[i];

            if (fits)
            {
                Methods[key] = m;
                return m;
            }
        }

        throw new MissingMemberException(type.Name, name + "(" + parameters.Length + " parameters)");
    }
}

/// <summary>A locked method cache (the server thread uses it too).</summary>
internal sealed class MethodCache
{
    private readonly Dictionary<string, MethodInfo> _methods = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);

    public MethodInfo this[string key]
    {
        set
        {
            lock (_methods)
                _methods[key] = value;
        }
    }

    public bool TryGetValue(string key, out MethodInfo? method)
    {
        lock (_methods)
            return _methods.TryGetValue(key, out method);
    }
}

/// <summary>Collects visited components (bound to Action&lt;T&gt; by delegate contravariance).</summary>
internal sealed class Collector
{
    private readonly List<object> _into;

    public Collector(List<object> into) => _into = into;

    public void Add(object item)
    {
        if (item != null)
            _into.Add(item);
    }
}
