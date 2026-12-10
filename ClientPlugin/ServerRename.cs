using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Multiplayer.SecureIds;

namespace Farvane.BuildTools;

/// <summary>A block selected in the vanilla Control Panel, resolved to its server entity while the panel was open.</summary>
/// <remarks>
/// Panel rows carry a per-client secure <see cref="EntityId"/> that the server drops when the panel closes, so the id
/// is turned into the server entity right away (on the server thread, see <see cref="ServerRename.Resolve"/>).
/// </remarks>
internal sealed class PanelBlock
{
    private Entity? _server;
    private volatile bool _resolved;

    internal PanelBlock(string name, EntityId id, Session clientSession)
    {
        Name = name;
        Id = id;
        ClientSession = clientSession;
    }

    internal string Name { get; }
    internal EntityId Id { get; }
    internal Session ClientSession { get; }
    internal bool Resolved => _resolved;
    internal Entity? Server => _resolved ? _server : null;

    /// <summary>Called once on the server thread.</summary>
    internal void Complete(Entity? server)
    {
        _server = server;
        _resolved = true; // volatile write publishes _server
    }
}

/// <summary>
/// Renames selected blocks on the in-process server.
/// </summary>
/// <remarks>
/// FunctionalBlockComponent.DisplayName is a sync property the client may not set. The vanilla Control Panel renames
/// through a streamed detail model whose server half sets the server block's DisplayName, but only while the panel is
/// open (closing it detaches the model). This does the server half directly: each block is mapped to its server
/// entity (an F-selected client replica through the in-process ReplayContext, a Control Panel row through the server's
/// secure-id table) and the write is posted with InProcessReplicationSessionComponent.PostInvoke, which runs the action
/// on the other side of the in-process replication. Single-player or host only.
/// </remarks>
internal static class ServerRename
{
    // These types are internal to VRage.Multiplayer, so they are reached by name.
    private const string Namespace = "Keen.VRage.Multiplayer.Replications.InProcess.";
    private static readonly Type? ReplicationType = AccessTools.TypeByName(Namespace + "InProcessReplicationSessionComponent");
    private static readonly Type? SceneContextType = AccessTools.TypeByName(Namespace + "SceneContext");
    private static readonly FieldInfo? SceneSessionComponent = SceneContextType is null ? null : AccessTools.Field(SceneContextType, "SessionComponent");
    private static readonly MethodInfo? IsServer = ReplicationType is null ? null : AccessTools.PropertyGetter(ReplicationType, "IsServer");
    private static readonly MethodInfo? Replay = ReplicationType is null ? null : AccessTools.PropertyGetter(ReplicationType, "ReplayContext");
    private static readonly MethodInfo? PostInvoke = ReplicationType is null ? null : AccessTools.Method(ReplicationType, "PostInvoke");
    private static readonly MethodInfo? TranslateLocalToRemote = Replay is null ? null
        : AccessTools.Method(Replay.ReturnType, "TranslateLocalToRemote", new[] { typeof(object) });
    private static readonly MethodInfo? TranslateRemoteToLocal = Replay is null ? null
        : AccessTools.Method(Replay.ReturnType, "TranslateObject", new[] { typeof(object) });

    private static readonly TimeSpan CheckDelay = TimeSpan.FromSeconds(1.5);

    internal static bool Available => ReplicationType is not null && SceneContextType is not null && SceneSessionComponent is not null
        && IsServer is not null && Replay is not null && PostInvoke is not null && TranslateLocalToRemote is not null && TranslateRemoteToLocal is not null;

    /// <summary>
    /// Looks up Control Panel ids on the server while the panel is open. Returns false (blocks stay unresolved)
    /// when there is no in-process server.
    /// </summary>
    internal static bool Resolve(Session clientSession, IReadOnlyList<PanelBlock> blocks)
    {
        if (blocks.Count == 0 || !Available) return false;
        var replication = clientSession.TryGet(ReplicationType!);
        if (replication is null || (bool)IsServer!.Invoke(replication, null)!) return false;
        Post(replication, new Lookup(blocks));
        return true;
    }

    /// <summary>
    /// Validates every block, then posts all renames to the server in one action. Throws before anything changes.
    /// If the game's rules refuse the renames (not your grid), <paramref name="refused"/> gets the reason once the
    /// server has answered.
    /// </summary>
    internal static string Apply(IReadOnlyList<(object Target, string Name)> renames, Action<string>? refused = null)
    {
        if (renames.Count == 0) return "Nothing to rename.";
        if (!Available)
            throw new NotSupportedException("The in-process replication API changed in this game build; renaming is unavailable.");

        var session = renames[0].Target switch
        {
            Entity entity => entity.GetSession(),
            PanelBlock block => block.ClientSession,
            _ => throw new InvalidOperationException("A selected block is no longer available."),
        };
        var replication = session.TryGet(ReplicationType!)
            ?? throw new NotSupportedException("Renaming needs single-player or a hosted game.");
        if ((bool)IsServer!.Invoke(replication, null)!)
            throw new NotSupportedException("The selected blocks are not client replicas; renaming them here is unsupported.");
        var replay = Replay!.Invoke(replication, null)
            ?? throw new NotSupportedException("The in-process replication context is unavailable.");

        var jobs = renames.Select(rename => rename.Target switch
        {
            Entity client => new Job(client, ServerEntityOf(replay, client), rename.Name),
            PanelBlock block => new Job(ClientEntityOf(replay, ServerEntityOf(block)), ServerEntityOf(block), rename.Name),
            _ => throw new InvalidOperationException("A selected block is no longer available."),
        }).ToList();
        var batch = new Batch(jobs);
        Post(replication, batch);
        ScheduleCheck(batch, refused);
        Diag.Info("Sent " + jobs.Count + " rename(s) to the server.");
        return "Renaming " + jobs.Count + " block(s)…";
    }

    /// <summary>Runs <paramref name="job"/>'s public <c>Run&lt;TContext&gt;(TContext)</c> on the in-process server thread.</summary>
    internal static void Post(object replication, object job)
    {
        var run = job.GetType().GetMethod("Run")!.MakeGenericMethod(SceneContextType!);
        var action = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(SceneContextType!), job, run);
        PostInvoke!.Invoke(replication, new object[] { action });
    }

    internal static Entity ServerEntityOf(object replay, Entity client)
    {
        try
        {
            return TranslateLocalToRemote!.Invoke(replay, new object[] { client }) as Entity
                ?? throw new InvalidOperationException("The selected block " + client.DebugName + " has no server counterpart.");
        }
        catch (TargetInvocationException error) when (error.InnerException is KeyNotFoundException)
        {
            throw new InvalidOperationException("The selected block " + client.DebugName + " has no server counterpart. Reselect it and try again.");
        }
    }

    private static Entity ServerEntityOf(PanelBlock block)
    {
        if (!block.Resolved)
            throw new InvalidOperationException("The Control Panel selection is still being looked up. Try again in a moment.");
        return block.Server
            ?? throw new InvalidOperationException("\"" + block.Name + "\" could not be found on the server. Select it again in the Control Panel.");
    }

    /// <summary>The client replica of a server entity, for the follow-up check only (null when unpaired).</summary>
    internal static Entity? ClientEntityOf(object replay, Entity server)
    {
        try { return TranslateRemoteToLocal!.Invoke(replay, new object[] { server }) as Entity; }
        catch (TargetInvocationException) { return null; }
    }

    /// <summary>After replication, confirms the client replicas show the new names and logs the result.</summary>
    /// <summary>
    /// The client half of the in-process replication for <paramref name="session"/> (a client session) and its replay
    /// context, which maps client replicas to server entities. Throws <see cref="InvalidOperationException"/> with a
    /// player-facing reason when there is no in-process server (dedicated server or joined game).
    /// </summary>
    internal static (object Replication, object Replay) ClientReplication(Session session, string feature)
    {
        if (!Available)
            throw new InvalidOperationException("The in-process replication API changed in SE2 " + SymmetryController.GameBuild + "; " + feature + " is unavailable");
        var replication = session.TryGet(ReplicationType!)
            ?? throw new InvalidOperationException(feature + " needs single-player or a game you host");
        if ((bool)IsServer!.Invoke(replication, null)!)
            throw new InvalidOperationException(feature + " must start from the client side; this is unsupported");
        var replay = Replay!.Invoke(replication, null)
            ?? throw new InvalidOperationException("The in-process replication context is unavailable; " + feature + " needs single-player or a game you host");
        return (replication, replay);
    }

    private static void ScheduleCheck(Batch batch, Action<string>? refused)
    {
        var checkable = batch.Jobs.Where(job => job.Client is not null).ToList();
        if (checkable.Count == 0 && refused is null) return;
        var timer = new DispatcherTimer { Interval = CheckDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (batch.Refused is { } reason)
            {
                refused?.Invoke("Rename refused: " + reason + ". No block was renamed");
                return;
            }
            try
            {
                var shown = checkable.Count(job => job.Client!.TryGet<FunctionalBlockComponent>(default)?.DisplayName.RawText == job.Escaped);
                Diag.Info("Rename check: " + shown + " of " + checkable.Count + " block(s) show the new name.");
            }
            catch (Exception error) { Diag.Failed("Rename check", error); }
        };
        timer.Start();
    }

    private sealed class Job
    {
        internal Job(Entity? client, Entity server, string name)
        {
            Client = client;
            Server = server;
            // Same escaping as the vanilla Control Panel (BlockVisualsBlockDetailModelServer.OnPropertyChanged).
            Escaped = TextManager.EscapeInputString(name);
        }

        internal Entity? Client { get; }
        internal Entity Server { get; }
        internal string Escaped { get; }
    }

    /// <summary>Runs on the in-process server: writes the names, if the player owns every block's grid.</summary>
    private sealed class Batch
    {
        private readonly IReadOnlyList<Job> _jobs;
        private volatile string? _refused;
        internal Batch(IReadOnlyList<Job> jobs) => _jobs = jobs;

        internal IReadOnlyList<Job> Jobs => _jobs;
        /// <summary>Why the game's rules refused the batch; set on the server thread before anything changed.</summary>
        internal string? Refused => _refused;

        public void Run<TContext>(TContext context)
        {
            // All or nothing: every block's grid must belong to the player before any name changes.
            // Blocks removed since the selection are skipped here and below.
            foreach (var job in _jobs)
            {
                if (!ServerRules.Exists(job.Server)) continue;
                if (ServerRules.Check(job.Server, ServerRules.Need.Owner) is not { } reason) continue;
                _refused = reason;
                Diag.Info("Server rename refused (" + reason + "): " + ServerRules.NameOf(job.Server) + ".");
                return;
            }
            var renamed = 0;
            foreach (var job in _jobs)
            {
                try
                {
                    if (!ServerRules.Exists(job.Server))
                    {
                        Diag.Info("Server rename skipped: a selected block was removed.");
                        continue;
                    }
                    var block = job.Server.TryGet<FunctionalBlockComponent>(default);
                    if (block is null)
                    {
                        Diag.Info("Server rename skipped: " + ServerRules.NameOf(job.Server) + " is not a functional block.");
                        continue;
                    }
                    block.DisplayName = job.Escaped;
                    renamed++;
                }
                catch (Exception error) { Diag.Failed("Server rename of " + ServerRules.NameOf(job.Server), error); }
            }
            Diag.Info("Server renamed " + renamed + " of " + _jobs.Count + " block(s).");
        }
    }

    /// <summary>Runs on the in-process server: turns Control Panel ids into server entities.</summary>
    private sealed class Lookup
    {
        private readonly IReadOnlyList<PanelBlock> _blocks;
        internal Lookup(IReadOnlyList<PanelBlock> blocks) => _blocks = blocks;

        public void Run<TContext>(TContext context)
        {
            ISecureEntityIds? ids = null;
            try { ids = (SceneSessionComponent!.GetValue(context) as Component)?.GetSession().TryGet<ISecureEntityIds>(); }
            catch (Exception error) { Diag.Failed("Control Panel lookup", error); }
            var missing = 0;
            foreach (var block in _blocks)
            {
                Entity? server = null;
                try { server = ids?.TryGetEntity(block.Id, null, null); }
                catch (Exception error) { Diag.Failed("Control Panel lookup of " + block.Name, error); }
                if (server is null) missing++;
                block.Complete(server);
            }
            if (missing > 0) Diag.Info("Control Panel lookup: " + missing + " of " + _blocks.Count + " block(s) not found on the server.");
        }
    }
}
