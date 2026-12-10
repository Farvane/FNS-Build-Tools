using System;
using System.Collections.Generic;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Permissions;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// The checks the game makes before a player changes a grid, for the tools that change the world on the in-process
/// server (fix asymmetry, repaint, rename, freeze). Call <see cref="Check"/> on the server thread, inside the job,
/// before anything changes.
/// </summary>
/// <remarks>
/// Mirrors the vanilla server handlers: CommonValidators.ValidateEntityOwnership (owner of the root entity),
/// PaintToolComponent.PaintBlock/PaintShip (IGameplayRules.CanCustomize, which refuses safe zones) and
/// BlockPlacerNetworkStories.DeleteBlocksInVolumeImpl (IGameMode.IsCreative, IGameplayRules.CanPlaceBlocks per block
/// box; CanRemoveBlocks for removal). The player is the server's local identity
/// (IPlayerIdentityProvider.LocalIdentity), the one the in-process client acts as. Fails closed: if anything needed is
/// missing, the action is refused.
/// </remarks>
internal static class ServerRules
{
    [Flags]
    internal enum Need
    {
        /// <summary>The player owns the target's root grid.</summary>
        Owner = 1,
        /// <summary>The player is in creative mode.</summary>
        Creative = 2,
        /// <summary>The gameplay rules allow customizing (painting) the target: no safe zone in the way.</summary>
        Customize = 4,
        /// <summary>The gameplay rules allow placing or removing blocks in the given cell boxes of the target grid.</summary>
        PlaceBlocks = 8,
        /// <summary>The gameplay rules allow removing blocks in the given cell boxes of the target grid.</summary>
        RemoveBlocks = 16,
        /// <summary>
        /// No other player owns the target's root grid; an unowned grid passes. For grids that only move along with
        /// the player's own (subgrids and docked grids in a Home Grid group).
        /// </summary>
        NotOthers = 32,
    }

    internal const string NotOwner = "not your grid";
    internal const string NotCreative = "creative mode only";
    internal const string NotAllowed = "not allowed here (safe zone or server rules)";

    /// <summary>
    /// Null when the local player may make the change to <paramref name="serverTarget"/> (a server grid or block),
    /// otherwise the reason in plain words. <paramref name="boxes"/> are grid cells, for <see cref="Need.PlaceBlocks"/>.
    /// Server thread only.
    /// </summary>
    internal static string? Check(Entity serverTarget, Need need, IEnumerable<BoundingBoxI>? boxes = null)
    {
        try
        {
            var session = serverTarget.GetSession();
            var identity = LocalIdentity(session);
            if ((need & Need.Creative) != 0 && !session.Get<IGameMode>().IsCreative(identity)) return NotCreative;
            var root = Root(serverTarget);
            var permissions = session.Get<PermissionsSessionComponent>();
            if ((need & Need.Owner) != 0 && !permissions.IsOwner(root, identity)) return NotOwner;
            // The owner as PermissionsSessionComponent reads it (the closest OwnershipComponent up the hierarchy).
            if ((need & Need.NotOthers) != 0 && root.GetClosestParentOrSelfWith<OwnershipComponent>()?.Item2?.Owner is { } owner
                && !owner.Equals(identity)) return NotOwner;
            var rules = session.Get<IGameplayRules>();
            if ((need & Need.Customize) != 0)
            {
                var context = new IGameplayRules.EntityCustomizationContext { Target = serverTarget };
                if (!rules.CanCustomize(in context).Allowed) return NotAllowed;
            }
            if ((need & (Need.PlaceBlocks | Need.RemoveBlocks)) != 0)
            {
                var grid = serverTarget.Get<CubeGridComponent>();
                var world = EntityTransformFunctions.GetWorldTransform(grid.Entity.Data);
                foreach (var box in boxes ?? Array.Empty<BoundingBoxI>())
                {
                    var context = new IGameplayRules.BlockOperationContext
                    {
                        Requester = identity,
                        TargetGrid = grid.Entity,
                        Area = CubeGridCoords.GridToWorldOriented(box, world),
                    };
                    var result = (need & Need.RemoveBlocks) != 0 ? rules.CanRemoveBlocks(in context) : rules.CanPlaceBlocks(in context);
                    if (!result.Allowed) return NotAllowed;
                }
            }
            return null;
        }
        catch (Exception error)
        {
            Diag.Failed("Permission check", error);
            return "the game's permission check is unavailable (" + error.GetType().Name + "), so nothing was changed";
        }
    }

    /// <summary>The identity the in-process client plays as.</summary>
    private static IdentityId LocalIdentity(Session session) =>
        (session.TryGet<IPlayerIdentityProvider>() ?? session.TryGet<IdentitiesSessionComponent>()
            ?? throw new InvalidOperationException("no player identities on this session")).LocalIdentity;

    /// <summary>
    /// A server job that only runs <see cref="Check"/> on each target, for an action the client then makes itself
    /// (a teleport or a stop) once the server agrees. Refused and FailedIndex name the first failure; nothing is
    /// changed here.
    /// </summary>
    internal sealed class GateJob
    {
        private readonly IReadOnlyList<(Entity Server, Need Need)> _targets;
        private volatile bool _done;
        private volatile string? _refused;
        private volatile int _failedIndex = -1;

        internal GateJob(IReadOnlyList<(Entity Server, Need Need)> targets) => _targets = targets;

        internal bool Done => _done;
        internal string? Refused => _refused;
        /// <summary>Which target failed (its index in the list), or -1.</summary>
        internal int FailedIndex => _failedIndex;

        public void Run<TContext>(TContext context)
        {
            try
            {
                for (var i = 0; i < _targets.Count; i++)
                {
                    if (Check(_targets[i].Server, _targets[i].Need) is not { } refused) continue;
                    _failedIndex = i;
                    _refused = refused;
                    return;
                }
            }
            finally { _done = true; }
        }
    }

    /// <summary>
    /// False once the game has removed the entity (ground away, deleted). A held reference outlives the entity,
    /// and TryGet, Root or DebugName on a removed one throw instead of returning null: check before reading it.
    /// </summary>
    internal static bool Exists(Entity entity)
    {
        try { return ReferenceEquals(Entity.TryGetFromDataEntity(entity.Data), entity); }
        catch (Exception) { return false; }
    }

    /// <summary>The entity's debug name for the log; DebugName throws once the entity is removed.</summary>
    internal static string NameOf(Entity entity)
    {
        try { return entity.DebugName; }
        catch (Exception) { return "a removed block"; }
    }

    /// <summary>The top of the entity hierarchy (a block's grid), as ValidateEntityOwnership walks it.</summary>
    internal static Entity Root(Entity entity)
    {
        var hierarchy = entity.TryGet<HierarchyComponent>();
        while (hierarchy?.Parent is { } parent)
        {
            entity = parent;
            hierarchy = entity.TryGet<HierarchyComponent>();
        }
        return entity;
    }
}
