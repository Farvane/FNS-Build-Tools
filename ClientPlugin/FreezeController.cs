using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Simulation.Replication;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;

namespace Farvane.BuildTools;

/// <summary>
/// Freeze grid: makes the looked-at grid static so a bump cannot send it drifting off, and unfreezes it again.
/// </summary>
/// <remarks>
/// SE2 has no "convert to station" request. Vanilla turns grids static or dynamic only through
/// GridPhysicsComponent.SetGridMotion(bool) (true = static, which also zeroes the velocity), called from the voxel
/// anchoring test. GridMotionType is a replicated sync property, so the call is made on the in-process server
/// (single-player or host), the same route as the naming rename. Attached subgrids are held by the frozen grid
/// (ConnectedToStaticEntity), and thrust is disabled while connected to a static grid.
///
/// The anchoring test (ConvertGridToDynamicWhenNotAnchoredComponent) turns a static grid that touches no voxels back
/// to dynamic: on world load, and when a block within 2 m of its anchor point is removed. Grids frozen here are kept
/// static by Harmony prefixes on the test's entry points. The set of frozen grids lives only in memory, so reloading
/// a world leaves every grid as the game decides (saved frozen grids are re-tested on load).
///
/// Every engine member is looked up by name. If any is missing in the running game build, freezing falls back to a
/// brake: IGameServer.StopEntityMovement every 100 ms. That holds the grid in place but a hard bump can still move
/// it a few centimetres.
/// </remarks>
internal sealed class FreezeController : IDisposable
{
    private const string HarmonyId = SymmetryController.OwnerId + ".freeze";
    private const string Feature = "Freeze grid";
    private static readonly TimeSpan CheckDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan BrakeInterval = TimeSpan.FromMilliseconds(100);

    private static readonly Type? PhysicsType = GameType("GridPhysicsComponent");
    private static readonly Type? AnchorType = GameType("ConvertGridToDynamicWhenNotAnchoredComponent");
    private static readonly MethodInfo? SetGridMotion = PhysicsType is null ? null : AccessTools.Method(PhysicsType, "SetGridMotion", new[] { typeof(bool) });
    private static readonly PropertyInfo? GridMotionType = PhysicsType is null ? null : AccessTools.Property(PhysicsType, "GridMotionType");
    private static readonly FieldInfo? AnchorGrid = AnchorType is null ? null : AccessTools.Field(AnchorType, "_grid");

    /// <summary>Server GridPhysicsComponents this plugin made static. Read on the server thread by the prefixes.</summary>
    private static readonly ConditionalWeakTable<object, object> FrozenOnServer = new();
    private static readonly object Marker = new();

    private readonly SymmetryController _context;
    private readonly Harmony? _harmony;
    private readonly string? _staticUnavailable;
    private readonly List<Record> _frozen = new();
    private DispatcherTimer? _brake;

    public FreezeController(SymmetryController context)
    {
        _context = context;
        try
        {
            if (PhysicsType is null || AnchorType is null || SetGridMotion is null || GridMotionType is null || AnchorGrid is null)
                throw new InvalidOperationException("grid physics members changed");
            // The getter is small enough to be inlined, so the methods that reach the test through delegates are
            // patched too; any one of them holding is enough for the entry it guards.
            var guarded = new[] { "OnBlocksChanged", "OnAnchoringVoxelChanged", "OnAnchoringVoxelEntityRemoved", "RunAnchoringTest" }
                .Select(name => AccessTools.Method(AnchorType, name)).Where(method => method is not null).ToList();
            var getter = AccessTools.PropertyGetter(AnchorType, "IsAnchoringTestNeeded");
            if (guarded.Count == 0 || getter is null) throw new InvalidOperationException("anchoring test members changed");
            _harmony = new Harmony(HarmonyId);
            foreach (var method in guarded)
                _harmony.Patch(method, prefix: new HarmonyMethod(typeof(FreezeController), nameof(SkipWhenFrozen)));
            _harmony.Patch(getter, prefix: new HarmonyMethod(typeof(FreezeController), nameof(TestNotNeededWhenFrozen)));
        }
        catch (Exception error)
        {
            _staticUnavailable = error is InvalidOperationException ? error.Message : error.GetType().Name;
            Diag.Info("Freeze grid uses the brake fallback in SE2 " + SymmetryController.GameBuild + " (" + _staticUnavailable + ").");
            _harmony?.UnpatchAll(HarmonyId);
            _harmony = null;
        }
    }

    /// <summary>True when grids are frozen by making them static; false when only the brake fallback works.</summary>
    public bool StaticFreezeAvailable => _staticUnavailable is null;

    public int FrozenCount
    {
        get
        {
            Prune();
            return _frozen.Count;
        }
    }

    /// <summary>Freezes the looked-at grid, or unfreezes it if this plugin froze it. Outcome arrives on <paramref name="report"/>.</summary>
    public void Toggle(Action<string> report)
    {
        _context.RequireTarget(out var grid);
        var entity = grid.Entity;
        Prune();
        var existing = _frozen.FirstOrDefault(record => record.Is(entity));
        if (existing is not null)
            Unfreeze(existing, report);
        else
            Freeze(grid, report);
    }

    /// <summary>Unfreezes every grid this plugin froze.</summary>
    public void UnfreezeAll(Action<string> report)
    {
        Prune();
        if (_frozen.Count == 0) throw new InvalidOperationException("No grids are frozen");
        var count = _frozen.Count;
        foreach (var record in _frozen.ToList())
        {
            try { Unfreeze(record, _ => { }); }
            catch (Exception error) { Diag.Failed("Unfreeze of " + record.Name, error); }
        }
        report("Unfreezing " + count + " grid" + (count == 1 ? "" : "s"));
    }

    /// <summary>One line for the grid info panel about the looked-at grid, or null.</summary>
    public string? Describe(CubeGridComponent grid)
    {
        if (_frozen.Any(record => record.Is(grid.Entity)))
            return "Frozen by Build Tools" + (StaticFreezeAvailable ? "" : " (brake)") + ". Freeze again to release it";
        return IsStatic(Physics(grid.Entity)) == true ? "Static (station or anchored to voxels)" : null;
    }

    private void Freeze(CubeGridComponent grid, Action<string> report)
    {
        var client = grid.Entity;
        var name = Name(grid);
        if (!StaticFreezeAvailable)
        {
            FreezeWithBrake(grid, name, report);
            return;
        }
        var physics = Physics(client) ?? throw new InvalidOperationException("This grid has no physics to freeze");
        if (IsStatic(physics) == true)
            throw new InvalidOperationException(name + " is already static (a station, or anchored to voxels). Build Tools only freezes grids that can move");
        var (replication, replay) = ServerRename.ClientReplication(client.GetSession(), Feature);
        var server = ServerRename.ServerEntityOf(replay, client);
        var job = new MotionJob(server, freeze: true);
        ServerRename.Post(replication, job);
        var record = new Record(client, name, brake: false);
        _frozen.Add(record);
        Later(() =>
        {
            if (job.Error is { } error)
            {
                _frozen.Remove(record);
                return "Could not freeze " + name + ": " + error;
            }
            if (!job.Done) return "Freeze sent; the server has not answered yet. Check the grid info panel";
            if (job.WasStatic)
            {
                _frozen.Remove(record);
                return name + " is already static on the server; nothing changed";
            }
            return IsStatic(physics) == true
                ? name + " frozen. Bumps will not move it; thrusters are off while frozen. Freeze again to release"
                : name + " frozen on the server; this view has not caught up yet";
        }, report);
    }

    private void FreezeWithBrake(CubeGridComponent grid, string name, Action<string> report)
    {
        var server = grid.TryGetSession<IGameServer>()
            ?? throw new InvalidOperationException(Feature + " needs single-player or a game you host");
        // Same rules as the static freeze, checked on the server before the brake starts.
        var (replication, replay) = ServerRename.ClientReplication(grid.Entity.GetSession(), Feature);
        var gate = new GateJob(ServerRename.ServerEntityOf(replay, grid.Entity));
        ServerRename.Post(replication, gate);
        Later(() =>
        {
            if (!gate.Done) return "Could not freeze " + name + ": the server has not answered. Try again";
            if (gate.Refused is { } refused) return "Could not freeze " + name + ": " + refused;
            var record = new Record(grid.Entity, name, brake: true) { Server = server };
            _frozen.Add(record);
            server.StopEntityMovement(grid.Entity);
            if (_brake is null)
            {
                _brake = new DispatcherTimer { Interval = BrakeInterval };
                _brake.Tick += (_, _) => Brake();
            }
            _brake.Start();
            return name + " held in place (brake mode: this game build does not support static freezing). A hard bump may nudge it slightly. Freeze again to release";
        }, report);
    }

    private void Unfreeze(Record record, Action<string> report)
    {
        _frozen.Remove(record);
        if (record.Brake)
        {
            if (!_frozen.Any(r => r.Brake)) _brake?.Stop();
            report(record.Name + " released");
            return;
        }
        if (!record.Client.TryGetTarget(out var client)) throw new InvalidOperationException("The frozen grid no longer exists");
        var (replication, replay) = ServerRename.ClientReplication(client.GetSession(), Feature);
        var job = new MotionJob(ServerRename.ServerEntityOf(replay, client), freeze: false);
        ServerRename.Post(replication, job);
        Later(() => job.Error is { } error
            ? "Could not unfreeze " + record.Name + ": " + error
            : record.Name + " unfrozen. It can move again (it keeps no velocity from before)", report);
    }

    private void Brake()
    {
        Prune();
        var any = false;
        foreach (var record in _frozen)
        {
            if (!record.Brake || record.Server is null || !record.Client.TryGetTarget(out var entity)) continue;
            any = true;
            try { record.Server.StopEntityMovement(entity); }
            catch (Exception error) { Diag.Failed("Freeze brake", error); }
        }
        if (!any) _brake?.Stop();
    }

    private void Prune() => _frozen.RemoveAll(record => !record.Client.TryGetTarget(out var entity) || Grid(entity) is not { GridClosing: false });

    private static void Later(Func<string> outcome, Action<string> report)
    {
        var timer = new DispatcherTimer { Interval = CheckDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            string message;
            try { message = outcome(); }
            catch (Exception error)
            {
                Diag.Failed(Feature + " check", error);
                message = Feature + " status unavailable (" + error.GetType().Name + "). Check the SE2 log";
            }
            report(message);
        };
        timer.Start();
    }

    // ---- Server-thread side ----

    /// <summary>Harmony prefix: skip the anchoring test's entry points for grids frozen here.</summary>
    private static bool SkipWhenFrozen(object __instance) => !IsFrozenAnchor(__instance);

    /// <summary>Harmony prefix on IsAnchoringTestNeeded: a frozen grid needs no test.</summary>
    private static bool TestNotNeededWhenFrozen(object __instance, ref bool __result)
    {
        if (!IsFrozenAnchor(__instance)) return true;
        __result = false;
        return false;
    }

    private static bool IsFrozenAnchor(object anchor)
    {
        try
        {
            return AnchorGrid!.GetValue(anchor) is { } physics && FrozenOnServer.TryGetValue(physics, out _);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Runs on the in-process server: sets the grid static (freeze) or dynamic (unfreeze).</summary>
    private sealed class MotionJob
    {
        private readonly Entity _server;
        private readonly bool _freeze;
        private volatile bool _done;
        private volatile bool _wasStatic;
        private volatile string? _error;

        internal MotionJob(Entity server, bool freeze)
        {
            _server = server;
            _freeze = freeze;
        }

        internal bool Done => _done;
        internal bool WasStatic => _wasStatic;
        internal string? Error => _error;

        public void Run<TContext>(TContext context)
        {
            try
            {
                var physics = Physics(_server);
                if (physics is null)
                {
                    _error = "the server grid has no physics";
                    return;
                }
                if (_freeze)
                {
                    // Vanilla has no player action that makes a grid static: creative only, on the player's own grid.
                    if (ServerRules.Check(_server, ServerRules.Need.Creative | ServerRules.Need.Owner) is { } refused)
                    {
                        _error = refused;
                        return;
                    }
                    if (IsStatic(physics) == true)
                    {
                        _wasStatic = true;
                        return;
                    }
                    FrozenOnServer.AddOrUpdate(physics, Marker);
                    SetGridMotion!.Invoke(physics, new object[] { true });
                }
                else
                {
                    FrozenOnServer.Remove(physics);
                    if (IsStatic(physics) == true) SetGridMotion!.Invoke(physics, new object[] { false });
                }
                Diag.Info((_freeze ? "Froze " : "Unfroze ") + _server.DebugName + " on the server.");
            }
            catch (Exception error)
            {
                var inner = error is TargetInvocationException { InnerException: { } e } ? e : error;
                _error = inner.GetType().Name + " (see the SE2 log)";
                Diag.Failed(Feature + " on the server", inner);
            }
            finally
            {
                _done = true;
            }
        }
    }

    /// <summary>Runs on the in-process server: checks the freeze rules only (brake fallback).</summary>
    private sealed class GateJob
    {
        private readonly Entity _server;
        private volatile bool _done;
        private volatile string? _refused;

        internal GateJob(Entity server) => _server = server;

        internal bool Done => _done;
        internal string? Refused => _refused;

        public void Run<TContext>(TContext context)
        {
            _refused = ServerRules.Check(_server, ServerRules.Need.Creative | ServerRules.Need.Owner);
            _done = true;
        }
    }

    // ---- Lookups ----

    // By simple name, so a namespace rename (the engine's is "...CubeGrids.Physicss") does not break the lookup.
    private static Type? GameType(string name)
    {
        try
        {
            Type?[] types;
            try { types = typeof(CubeGridComponent).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException partial) { types = partial.Types; }
            return types.FirstOrDefault(type => type is not null && type.Name == name && type.Namespace?.Contains(".CubeGrids") == true);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static object? Physics(Entity entity) => PhysicsType is null ? null : Component(entity, PhysicsType);

    private static object? Component(Entity entity, Type type)
    {
        foreach (var component in entity.Components)
            if (type.IsInstanceOfType(component)) return component;
        return null;
    }

    /// <summary>True for Motion.Static, false for anything else, null when unknown.</summary>
    private static bool? IsStatic(object? physics)
    {
        if (physics is null || GridMotionType is null) return null;
        try
        {
            return string.Equals(GridMotionType.GetValue(physics)?.ToString(), "Static", StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static CubeGridComponent? Grid(Entity entity)
    {
        try { return entity.TryGet<CubeGridComponent>(default(Keen.VRage.Library.Utils.StringId)); }
        catch (Exception) { return null; }
    }

    private static string Name(CubeGridComponent grid)
    {
        try
        {
            var text = grid.DisplayName.ToString();
            return string.IsNullOrWhiteSpace(text) ? "The grid" : "'" + text + "'";
        }
        catch (Exception)
        {
            return "The grid";
        }
    }

    public void Dispose()
    {
        _brake?.Stop();
        _harmony?.UnpatchAll(HarmonyId);
    }

    private sealed class Record
    {
        internal Record(Entity client, string name, bool brake)
        {
            Client = new WeakReference<Entity>(client);
            Name = name;
            Brake = brake;
        }

        internal WeakReference<Entity> Client { get; }
        internal string Name { get; }
        internal bool Brake { get; }
        internal IGameServer? Server { get; init; }

        internal bool Is(Entity entity) => Client.TryGetTarget(out var target) && ReferenceEquals(target, entity);
    }
}
