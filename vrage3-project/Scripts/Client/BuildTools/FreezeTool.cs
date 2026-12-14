// FNS Build Tools (vanilla mod): Freeze grid. Port of the plugin's ClientPlugin/FreezeController.cs: makes the target grid
// static (GridPhysicsComponent.SetGridMotion(true) on the in-process server, after the creative + own-grid rules pass) so a
// bump cannot send it drifting, and releases it again.
// Without Harmony the mod cannot stop the game's anchoring test (ConvertGridToDynamicWhenNotAnchoredComponent), which turns
// a static grid touching no voxels back to dynamic on world load and when a block near its anchor is removed. Instead a
// watcher checks the frozen grids once a second and freezes again any the test released (rules checked again). The frozen
// set lives in memory only: after a world reload, freeze again.
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Keen.VRage.DCS.Components;

namespace Farvane.BuildTools.Mod;

/// <summary>Freeze and release grids (UI thread; the change itself runs on the server).</summary>
internal sealed class FreezeTool
{
    private const string Feature = "Freeze grid";
    private static readonly TimeSpan CheckDelay = TimeSpan.FromSeconds(1);

    private readonly List<Record> _frozen = new List<Record>();
    private bool _watching;

    public int FrozenCount
    {
        get
        {
            Prune();
            return _frozen.Count;
        }
    }

    /// <summary>True when the target grid is one this mod froze.</summary>
    public bool IsFrozen(GridRef grid)
    {
        Prune();
        foreach (Record r in _frozen)
            if (r.Is(grid.Entity))
                return true;

        return false;
    }

    /// <summary>Freezes the target grid, or releases it if this mod froze it.</summary>
    public void Toggle(Action<string> report)
    {
        GridRef grid = BtGame.RequireTarget();
        Prune();
        foreach (Record r in _frozen)
        {
            if (r.Is(grid.Entity))
            {
                Unfreeze(r, report);
                return;
            }
        }

        Freeze(grid, report);
    }

    public void UnfreezeAll(Action<string> report)
    {
        Prune();
        if (_frozen.Count == 0)
            throw new InvalidOperationException("No grids are frozen");

        int count = _frozen.Count;
        foreach (Record r in new List<Record>(_frozen))
        {
            try
            {
                Unfreeze(r, _ => { });
            }
            catch (Exception error)
            {
                BtLog.Info("Unfreeze of " + r.Name + " failed: " + error.Message);
            }
        }

        report("Releasing " + count + " grid" + (count == 1 ? string.Empty : "s"));
    }

    /// <summary>One line for the grid info about the target grid, or null.</summary>
    public string? Describe(GridRef grid)
    {
        if (IsFrozen(grid))
            return "Frozen by Build Tools. Freeze again to release it";

        return IsStatic(Physics(grid.Entity)) == true ? "Static (station or anchored to voxels)" : null;
    }

    /// <summary>Drops every record (world left).</summary>
    public void Reset()
    {
        _frozen.Clear();
        _watching = false;
    }

    private void Freeze(GridRef grid, Action<string> report)
    {
        string name = "'" + grid.Name + "'";
        object physics = Physics(grid.Entity) ?? throw new InvalidOperationException("This grid has no physics to freeze");
        if (IsStatic(physics) == true)
            throw new InvalidOperationException(name + " is already static (a station, or anchored to voxels). Build Tools only freezes grids that can move");

        MotionJob job = Post(grid.Entity, freeze: true);
        var record = new Record(grid.Entity, name);
        _frozen.Add(record);
        Later(() =>
        {
            if (job.Error is { } error)
            {
                _frozen.Remove(record);
                return "Could not freeze " + name + ": " + error;
            }

            if (!job.Done)
                return "Freeze sent; the server has not answered yet. Check the grid info";

            if (job.WasStatic)
            {
                _frozen.Remove(record);
                return name + " is already static on the server; nothing changed";
            }

            StartWatcher();
            return IsStatic(physics) == true
                ? name + " frozen. Bumps will not move it; thrusters are off while frozen. Freeze again to release"
                : name + " frozen on the server; this view has not caught up yet";
        }, report);
    }

    private void Unfreeze(Record record, Action<string> report)
    {
        _frozen.Remove(record);
        if (!record.Client.TryGetTarget(out Entity? client) || !ServerGate.Exists(client))
            throw new InvalidOperationException("The frozen grid no longer exists");

        MotionJob job = Post(client, freeze: false);
        Later(() => job.Error is { } error
            ? "Could not release " + record.Name + ": " + error
            : record.Name + " released. It can move again (it keeps no velocity from before)", report);
    }

    private static MotionJob Post(Entity client, bool freeze)
    {
        (object replication, object replay) = ServerGate.ClientReplication(Feature);
        var job = new MotionJob(ServerGate.ServerEntityOf(replay, client), freeze);
        ServerGate.Post(replication, job);
        return job;
    }

    // Once a second: a frozen grid the anchoring test turned dynamic again is frozen again (rules checked again).
    private void StartWatcher()
    {
        if (_watching)
            return;

        _watching = true;
        BtTasks.Session.Every(TimeSpan.FromSeconds(1), () =>
        {
            Prune();
            if (_frozen.Count == 0)
            {
                _watching = false;
                return true;
            }

            foreach (Record r in _frozen)
            {
                if (!r.Client.TryGetTarget(out Entity? client) || r.Pending != null && !r.Pending.Done)
                    continue;

                if (r.Pending?.Error is { } error)
                {
                    BtLog.Info(r.Name + " could not be frozen again (" + error + "); released");
                    r.Released = true;
                    continue;
                }

                if (IsStatic(Physics(client)) == false)
                {
                    BtLog.Info(r.Name + " was released by the game's anchoring test; freezing it again");
                    r.Pending = Post(client, freeze: true);
                }
            }

            _frozen.RemoveAll(r => r.Released);
            return false;
        });
    }

    private void Prune() => _frozen.RemoveAll(r => !r.Client.TryGetTarget(out Entity? e) || !ServerGate.Exists(e) || Rf.Component(e, BtGame.TypeGrid) == null);

    private static void Later(Func<string> outcome, Action<string> report)
    {
        DateTime due = DateTime.UtcNow + CheckDelay;
        BtTasks.Session.Every(TimeSpan.FromMilliseconds(100), () =>
        {
            if (DateTime.UtcNow < due)
                return false;

            string message;
            try
            {
                message = outcome();
            }
            catch (Exception error)
            {
                BtLog.Info(Feature + " check failed: " + error);
                message = Feature + " status unavailable (" + error.GetType().Name + "). Check the SE2 log";
            }

            report(message);
            return true;
        });
    }

    internal static object? Physics(Entity entity)
    {
        Type? type = Rf.TypeOrNull("Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss.GridPhysicsComponent", BtGame.Sim);
        return type == null ? null : Rf.Component(entity, type);
    }

    /// <summary>True for Motion.Static, false for anything else, null when unknown.</summary>
    internal static bool? IsStatic(object? physics)
    {
        if (physics == null)
            return null;

        try
        {
            return string.Equals(Rf.Get(physics, "GridMotionType")?.ToString(), "Static", StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class Record
    {
        public Record(Entity client, string name)
        {
            Client = new WeakReference<Entity>(client);
            Name = name;
        }

        public WeakReference<Entity> Client { get; }

        public string Name { get; }

        public MotionJob? Pending { get; set; }

        public bool Released { get; set; }

        public bool Is(Entity entity) => Client.TryGetTarget(out Entity? target) && ReferenceEquals(target, entity);
    }

    /// <summary>Runs on the in-process server: sets the grid static (freeze) or dynamic (release).</summary>
    private sealed class MotionJob
    {
        private readonly Entity _server;
        private readonly bool _freeze;
        private volatile bool _done;
        private volatile bool _wasStatic;
        private volatile string? _error;

        public MotionJob(Entity server, bool freeze)
        {
            _server = server;
            _freeze = freeze;
        }

        public bool Done => _done;

        public bool WasStatic => _wasStatic;

        public string? Error => _error;

        public void Run<TContext>(TContext context)
        {
            try
            {
                object? physics = Physics(_server);
                if (physics == null)
                {
                    _error = "the server grid has no physics";
                    return;
                }

                MethodInfo setMotion = BtGame.Method(physics.GetType(), "SetGridMotion", typeof(bool));
                if (_freeze)
                {
                    // Vanilla has no player action that makes a grid static: creative only, on the player's own grid.
                    if (ServerGate.Check(_server, Need.Creative | Need.Owner) is { } refused)
                    {
                        _error = refused;
                        return;
                    }

                    if (IsStatic(physics) == true)
                    {
                        _wasStatic = true;
                        return;
                    }

                    setMotion.Invoke(physics, new object[] { true });
                }
                else if (IsStatic(physics) == true)
                {
                    setMotion.Invoke(physics, new object[] { false });
                }

                BtLog.Info((_freeze ? "Froze " : "Released ") + _server.DebugName + " on the server.");
            }
            catch (Exception error)
            {
                Exception inner = error is TargetInvocationException t && t.InnerException != null ? t.InnerException : error;
                _error = inner.GetType().Name + " (see the SE2 log)";
                BtLog.Info(Feature + " on the server failed: " + inner);
            }
            finally
            {
                _done = true;
            }
        }
    }
}
