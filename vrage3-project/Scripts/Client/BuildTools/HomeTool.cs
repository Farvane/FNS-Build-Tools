// FNS Build Tools (vanilla mod): Home Grid, Return and the axis views. Port of the plugin's ClientPlugin/HomeController.cs
// with the same stages and rules: gather the grid's group (rotors, pistons, hinges, connectors) and the player, check the
// origin is clear, ask the in-process server whether the rules allow it (creative; the main grid the player's own, the
// rest not another player's), stop the group if it moves, teleport each entity (EntityAdmin.TeleportEntity), stop it
// again. The game's own check on that teleport accepts every client (HasAdminAccess returns true in 4.1.x), so this one
// is what keeps it fair; a client of a remote server is refused. Timers became frame pollers (BtTasks).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Moves grids and the player (UI thread).</summary>
internal sealed class HomeTool
{
    public static readonly string[] ViewNames = { "Front", "Back", "Left", "Right", "Top", "Bottom" };

    private const double MaxLinearSpeed = 0.05;   // m/s
    private const double MaxAngularSpeed = 0.01;  // rad/s
    private const double ConventionTolerance = 0.001; // m
    private const double ClearanceMargin = 0.5; // m
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(3);

    private static readonly Base6Directions.Direction[] ViewSides =
    {
        Base6Directions.Direction.Forward, Base6Directions.Direction.Backward, Base6Directions.Direction.Left,
        Base6Directions.Direction.Right, Base6Directions.Direction.Up, Base6Directions.Direction.Down,
    };

    private List<(WeakReference<Entity> Entity, WorldTransform Transform)>? _undo;
    private (WeakReference<Entity> Entity, WorldTransform Transform)? _viewReturn;
    private bool _busy;

    /// <summary>Refuse to land on other grids (settings: HomeClearanceCheck).</summary>
    public bool ClearanceCheck { get; set; } = true;

    public bool CanReturn => _undo != null;

    public bool CanReturnFromView => _viewReturn != null;

    /// <summary>Validates and starts the move; throws InvalidOperationException if it cannot start.</summary>
    public void Home(bool useCenterOfMass, Action<string> report)
    {
        RequireIdle();
        Group group = Gather();
        List<Move> plan = Plan(group, useCenterOfMass);
        if (ClearanceCheck)
            CheckClearance(group, plan);

        Gate(GroupRules(group.Grids), "Home Grid", report, () => HomeAllowed(group, useCenterOfMass, report), i => GridName(group.Grids[i]));
    }

    public void Return(Action<string> report)
    {
        RequireIdle();
        if (_undo == null)
            throw new InvalidOperationException("Nothing to return: Home a grid first");

        var moves = new List<(Entity, WorldTransform)>();
        var grids = new List<Entity>();
        foreach ((WeakReference<Entity> weak, WorldTransform transform) in _undo)
        {
            if (!weak.TryGetTarget(out Entity? entity) || !ServerGate.Exists(entity))
                continue;

            moves.Add((entity, transform));
            if (Rf.Component(entity, BtGame.TypeGrid) != null)
                grids.Add(entity);
        }

        if (grids.Count == 0)
            throw new InvalidOperationException("The homed grid no longer exists");

        Gate(GroupRules(grids), "Return grid", report, () => Send(moves, report, () =>
        {
            _undo = null;
            return "Returned " + moves.Count + " entit" + (moves.Count == 1 ? "y" : "ies") + " to where they were";
        }), i => GridName(grids[i]));
    }

    /// <summary>Moves you to look at the target grid's CoG from one side, square to its axes, framing it.</summary>
    public void View(int side, Action<string> report)
    {
        RequireIdle();
        GridRef grid = BtGame.RequireTarget();
        Entity character = BtGame.Character() ?? throw new InvalidOperationException("Your character is unavailable");
        GridSpans spans = grid.Bounds();
        var pivot = new Vector3((float)(spans.X.PlaneDistance * 0.125), (float)(spans.Y.PlaneDistance * 0.125), (float)(spans.Z.PlaneDistance * 0.125));
        double radius = 0.5 * Math.Sqrt(spans.X.Meters * spans.X.Meters + spans.Y.Meters * spans.Y.Meters + spans.Z.Meters * spans.Z.Meters);
        float distance = (float)ViewFraming.Distance(radius);
        Vector3 outward = Base6Directions.GetVector(ViewSides[side]);
        // Top and bottom keep the ship's nose at the top of the view.
        Vector3 up = side < 4 ? Base6Directions.GetVector(Base6Directions.Direction.Up) : Base6Directions.GetVector(Base6Directions.Direction.Forward);
        var local = new WorldTransform(new Vector3D(pivot + outward * distance), Quaternion.CreateFromForwardUp(-outward, up));
        WorldTransform pose = grid.Transform * local; // parent * child
        var world = new WorldTransform(pose.Position, Quaternion.Normalize(pose.Orientation));
        WorldTransform current = EntityTransformFunctions.GetWorldTransform(character.Data);
        // Moving the player anywhere is free travel: creative mode only.
        Gate(new List<(Entity, Need)> { (grid.Entity, Need.Creative) }, "Views", report, () =>
        {
            _viewReturn ??= (new WeakReference<Entity>(character), current);
            Send(new List<(Entity, WorldTransform)> { (character, world) }, report, () =>
            {
                StopMovement(character);
                return string.Format(CultureInfo.InvariantCulture, "{0} view, {1:0} m from the grid's center. \"Back from view\" returns you",
                    ViewNames[side], distance);
            });
        });
    }

    public void ReturnFromView(Action<string> report)
    {
        RequireIdle();
        if (_viewReturn is not { } saved || !saved.Entity.TryGetTarget(out Entity? character))
            throw new InvalidOperationException("No view to return from");

        Gate(new List<(Entity, Need)> { (character, Need.Creative) }, "Back from view", report, () =>
            Send(new List<(Entity, WorldTransform)> { (character, saved.Transform) }, report, () =>
            {
                _viewReturn = null;
                return "Back where you were before the views";
            }));
    }

    private void RequireIdle()
    {
        if (_busy)
            throw new InvalidOperationException("A move is already in progress");
    }

    private void HomeAllowed(Group group, bool useCenterOfMass, Action<string> report)
    {
        bool moving = IsMoving(group.Main) || (group.Character != null && IsMoving(group.Character));
        if (!moving)
        {
            Execute(group, useCenterOfMass, report, stopped: false);
            return;
        }

        if (GameServer() == null)
            throw new InvalidOperationException("The grid or you are moving, and stopping needs a single-player or hosted game. Stop first, then try again");

        // Stop everything that will move, wait for the replicas to read still, then plan from the stopped poses.
        _busy = true;
        foreach (Entity entity in group.All())
            StopMovement(entity);

        DateTime started = DateTime.UtcNow;
        BtTasks.Session.Every(Poll, () =>
        {
            bool still = !IsMoving(group.Main) && (group.Character == null || !IsMoving(group.Character));
            if (!still && DateTime.UtcNow - started < StopTimeout)
                return false;

            _busy = false;
            if (!still)
            {
                report("Could not stop the grid within " + StopTimeout.TotalSeconds + " s (thrusters or gravity still acting?). Nothing was moved");
                return true;
            }

            Guard("Home", report, () => Execute(group, useCenterOfMass, report, stopped: true));
            return true;
        });
    }

    private void Execute(Group group, bool useCenterOfMass, Action<string> report, bool stopped)
    {
        List<Move> moves = Plan(group, useCenterOfMass);
        // Record before sending: if the server applies only some moves, Return can still restore all.
        _undo = new List<(WeakReference<Entity>, WorldTransform)>();
        var sends = new List<(Entity, WorldTransform)>();
        foreach (Move m in moves)
        {
            _undo.Add((new WeakReference<Entity>(m.Entity), m.Old));
            sends.Add((m.Entity, m.New));
        }

        int gridCount = group.Grids.Count;
        Send(sends, report, () =>
        {
            // Teleport keeps velocity; zero it so the group arrives at rest.
            foreach (Entity entity in group.All())
                StopMovement(entity);

            return string.Format(CultureInfo.InvariantCulture, "{0}Grid homed to 0,0,0 by {1} ({2} grid{3}{4}). Return (Grid ring) puts it back",
                stopped ? "Stopped, then homed. " : string.Empty, useCenterOfMass ? "center of mass" : "grid center", gridCount,
                gridCount == 1 ? string.Empty : "s", group.Character == null ? string.Empty : " + you");
        });
    }

    /// <summary>Creative for every move; the main grid (first) the player's own; the others not another player's.</summary>
    private static List<(Entity, Need)> GroupRules(List<Entity> grids)
    {
        var rules = new List<(Entity, Need)>();
        for (int i = 0; i < grids.Count; i++)
            rules.Add((grids[i], Need.Creative | (i == 0 ? Need.Owner : Need.NotOthers)));

        return rules;
    }

    /// <summary>
    /// Asks the in-process server whether the rules allow the move, then runs <paramref name="proceed"/>; nothing stops
    /// or moves before that. Throws as a client of a remote server, where no server-side check is possible.
    /// </summary>
    private void Gate(List<(Entity Client, Need Need)> targets, string action, Action<string> report, Action proceed, Func<int, string>? describe = null)
    {
        (object replication, object replay) = ServerGate.ClientReplication(action);
        var serverTargets = new List<(Entity, Need)>();
        foreach ((Entity client, Need need) in targets)
            serverTargets.Add((ServerGate.ServerEntityOf(replay, client), need));

        var job = new GateJob(serverTargets);
        ServerGate.Post(replication, job);
        _busy = true;
        DateTime started = DateTime.UtcNow;
        BtTasks.Session.Every(Poll, () =>
        {
            if (!job.Done && DateTime.UtcNow - started < GateTimeout)
                return false;

            _busy = false;
            if (!job.Done)
            {
                report(action + ": the server has not answered. Nothing was moved");
                return true;
            }

            if (job.Refused is { } refused)
            {
                string which = describe != null && job.FailedIndex >= 0 && refused == ServerGate.NotOwner ? " (" + describe(job.FailedIndex) + ")" : string.Empty;
                report(action + " refused: " + refused + which + ". Nothing was moved");
                return true;
            }

            Guard(action, report, proceed);
            return true;
        });
    }

    private static void Guard(string action, Action<string> report, Action run)
    {
        try
        {
            run();
        }
        catch (InvalidOperationException error)
        {
            report(error.Message);
        }
        catch (Exception error)
        {
            BtLog.Info(action + " failed: " + error);
            report(action + " failed (" + error.GetType().Name + "). Check the SE2 log");
        }
    }

    private static Group Gather()
    {
        GridRef grid = BtGame.RequireTarget();
        // Main grid first, then the rest of its mechanical/connector group, then the player.
        var grids = new List<Entity> { grid.Entity };
        foreach (GridRef other in grid.Ship())
            if (!grids.Contains(other.Entity))
                grids.Add(other.Entity);

        Entity? character = BtGame.Character();
        if (character != null && grids.Contains(character))
            character = null;

        return new Group(grid, grids, character);
    }

    private static List<Move> Plan(Group group, bool useCenterOfMass)
    {
        WorldTransform mainOld = EntityTransformFunctions.GetWorldTransform(group.Main.Data);
        Vector3 pivot = Pivot(group, useCenterOfMass);
        var mainNew = new WorldTransform(-new Vector3D(pivot), Quaternion.Identity);
        var moves = new List<Move>();
        foreach (Entity entity in group.All())
        {
            WorldTransform old = EntityTransformFunctions.GetWorldTransform(entity.Data);
            WorldTransform relative = WorldTransform.GetRelativeTransform(old, mainOld);
            // WorldTransform * WorldTransform is parent * child; recompose as anchor * relative and check it.
            WorldTransform rebuilt = mainOld * relative;
            if (Distance(rebuilt, old) > ConventionTolerance || !SameOrientation(rebuilt.Orientation, old.Orientation))
            {
                BtLog.Info("Transform check failed for " + entity.DebugName + ": old=" + old + " rebuilt=" + rebuilt + " anchor=" + mainOld);
                throw new InvalidOperationException("Transform check failed; nothing was moved. Please report this with the SE2 log");
            }

            WorldTransform moved = mainNew * relative;
            moves.Add(new Move(entity, old, new WorldTransform(moved.Position, Quaternion.Normalize(moved.Orientation))));
        }

        return moves;
    }

    private static Vector3 Pivot(Group group, bool useCenterOfMass)
    {
        if (useCenterOfMass)
        {
            return (group.Grid.Mass() ?? throw new InvalidOperationException("Center of mass is unavailable for this grid (static grids have none). Use the grid center")).CenterOfMass;
        }

        // Center of the block bounding box: (Min + Max) / 2 cells × 0.25 m = PlaneDistance × 0.125.
        GridSpans spans = group.Grid.Bounds();
        return new Vector3((float)(spans.X.PlaneDistance * 0.125), (float)(spans.Y.PlaneDistance * 0.125), (float)(spans.Z.PlaneDistance * 0.125));
    }

    /// <summary>Refuses if another grid's bounds overlap where the group's grids will land.</summary>
    private static void CheckClearance(Group group, List<Move> plan)
    {
        var destinations = new List<BoundingBoxD>();
        foreach (Move move in plan)
        {
            object? grid = Rf.Component(move.Entity, BtGame.TypeGrid);
            if (grid != null)
                destinations.Add(WorldBox(new GridRef(grid), move.New));
        }

        var blocking = new List<string>();
        foreach (GridRef other in BtGame.AllGrids())
        {
            if (group.Grids.Contains(other.Entity) || other.BlockCount == 0)
                continue;

            BoundingBoxD box = WorldBox(other, other.Transform);
            foreach (BoundingBoxD d in destinations)
            {
                if (Overlaps(d, box, ClearanceMargin))
                {
                    blocking.Add("'" + other.Name + "'");
                    break;
                }
            }
        }

        if (blocking.Count > 0)
            throw new InvalidOperationException("The origin is not clear: " + string.Join(", ", blocking.GetRange(0, Math.Min(3, blocking.Count))) +
                (blocking.Count > 3 ? " and " + (blocking.Count - 3) + " more" : string.Empty) +
                " would overlap. Move it away first, or turn the clearance check off in Build Tools settings");
    }

    /// <summary>The world AABB of a grid's block box placed at <paramref name="transform"/>.</summary>
    private static BoundingBoxD WorldBox(GridRef grid, WorldTransform transform)
    {
        GridSpans s = grid.Bounds();
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        for (int i = 0; i < 8; i++)
        {
            double x = (i & 1) == 0 ? s.X.Min - 0.5 : s.X.Max + 0.5;
            double y = (i & 2) == 0 ? s.Y.Min - 0.5 : s.Y.Max + 0.5;
            double z = (i & 4) == 0 ? s.Z.Min - 0.5 : s.Z.Max + 0.5;
            Vector3D c = BtGame.CellToWorld(x, y, z, transform);
            minX = Math.Min(minX, c.X);
            minY = Math.Min(minY, c.Y);
            minZ = Math.Min(minZ, c.Z);
            maxX = Math.Max(maxX, c.X);
            maxY = Math.Max(maxY, c.Y);
            maxZ = Math.Max(maxZ, c.Z);
        }

        return new BoundingBoxD(new Vector3D(minX, minY, minZ), new Vector3D(maxX, maxY, maxZ));
    }

    private static bool Overlaps(BoundingBoxD a, BoundingBoxD b, double margin) =>
        a.Min.X - margin < b.Max.X && b.Min.X - margin < a.Max.X &&
        a.Min.Y - margin < b.Max.Y && b.Min.Y - margin < a.Max.Y &&
        a.Min.Z - margin < b.Max.Z && b.Min.Z - margin < a.Max.Z;

    private static string GridName(Entity entity)
    {
        object? grid = Rf.Component(entity, BtGame.TypeGrid);
        return grid == null ? "a grid" : "'" + new GridRef(grid).Name + "'";
    }

    private static bool IsMoving(Entity entity)
    {
        Type? type = Rf.TypeOrNull("Keen.VRage.Physics.Data.RigidBodyData", "VRage.Physics");
        object? motion = type == null ? null : BtGame.DataGet(entity, type);
        if (motion == null)
            return false;

        float linear = Rf.TryGetValue(motion, "LinearVelocity") is Vector3 l ? l.Length() : 0;
        float angular = Rf.TryGetValue(motion, "AngularVelocity") is Vector3 a ? a.Length() : 0;
        return linear > MaxLinearSpeed || angular > MaxAngularSpeed;
    }

    /// <summary>IGameServer (in-process server), or null on a remote client.</summary>
    private static object? GameServer()
    {
        Type? type = Rf.TypeOrNull("Keen.Game2.Simulation.Replication.IGameServer", BtGame.Sim);
        if (type == null)
            return null;

        return BtGame.SessionTryGet(BtGame.Session, type) ?? BtGame.SessionTryGet(BtGame.Server, type);
    }

    private static void StopMovement(Entity entity)
    {
        object? server = GameServer();
        if (server != null)
            Rf.Call(server, "StopEntityMovement", entity);
    }

    /// <summary>Teleports every entity in the same frame, in order, then polls the server's verdicts.</summary>
    private void Send(List<(Entity Entity, WorldTransform Transform)> moves, Action<string> report, Func<string> onSuccess)
    {
        Type admin = Rf.TypeOf("Keen.Game2.Simulation.GameSystems.AdminTools.EntityAdmin", BtGame.Sim);
        MethodInfo teleport = admin.GetMethod("TeleportEntity", BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMemberException("EntityAdmin", "TeleportEntity");
        Type skipType = teleport.GetParameters()[0].ParameterType;
        var stories = new List<object>();
        foreach ((Entity entity, WorldTransform transform) in moves)
        {
            object wrapped = Activator.CreateInstance(skipType, entity) ?? throw new MissingMemberException(skipType.Name, ".ctor(Entity)");
            object? story;
            try
            {
                story = teleport.Invoke(null, new[] { wrapped, (object)transform });
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                throw error.InnerException;
            }

            if (story != null)
                stories.Add(story);
        }

        _busy = true;
        DateTime started = DateTime.UtcNow;
        BtTasks.Session.Every(Poll, () =>
        {
            string message;
            try
            {
                bool timedOut = DateTime.UtcNow - started > ServerTimeout;
                bool allDone = true;
                foreach (object story in stories)
                    allDone &= Completed(story);

                if (!timedOut && !allDone)
                    return false;

                if (timedOut)
                {
                    Release(stories);
                    message = "No reply from the server after " + ServerTimeout.TotalSeconds + " s. Check where the grid is; Return may not apply";
                }
                else
                {
                    // Read every verdict, not only up to the first failure.
                    Exception? failure = null;
                    foreach (object story in stories)
                        failure ??= Verdict(story);

                    if (failure == null)
                    {
                        message = onSuccess();
                    }
                    else
                    {
                        BtLog.Info("Move rejected: " + failure);
                        message = "The server rejected the move (" + failure.GetType().Name + "). Check the SE2 log";
                    }
                }
            }
            catch (Exception error)
            {
                BtLog.Info("Move status unavailable: " + error);
                message = "Move status unavailable (" + error.GetType().Name + "). Check the SE2 log";
            }

            _busy = false;
            report(message);
            return true;
        });
    }

    private static object? TaskOf(object story) => Rf.TryGetValue(story, "Task");

    private static bool Completed(object story) => TaskOf(story) is { } task && Rf.TryGetValue(task, "IsCompleted") is true;

    /// <summary>Reads a finished story's result (so a faulted pooled task is released) and returns its exception or null.</summary>
    private static Exception? Verdict(object story)
    {
        object? task = TaskOf(story);
        object? awaiter = task == null ? null : Rf.Call(task, "GetAwaiter");
        object? captured = awaiter == null ? null : Rf.Call(awaiter, "GetExceptionResult");
        return captured == null ? null : Rf.TryGetValue(captured, "SourceException") as Exception;
    }

    // Timed out: read what finished, and declare that nobody will wait for the rest.
    private static void Release(List<object> stories)
    {
        foreach (object story in stories)
        {
            try
            {
                if (Completed(story))
                    Verdict(story);
                else
                    Rf.Call(story, "SkipWait");
            }
            catch (Exception error)
            {
                BtLog.Info("Could not release a move request: " + error.Message);
            }
        }
    }

    private static double Distance(WorldTransform a, WorldTransform b)
    {
        Vector3D d = a.Position - b.Position;
        return Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
    }

    // q and −q are the same rotation, so compare |q1·q2| against 1.
    private static bool SameOrientation(Quaternion a, Quaternion b) =>
        Math.Abs((double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z + (double)a.W * b.W) > 0.9999;

    private sealed class Move
    {
        public Move(Entity entity, WorldTransform old, WorldTransform @new)
        {
            Entity = entity;
            Old = old;
            New = @new;
        }

        public Entity Entity { get; }

        public WorldTransform Old { get; }

        public WorldTransform New { get; }
    }

    private sealed class Group
    {
        public Group(GridRef grid, List<Entity> grids, Entity? character)
        {
            Grid = grid;
            Grids = grids;
            Character = character;
        }

        public GridRef Grid { get; }

        public Entity Main => Grids[0];

        public List<Entity> Grids { get; }

        public Entity? Character { get; }

        public List<Entity> All()
        {
            var all = new List<Entity>(Grids);
            if (Character != null)
                all.Add(Character);

            return all;
        }
    }
}
