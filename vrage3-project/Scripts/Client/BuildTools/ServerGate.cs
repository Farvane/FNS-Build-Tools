// FNS Build Tools (vanilla mod): the game's rules, checked on the in-process server. Port of the plugin's
// ClientPlugin/ServerRules.cs (all six needs: Home Grid, Return, the views, Freeze, repaint, rename, fix asymmetry) and of
// the replication helpers in ServerRename.cs (PostInvoke, TranslateLocalToRemote), all by reflection.
// Why: the game's own check on the admin teleport (CoreValidators.HasAdminAccess) returns true for every client in 4.1.x,
// so Build Tools makes the checks itself, on the server thread, before anything moves; and refuses as a client of a remote
// server, where it cannot check. Fails closed: anything missing refuses the action.
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>What a gated action needs on each target.</summary>
[Flags]
internal enum Need
{
    /// <summary>The player owns the target's root grid.</summary>
    Owner = 1,

    /// <summary>The player is in creative mode.</summary>
    Creative = 2,

    /// <summary>The gameplay rules allow customizing (painting) the target: no safe zone in the way.</summary>
    Customize = 4,

    /// <summary>The gameplay rules allow placing blocks in the given cell boxes of the target grid.</summary>
    PlaceBlocks = 8,

    /// <summary>The gameplay rules allow removing blocks in the given cell boxes of the target grid.</summary>
    RemoveBlocks = 16,

    /// <summary>No other player owns the target's root grid; an unowned grid passes (grids that only come along).</summary>
    NotOthers = 32,
}

/// <summary>In-process server access and rule checks.</summary>
internal static class ServerGate
{
    public const string NotOwner = "not your grid";
    public const string NotCreative = "creative mode only";
    public const string NotAllowed = "not allowed here (safe zone or server rules)";

    private const string Rules = "Keen.Game2.Simulation.GameSystems.Player.IGameplayRules";

    private const string Replications = "Keen.VRage.Multiplayer.Replications.InProcess.";

    /// <summary>The client half of the in-process replication and its replay context; throws with a player-facing reason.</summary>
    public static (object Replication, object Replay) ClientReplication(string feature)
    {
        Session session = BtGame.Session ?? throw new InvalidOperationException("Load a world first");
        Type type = Rf.TypeOf(Replications + "InProcessReplicationSessionComponent", "VRage.Multiplayer");
        object replication = Rf.SessionComponent(session, type)
            ?? throw new InvalidOperationException(feature + " needs single-player or a game you host");
        if (Rf.Get(replication, "IsServer") is true)
            throw new InvalidOperationException(feature + " must start from the client side; this is unsupported");

        object replay = Rf.Get(replication, "ReplayContext")
            ?? throw new InvalidOperationException("The in-process replication context is unavailable; " + feature + " needs single-player or a game you host");
        return (replication, replay);
    }

    /// <summary>The server entity of a client replica.</summary>
    public static Entity ServerEntityOf(object replay, Entity client)
    {
        try
        {
            return Rf.Call(replay, "TranslateLocalToRemote", (object)client) as Entity
                ?? throw new InvalidOperationException("The grid has no server counterpart");
        }
        catch (KeyNotFoundException)
        {
            throw new InvalidOperationException("The grid has no server counterpart; look at it again and retry");
        }
    }

    /// <summary>Runs <paramref name="job"/>'s public <c>Run&lt;TContext&gt;(TContext)</c> on the in-process server thread.</summary>
    public static void Post(object replication, object job)
    {
        Type contextType = Rf.TypeOf(Replications + "SceneContext", "VRage.Multiplayer");
        MethodInfo run = job.GetType().GetMethod("Run")!.MakeGenericMethod(contextType);
        Delegate action = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(contextType), job, run);
        Rf.Call(replication, "PostInvoke", action);
    }

    /// <summary>
    /// Null when the local player may change <paramref name="serverTarget"/> (a server grid), otherwise the reason in
    /// plain words. Server thread only.
    /// </summary>
    public static string? Check(Entity serverTarget, Need need, List<BoundingBoxI>? boxes = null)
    {
        try
        {
            Session session = BtGame.Server ?? throw new InvalidOperationException("no in-process server");
            object identity = LocalIdentity(session);
            if ((need & Need.Creative) != 0)
            {
                object mode = Get(session, "Keen.Game2.Simulation.GameSystems.Player.IGameMode");
                if (BtGame.Method(mode.GetType(), "IsCreative", identity.GetType()).Invoke(mode, new[] { identity }) is not true)
                    return NotCreative;
            }

            Entity root = Root(serverTarget);
            if ((need & Need.Owner) != 0)
            {
                object permissions = Get(session, "Keen.Game2.Simulation.GameSystems.Permissions.PermissionsSessionComponent");
                if (Rf.Call(permissions, "IsOwner", root, identity) is not true)
                    return NotOwner;
            }

            if ((need & Need.NotOthers) != 0)
            {
                Type ownershipType = Rf.TypeOf("Keen.Game2.Simulation.GameSystems.Ownership.OwnershipComponent", BtGame.Sim);
                object? owner = Rf.TryGetValue(Rf.Component(root, ownershipType), "Owner");
                if (owner != null && IsSomeone(owner) && !owner.Equals(identity))
                    return NotOwner;
            }

            if ((need & Need.Customize) != 0)
            {
                object context = Context("EntityCustomizationContext");
                Rf.Set(context, "Target", serverTarget);
                if (!Allowed(session, "CanCustomize", context))
                    return NotAllowed;
            }

            if ((need & (Need.PlaceBlocks | Need.RemoveBlocks)) != 0)
            {
                // Fails closed: placing or removing without naming the cells is a mistake in the caller.
                if (boxes == null)
                    throw new InvalidOperationException("no cell boxes to check");

                WorldTransform world = EntityTransformFunctions.GetWorldTransform(serverTarget.Data);
                foreach (BoundingBoxI box in boxes)
                {
                    object context = Context("BlockOperationContext");
                    Rf.Set(context, "Requester", identity);
                    Rf.Set(context, "TargetGrid", serverTarget);
                    Rf.Set(context, "Area", BtGame.CellBoxWorld(BtGame.ToCellBox(box), world));
                    if (!Allowed(session, (need & Need.RemoveBlocks) != 0 ? "CanRemoveBlocks" : "CanPlaceBlocks", context))
                        return NotAllowed;
                }
            }

            return null;
        }
        catch (Exception error)
        {
            BtLog.Info("Permission check failed: " + error);
            return "the game's permission check is unavailable (" + error.GetType().Name + "), so nothing was changed";
        }
    }

    /// <summary>False once the game has removed the entity (a held reference outlives it; reads on it throw).</summary>
    public static bool Exists(Entity entity)
    {
        try
        {
            return ReferenceEquals(Entity.TryGetFromDataEntity(entity.Data), entity);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The top of the entity hierarchy (a block's grid), as the game's ownership check walks it.</summary>
    public static Entity Root(Entity entity)
    {
        HierarchyComponent? hierarchy = entity.TryGet<HierarchyComponent>(default);
        while (hierarchy?.Parent is { } parent)
        {
            entity = parent;
            hierarchy = entity.TryGet<HierarchyComponent>(default);
        }

        return entity;
    }

    /// <summary>The server entity of each client entity, or null for all when there is no in-process server; unpaired ones map to null.</summary>
    public static Func<Entity, Entity?>? ServerTwins(string feature)
    {
        object replay;
        try
        {
            (_, replay) = ClientReplication(feature);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        return client =>
        {
            try
            {
                return ServerEntityOf(replay, client);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        };
    }

    private static object Context(string name)
    {
        Type type = Rf.TypeOf(Rules + "+" + name, BtGame.Sim);
        return Activator.CreateInstance(type) ?? throw new MissingMemberException(type.Name, ".ctor()");
    }

    private static bool Allowed(Session session, string method, object context) =>
        Rf.Call(Get(session, Rules), method, context) is { } result && Rf.Get(result, "Allowed") is true;

    /// <summary>The identity the in-process client plays as.</summary>
    private static object LocalIdentity(Session session)
    {
        object? provider = TryGet(session, "Keen.Game2.Simulation.GameSystems.Ownership.IPlayerIdentityProvider")
            ?? TryGet(session, "Keen.Game2.Simulation.GameSystems.Identities.IdentitiesSessionComponent")
            ?? throw new InvalidOperationException("no player identities on this session");
        return Rf.Get(provider, "LocalIdentity") ?? throw new InvalidOperationException("no local identity");
    }

    // An owner value that is not the empty identity (IdentityId default = nobody).
    private static bool IsSomeone(object owner) => !owner.Equals(Activator.CreateInstance(owner.GetType()));

    private static object Get(Session session, string typeName) =>
        TryGet(session, typeName) ?? throw new InvalidOperationException(typeName.Substring(typeName.LastIndexOf('.') + 1) + " is unavailable");

    private static object? TryGet(Session session, string typeName)
    {
        Type? type = Rf.TypeOrNull(typeName, BtGame.Sim);
        return type == null ? null : BtGame.SessionTryGet(session, type);
    }
}

/// <summary>
/// A server job that only checks the rules on each target, for an action the client then makes itself (a teleport, a
/// stop) once the server agrees. Nothing changes here.
/// </summary>
internal sealed class GateJob
{
    private readonly List<(Entity Server, Need Need)> _targets;
    private volatile bool _done;
    private volatile string? _refused;
    private volatile int _failedIndex = -1;

    public GateJob(List<(Entity Server, Need Need)> targets) => _targets = targets;

    public bool Done => _done;

    public string? Refused => _refused;

    /// <summary>Which target failed (its index), or -1.</summary>
    public int FailedIndex => _failedIndex;

    /// <summary>Called on the server thread through ServerGate.Post.</summary>
    public void Run<TContext>(TContext context)
    {
        try
        {
            for (int i = 0; i < _targets.Count; i++)
            {
                if (ServerGate.Check(_targets[i].Server, _targets[i].Need) is not { } refused)
                    continue;

                _failedIndex = i;
                _refused = refused;
                return;
            }
        }
        finally
        {
            _done = true;
        }
    }
}
