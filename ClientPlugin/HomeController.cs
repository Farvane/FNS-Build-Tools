using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using Keen.Game2.Simulation.GameSystems.AdminTools;
using Keen.Game2.Simulation.Replication;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.NetworkStories;
using Keen.VRage.Physics.Data;

namespace Farvane.BuildTools;

/// <summary>
/// Home Grid: moves the looked-at grid so its pivot (CoG or CoM) sits at world
/// 0,0,0 with its axes on the world axes. Grids joined by rotors, pistons, hinges
/// and connectors (the Terminal connection group) and the local character keep
/// their pose relative to it. Stages:
///   1. gather the group and check that the destination is clear of other grids;
///   2. ask the in-process server whether the game's rules allow it (<see cref="Gate"/>): creative mode
///      and the player's own grid, for every grid that will move;
///   3. if the grid or player is moving, stop the group (IGameServer.StopEntityMovement) and wait until still;
///   4. teleport each entity (EntityAdmin.TeleportEntity);
///   5. stop the group again so it arrives at rest.
/// The game's own check on that teleport ([Server("ValidateAdminAccess")]) accepts every client: in 4.1.1.90
/// CoreValidators.HasAdminAccess returns true. So the plugin makes the check itself, and only where it can:
/// on a remote server nothing can be checked on the server, and Home, Return and the views refuse there.
/// The previous pose is kept for Return.
/// No C# async here: Game2.Client defines its own AsyncVoidMethodBuilder and
/// NetworkStory.Task is the game's task type, so progress is polled on the UI thread. Every
/// story's result is read (or the story is SkipWait-ed on timeout): a faulted pooled task keeps
/// its exception until someone reads it.
/// Call from the UI thread (screen buttons and hotkeys both run there).
/// </summary>
internal sealed class HomeController
{
    private const double MaxLinearSpeed = 0.05;   // m/s
    private const double MaxAngularSpeed = 0.01;  // rad/s
    private const double ConventionTolerance = 0.001; // m
    private const double ClearanceMargin = 0.5; // m
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(3);

    private readonly SymmetryController _context;
    private List<Saved>? _undo;
    private bool _busy;

    public HomeController(SymmetryController context) => _context = context;

    /// <summary>Refuse to land on other grids. Settable from settings.json (HomeClearanceCheck).</summary>
    public bool ClearanceCheck { get; set; } = true;

    public bool CanReturn => _undo is not null;

    /// <summary>Validates and starts the move; throws InvalidOperationException if it cannot start. <paramref name="report"/> gets the outcome.</summary>
    public void Home(bool useCenterOfMass, Action<string> report)
    {
        if (_busy) throw new InvalidOperationException("A move is already in progress");
        var group = Gather();
        // Plan once up front: validates conventions and clearance before anything is touched.
        var plan = Plan(group, useCenterOfMass);
        if (ClearanceCheck) CheckClearance(group, plan);
        Gate(GroupRules(group.Grids), "Home Grid", report, () => HomeAllowed(group, useCenterOfMass, report),
            index => GridName(group.Grids[index]));
    }

    private void HomeAllowed(Group group, bool useCenterOfMass, Action<string> report)
    {
        var moving = IsMoving(group.Main) || (group.Character is not null && IsMoving(group.Character));
        var server = group.Grid.TryGetSession<IGameServer>();
        if (!moving)
        {
            Execute(group, useCenterOfMass, server, report, stopped: false);
            return;
        }
        if (server is null)
            throw new InvalidOperationException("The grid or you are moving, and stopping needs a single-player or hosted game. Stop first, then try again");

        // Stop everything that will move, wait for the replicas to read still, then plan from the stopped poses.
        _busy = true;
        foreach (var entity in group.All) server.StopEntityMovement(entity);
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            var still = !IsMoving(group.Main) && (group.Character is null || !IsMoving(group.Character));
            if (!still && DateTime.UtcNow - started < StopTimeout) return;
            timer.Stop();
            _busy = false;
            if (!still)
            {
                report("Could not stop the grid within " + StopTimeout.TotalSeconds +
                    " s (thrusters or gravity still acting?). Nothing was moved");
                return;
            }
            try
            {
                Execute(group, useCenterOfMass, server, report, stopped: true);
            }
            catch (InvalidOperationException error)
            {
                report(error.Message);
            }
            catch (Exception error)
            {
                Log.Default.WriteLine("[FNS Build Tools] Home failed after stopping: " + error);
                report("Home failed (" + error.GetType().Name + "). Check the SE2 log");
            }
        };
        timer.Start();
    }

    public static readonly string[] ViewNames = { "Front", "Back", "Left", "Right", "Top", "Bottom" };

    private static readonly Base6Directions.Direction[] ViewSides =
    {
        Base6Directions.Direction.Forward, Base6Directions.Direction.Backward, Base6Directions.Direction.Left,
        Base6Directions.Direction.Right, Base6Directions.Direction.Up, Base6Directions.Direction.Down,
    };

    private Saved? _viewReturn;

    /// <summary>
    /// Moves the player to look at the target grid's CoG from one side, square to its axes and far
    /// enough to frame it. The first view remembers where you were for <see cref="ReturnFromView"/>.
    /// </summary>
    public void View(int side, Action<string> report)
    {
        if (_busy) throw new InvalidOperationException("A move is already in progress");
        var target = _context.RequireTarget(out var grid);
        var character = _context.LocalCharacter() ?? throw new InvalidOperationException("Your character is unavailable");
        var spans = SymmetryController.Bounds(grid);
        var pivot = new Vector3((float)(spans.X.PlaneDistance * 0.125), (float)(spans.Y.PlaneDistance * 0.125), (float)(spans.Z.PlaneDistance * 0.125));
        var radius = 0.5 * Math.Sqrt(spans.X.Meters * spans.X.Meters + spans.Y.Meters * spans.Y.Meters + spans.Z.Meters * spans.Z.Meters);
        var distance = (float)ViewFraming.Distance(radius);
        var outward = Base6Directions.GetVector(ViewSides[side]);
        // Top and bottom keep the ship's nose at the top of the view.
        var up = side < 4 ? Base6Directions.GetVector(Base6Directions.Direction.Up) : Base6Directions.GetVector(Base6Directions.Direction.Forward);
        var local = new WorldTransform(new Vector3D(pivot + outward * distance), Quaternion.CreateFromForwardUp(-outward, up));
        var gridWorld = EntityTransformFunctions.GetWorldTransform(target.RootEntity.Data);
        var pose = gridWorld * local; // parent * child
        var world = new WorldTransform(pose.Position, Quaternion.Normalize(pose.Orientation));
        var current = EntityTransformFunctions.GetWorldTransform(character.Data);
        var server = grid.TryGetSession<IGameServer>();
        // Moving the player anywhere is free travel: creative mode only.
        Gate(new[] { (grid.Entity, ServerRules.Need.Creative) }, "Views", report, () =>
        {
            _viewReturn ??= new Saved(new WeakReference<Entity>(character), current);
            Send(new[] { (character, world) }, report, () =>
            {
                server?.StopEntityMovement(character);
                return string.Format(CultureInfo.InvariantCulture, "{0} view, {1:0} m from the grid's center. \"Back from view\" returns you",
                    ViewNames[side], distance);
            });
        });
    }

    public void ReturnFromView(Action<string> report)
    {
        if (_busy) throw new InvalidOperationException("A move is already in progress");
        if (_viewReturn is not { } saved || !saved.Entity.TryGetTarget(out var character))
            throw new InvalidOperationException("No view to return from");
        Gate(new[] { (character, ServerRules.Need.Creative) }, "Back from view", report, () =>
            Send(new[] { (character, saved.Transform) }, report, () =>
            {
                _viewReturn = null;
                return "Back where you were before the views";
            }));
    }

    public void Return(Action<string> report)
    {
        if (_busy) throw new InvalidOperationException("A move is already in progress");
        if (_undo is null) throw new InvalidOperationException("Nothing to return: Home a grid first");
        var moves = new List<(Entity, WorldTransform)>();
        foreach (var saved in _undo)
            if (saved.Entity.TryGetTarget(out var entity)) moves.Add((entity, saved.Transform));
        var grids = moves.Select(m => m.Item1).Where(e => CubeGrid(e) is not null).ToList();
        if (grids.Count == 0) throw new InvalidOperationException("The homed grid no longer exists");
        // Same rules as Home: the grids may have changed hands, or the game left creative mode, since.
        Gate(GroupRules(grids), "Return grid", report, () =>
            Send(moves, report, () =>
            {
                _undo = null;
                return "Returned " + moves.Count + " entit" + (moves.Count == 1 ? "y" : "ies") + " to where they were";
            }), index => GridName(grids[index]));
    }

    /// <summary>
    /// Creative mode for every move. The main grid (first) must be the player's; grids that only come along with it
    /// (subgrids, docked grids) must not be another player's, so an unowned rotor top or derelict still moves.
    /// </summary>
    private static (Entity, ServerRules.Need)[] GroupRules(IReadOnlyList<Entity> grids) =>
        grids.Select((grid, index) => (grid, ServerRules.Need.Creative |
            (index == 0 ? ServerRules.Need.Owner : ServerRules.Need.NotOthers))).ToArray();

    private static string GridName(Entity entity) => CubeGrid(entity) is { } grid ? Name(grid) : "a grid";

    /// <summary>
    /// Asks the in-process server whether the game's rules allow the move (each target's Need), then runs <paramref name="proceed"/> on the UI thread; nothing stops or moves before that. Throws
    /// InvalidOperationException as a client of a remote server, where no server-side check is possible.
    /// </summary>
    private void Gate(IReadOnlyList<(Entity Client, ServerRules.Need Need)> targets, string action, Action<string> report, Action proceed,
        Func<int, string>? describe = null)
    {
        var (replication, replay) = ServerRename.ClientReplication(targets[0].Client.GetSession(), action);
        var job = new ServerRules.GateJob(targets.Select(t => (ServerRename.ServerEntityOf(replay, t.Client), t.Need)).ToList());
        ServerRename.Post(replication, job);
        _busy = true;
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (!job.Done && DateTime.UtcNow - started < GateTimeout) return;
            timer.Stop();
            _busy = false;
            if (!job.Done)
            {
                report(action + ": the server has not answered. Nothing was moved");
                return;
            }
            if (job.Refused is { } refused)
            {
                // Name the grid only when it matters: which grid in the group is not the player's.
                var which = describe is not null && job.FailedIndex >= 0 && refused == ServerRules.NotOwner
                    ? " (" + describe(job.FailedIndex) + ")" : "";
                report(action + " refused: " + refused + which + ". Nothing was moved");
                return;
            }
            try
            {
                proceed();
            }
            catch (InvalidOperationException error)
            {
                report(error.Message);
            }
            catch (Exception error)
            {
                Log.Default.WriteLine("[FNS Build Tools] " + action + " failed: " + error);
                report(action + " failed (" + error.GetType().Name + "). Check the SE2 log");
            }
        };
        timer.Start();
    }

    private Group Gather()
    {
        var target = _context.RequireTarget(out var grid);
        var main = target.RootEntity;
        // Main grid first, then the rest of its mechanical/connector group, then the player.
        var grids = new List<Entity> { main };
        foreach (var other in grid.GetAllGridsInShip())
            if (other is not null && !grids.Contains(other)) grids.Add(other);
        var character = _context.LocalCharacter();
        if (character is not null && grids.Contains(character)) character = null;
        return new Group(grid, main, grids, character);
    }

    private static IReadOnlyList<Move> Plan(Group group, bool useCenterOfMass)
    {
        var mainOld = EntityTransformFunctions.GetWorldTransform(group.Main.Data);
        var pivot = Pivot(group, useCenterOfMass);
        var mainNew = new WorldTransform(-new Vector3D(pivot), Quaternion.Identity);
        var moves = new List<Move>();
        foreach (var entity in group.All)
        {
            var old = EntityTransformFunctions.GetWorldTransform(entity.Data);
            var relative = WorldTransform.GetRelativeTransform(old, mainOld);
            // WorldTransform * WorldTransform is parent * child (IL: Ori = a.Ori·b.Ori,
            // Pos = a.Pos + rotate(b.Pos, a.Ori)). GetRelativeTransform returns a WorldTransform,
            // so recompose as anchor * relative. (RelativeTransform * WorldTransform, which fast
            // travel uses, takes the parent on the right; that overload does not apply here.)
            var rebuilt = mainOld * relative;
            if (Distance(rebuilt, old) > ConventionTolerance || !SameOrientation(rebuilt.Orientation, old.Orientation))
            {
                Log.Default.WriteLine("[FNS Build Tools] Transform check failed for " + entity.DebugName +
                    ": old=" + old + " rebuilt=" + rebuilt + " anchor=" + mainOld);
                throw new InvalidOperationException("Transform check failed; nothing was moved. Please report this with the SE2 log");
            }
            var moved = mainNew * relative;
            moves.Add(new Move(entity, old, new WorldTransform(moved.Position, Quaternion.Normalize(moved.Orientation))));
        }
        return moves;
    }

    private static Vector3 Pivot(Group group, bool useCenterOfMass)
    {
        if (useCenterOfMass)
        {
            if (!group.Main.Data.TryGet<RigidBodyMassProperties>(out var mass))
                throw new InvalidOperationException("Center of mass is unavailable for this grid (static grids have none). Use CoG");
            return mass.CenterOfMass;
        }
        // Center of the block bounding box: (Min + Max) / 2 cells × 0.25 m = PlaneDistance × 0.125.
        var spans = SymmetryController.Bounds(group.Grid);
        return new Vector3((float)(spans.X.PlaneDistance * 0.125), (float)(spans.Y.PlaneDistance * 0.125),
            (float)(spans.Z.PlaneDistance * 0.125));
    }

    private void Execute(Group group, bool useCenterOfMass, IGameServer? server, Action<string> report, bool stopped)
    {
        var moves = Plan(group, useCenterOfMass);
        // Record before sending: if the server applies only some moves, Return can still restore all.
        _undo = moves.Select(m => new Saved(new WeakReference<Entity>(m.Entity), m.Old)).ToList();
        var gridCount = group.Grids.Count;
        Send(moves.Select(m => (m.Entity, m.New)), report, () =>
        {
            // Teleport keeps velocity; zero it so the group arrives at rest.
            if (server is not null)
                foreach (var entity in group.All) server.StopEntityMovement(entity);
            return string.Format(CultureInfo.InvariantCulture,
                "{0}Grid homed to 0,0,0 by {1} ({2} grid{3}{4}). Ctrl+Alt+Shift+O returns it",
                stopped ? "Stopped, then homed. " : "", useCenterOfMass ? "CoM" : "CoG", gridCount,
                gridCount == 1 ? "" : "s", group.Character is null ? "" : " + you");
        });
    }

    /// <summary>Refuses if another grid's bounds overlap where the group's grids will land.</summary>
    private static void CheckClearance(Group group, IReadOnlyList<Move> plan)
    {
        // Every grid the session knows (single-player or host: all of them). Until v1.0.2 this read the private
        // GridIdSessionComponent registry, which 4.1.x no longer puts on the client session, so the check was skipped.
        List<Entity> others;
        try
        {
            others = group.Grid.Entity.GetSession().GetEntitiesOfType<CubeGridComponent>().ToList();
        }
        catch (Exception error)
        {
            Log.Default.WriteLine("[FNS Build Tools] Clearance check unavailable: " + error);
            throw new InvalidOperationException("Could not check the origin for other grids (" + error.GetType().Name +
                "). Nothing was moved. Set HomeClearanceCheck to false in settings.json to home without the check");
        }
        var destinations = new List<BoundingBoxD>();
        foreach (var move in plan)
            if (CubeGrid(move.Entity) is { } grid) destinations.Add(WorldBox(grid, move.New));
        var blocking = new List<string>();
        foreach (var other in others)
        {
            if (other is null || group.Grids.Contains(other) || CubeGrid(other) is not { GridClosing: false } grid) continue;
            if (grid.CubeBlockStorage.CubeBlockCount == 0) continue;
            var box = WorldBox(grid, EntityTransformFunctions.GetWorldTransform(other.Data));
            if (destinations.Any(d => Overlaps(d, box, ClearanceMargin))) blocking.Add(Name(grid));
        }
        if (blocking.Count > 0)
            throw new InvalidOperationException("The origin is not clear: " + string.Join(", ", blocking.Take(3)) +
                (blocking.Count > 3 ? " and " + (blocking.Count - 3) + " more" : "") +
                " would overlap. Move it away first, or set HomeClearanceCheck to false in settings.json");
    }

    private static CubeGridComponent? CubeGrid(Entity entity)
    {
        try
        {
            return entity.TryGet<CubeGridComponent>(default(StringId));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static BoundingBoxD WorldBox(CubeGridComponent grid, WorldTransform transform)
    {
        var spans = SymmetryController.Bounds(grid);
        var cells = new BoundingBoxI(new Vector3I(spans.X.Min, spans.Y.Min, spans.Z.Min),
            new Vector3I(spans.X.Max, spans.Y.Max, spans.Z.Max));
        return CubeGridCoords.GridToWorld(cells, transform);
    }

    private static bool Overlaps(BoundingBoxD a, BoundingBoxD b, double margin) =>
        a.Min.X - margin < b.Max.X && b.Min.X - margin < a.Max.X &&
        a.Min.Y - margin < b.Max.Y && b.Min.Y - margin < a.Max.Y &&
        a.Min.Z - margin < b.Max.Z && b.Min.Z - margin < a.Max.Z;

    private static string Name(CubeGridComponent grid)
    {
        try
        {
            var text = grid.DisplayName.ToString();
            return string.IsNullOrWhiteSpace(text) ? "a grid" : "'" + text + "'";
        }
        catch (Exception)
        {
            return "a grid";
        }
    }

    private static bool IsMoving(Entity entity) =>
        entity.Data.TryGet<RigidBodyData>(out var motion) &&
        (motion.LinearVelocity.Length() > MaxLinearSpeed || motion.AngularVelocity.Length() > MaxAngularSpeed);

    private void Send(IEnumerable<(Entity Entity, WorldTransform Transform)> moves, Action<string> report, Func<string> onSuccess)
    {
        // Issue every request in the same frame, in order, so the group stays together;
        // then poll the server's verdicts.
        var stories = moves.Select(m => EntityAdmin.TeleportEntity(m.Entity, m.Transform)).ToList();
        _busy = true;
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            string message;
            try
            {
                var timedOut = DateTime.UtcNow - started > ServerTimeout;
                if (!timedOut && stories.Any(s => !s.Task.IsCompleted)) return;
                if (timedOut)
                {
                    Release(stories);
                    message = "No reply from the server after " + ServerTimeout.TotalSeconds +
                        " s. Check where the grid is; Return may not apply";
                }
                else
                {
                    // Read every verdict (ToList), not only up to the first failure.
                    var failure = stories.Select(s => s.Task.GetAwaiter().GetExceptionResult()).ToList()
                        .FirstOrDefault(e => e is not null);
                    if (failure is null) message = onSuccess();
                    else
                    {
                        Log.Default.WriteLine("[FNS Build Tools] Move rejected: " + failure.SourceException);
                        message = "The server rejected the move (" + failure.SourceException.GetType().Name + "). Check the SE2 log";
                    }
                }
            }
            catch (Exception error)
            {
                Log.Default.WriteLine("[FNS Build Tools] Move status unavailable: " + error);
                message = "Move status unavailable (" + error.GetType().Name + "). Check the SE2 log";
            }
            timer.Stop();
            _busy = false;
            report(message);
        };
        timer.Start();
    }

    // Timed out: read what finished, and declare that nobody will wait for the rest.
    private static void Release(List<NetworkStory> stories)
    {
        foreach (var story in stories)
        {
            try
            {
                if (story.Task.IsCompleted) _ = story.Task.GetAwaiter().GetExceptionResult();
                else story.SkipWait();
            }
            catch (Exception error)
            {
                Log.Default.WriteLine("[FNS Build Tools] Could not release a move request: " + error.Message);
            }
        }
    }

    private static double Distance(WorldTransform a, WorldTransform b) => Length(a.Position - b.Position);

    // q and −q are the same rotation, so compare |q1·q2| against 1.
    private static bool SameOrientation(Quaternion a, Quaternion b) =>
        Math.Abs((double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z + (double)a.W * b.W) > 0.9999;

    private static double Length(Vector3D v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private sealed record Saved(WeakReference<Entity> Entity, WorldTransform Transform);

    private sealed record Move(Entity Entity, WorldTransform Old, WorldTransform New);

    private sealed record Group(CubeGridComponent Grid, Entity Main, List<Entity> Grids, Entity? Character)
    {
        public IEnumerable<Entity> All => Character is null ? Grids : Grids.Append(Character);
    }
}
