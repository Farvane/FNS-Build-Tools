// FNS Build Tools (vanilla mod): conveyor view and conveyor trace. Ports of the plugin's ConveyorScan.cs,
// ConveyorOverlay.cs and TraceOverlay.cs; the checks themselves are Shared/ConveyorAnalysis.cs.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>The conveyor blocks, ports and port verdicts of one grid, with networks numbered across the group.</summary>
internal sealed class ConveyorGrid
{
    public ConveyorGrid(GridRef grid) => Grid = grid;

    public GridRef Grid { get; }

    public List<object> Blocks { get; } = new List<object>();

    public List<ConveyorBlock> Info { get; } = new List<ConveyorBlock>();

    public List<ConveyorPort> Ports { get; } = new List<ConveyorPort>();

    public List<PortVerdict> Verdicts { get; set; } = new List<PortVerdict>();

    public int[] Partners { get; set; } = Array.Empty<int>();

    public Dictionary<object, int> Index { get; } = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
}

/// <summary>
/// Reads conveyors from the client's own conveyor systems. Groups linked across grids (through pistons, rotors, hinges and
/// connectors) share one network id. Ports come from each block model's pipeable dummies.
/// </summary>
internal static class ConveyorScan
{
    private const string Blocks = "Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors.";

    private static Type SystemType => Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors.ConveyorSystemComponent", BtGame.Sim);

    public static List<ConveyorGrid> Scan(List<GridRef> grids)
    {
        Type conveyorType = Rf.TypeOf(Blocks + "ConveyorComponent", BtGame.Sim);
        Type mechanicalType = Rf.TypeOf(Blocks + "MechanicalConveyorComponent", BtGame.Sim);
        Dictionary<object, int> networkOf = Networks(grids);
        var portsOf = new Dictionary<object, List<Vector3>>(ReferenceEqualityComparer.Instance);
        int isolated = -1;
        var result = new List<ConveyorGrid>();
        foreach (GridRef grid in grids)
        {
            var scan = new ConveyorGrid(grid);
            result.Add(scan);
            object? system = Rf.Component(grid.Entity, SystemType);
            if (system == null || Rf.Get(Rf.Get(system, "Configuration")!, "PipeableDummies") is not IEnumerable pipeableTypes)
                continue;

            var pipeable = new HashSet<object>();
            foreach (object? type in pipeableTypes)
                if (type != null)
                    pipeable.Add(type);

            foreach (object block in grid.Blocks())
            {
                Entity entity = BlockInfo.EntityOf(block);
                if (Rf.Component(entity, conveyorType) is not { } conveyor)
                    continue;

                int network = networkOf.TryGetValue(entity.DEntity, out int n) ? n : isolated--; // in no group: its own network
                int index = scan.Blocks.Count;
                RelativeTransform placement = entity.Data.Get<RelativeTransform>();
                List<Vector3> ports = Ports(conveyor, pipeable, portsOf);
                foreach (Vector3 port in ports)
                {
                    Vector3 p = RelativeTransform.Transform(port, placement);
                    scan.Ports.Add(new ConveyorPort(index, p.X, p.Y, p.Z));
                }

                CellBox box = BlockInfo.Box(block);
                scan.Blocks.Add(block);
                scan.Info.Add(new ConveyorBlock(network, BlockInfo.Float(block, "BuildProgress") >= 1f, Rf.Component(entity, mechanicalType) != null,
                    ports.Count == 2 && IsTransport(block, conveyor), box.MinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, box.MaxZ));
                scan.Index[block] = index;
            }

            Func<Vector3I, object?> at = grid.BlockAtTest();
            scan.Verdicts = ConveyorAnalysis.Classify(scan.Info, scan.Ports, (x, y, z) =>
            {
                object? occupant = at(new Vector3I(x, y, z));
                if (occupant == null)
                    return ConveyorAnalysis.Empty;

                return scan.Index.TryGetValue(occupant, out int i) ? i : ConveyorAnalysis.OtherBlock;
            }, out int[] partners);
            scan.Partners = partners;
        }

        return result;
    }

    /// <summary>A block model's ports (block-local), read once per model definition.</summary>
    private static List<Vector3> Ports(object conveyor, HashSet<object> pipeable, Dictionary<object, List<Vector3>> known)
    {
        object model = Rf.Get(Rf.Get(conveyor, "Model")!, "Definition") ?? throw new InvalidOperationException("Conveyor model unavailable");
        if (known.TryGetValue(model, out List<Vector3>? ports))
            return ports;

        ports = new List<Vector3>();
        if (Rf.Get(model, "Dummies") is IEnumerable dummies)
        {
            foreach (object? dummy in dummies)
            {
                if (dummy == null || Rf.Get(dummy, "Type") is not { } type || !pipeable.Contains(type))
                    continue;

                object transform = Rf.Get(Rf.Get(dummy, "Transform")!, "Transform")!;
                if (Rf.Get(transform, "Position") is Vector3 position)
                    ports.Add(position);
            }
        }

        known[model] = ports;
        return ports;
    }

    /// <summary>
    /// Pure transport (tube, junction, sorter): no inventory, and either a stock "Conveyor*" block or not a functional
    /// block. Tanks, thrusters and generators have conveyor ports but are endpoints.
    /// </summary>
    private static bool IsTransport(object block, object conveyor)
    {
        if (Rf.TryGetValue(Rf.TryGetValue(conveyor, "ConveyorSubgraph"), "Nodes") is IEnumerable nodes)
            foreach (object? node in nodes)
                if (Rf.Num(Rf.TryGetValue(Rf.TryGetValue(node, "InventoryTags"), "Count")) > 0)
                    return false;

        return !BlockInfo.IsFunctional(block) || BlockInfo.NameOf(block).StartsWith("Conveyor", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Network id per block entity (DEntity): each grid's conveyor groups, merged across grids where the game links them.</summary>
    private static Dictionary<object, int> Networks(List<GridRef> grids)
    {
        var parent = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        var systems = new List<object>();
        foreach (GridRef grid in grids)
        {
            object? system = Rf.Component(grid.Entity, SystemType);
            if (system == null)
                continue;

            systems.Add(system);
            if (Rf.TryGetValue(system, "_groups") is IEnumerable groups)
                foreach (object? g in groups)
                    if (g != null)
                        parent[g] = g;
        }

        object Find(object g)
        {
            while (!ReferenceEquals(parent[g], g))
                g = parent[g] = parent[parent[g]];

            return g;
        }

        foreach (object system in systems)
        {
            try
            {
                if (Rf.TryGetValue(Rf.TryGetValue(system, "ConveyorGroupConnections"), "Groups") is not IEnumerable clusters)
                    continue;

                foreach (object? cluster in clusters)
                {
                    object? first = null;
                    if (cluster is not IEnumerable members)
                        continue;

                    foreach (object? member in members)
                    {
                        object? group = Rf.TryGetValue(member, "Group");
                        if (group == null || !parent.ContainsKey(group))
                            continue;

                        if (first == null)
                        {
                            first = group;
                            continue;
                        }

                        object ra = Find(first), rb = Find(group);
                        if (!ReferenceEquals(ra, rb))
                            parent[ra] = rb;
                    }
                }
            }
            catch (Exception error)
            {
                BtLog.Info("Conveyors: cross-grid links unavailable (" + error.GetType().Name + "); each grid's networks are shown separately");
            }
        }

        var ids = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var networkOf = new Dictionary<object, int>();
        foreach (object group in new List<object>(parent.Keys))
        {
            object root = Find(group);
            if (!ids.TryGetValue(root, out int id))
                ids[root] = id = ids.Count;

            if (Rf.TryGetValue(group, "Blocks") is IEnumerable members)
                foreach (object? member in members)
                    if (member != null)
                        networkOf[member] = id;
        }

        return networkOf;
    }
}

/// <summary>
/// Conveyor view: everything but conveyor blocks is a ghost, each network has its own highlight colour (largest first),
/// isolated blocks pulse red, and port problems are outlined: red = touching but not linked, yellow = waiting for
/// construction, orange = near miss, grey = tube open end.
/// </summary>
internal sealed class ConveyorOverlay : Overlay
{
    public ConveyorOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Conveyor view";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Network(0), "Each color is one network, blue is the largest"),
        (Palette.Red, "Connected to nothing, or ports that touch but do not link"),
        (Palette.Yellow, "Links once it is finished"),
        (Palette.Orange, "Ports almost line up"),
        (Palette.Grey, "Open tube end"),
    };

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        List<ConveyorGrid> scans = ConveyorScan.Scan(grids);
        var conveyors = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var info = new List<ConveyorBlock>();
        var verdicts = new List<PortVerdict>();
        foreach (ConveyorGrid scan in scans)
        {
            conveyors.UnionWith(scan.Blocks);
            info.AddRange(scan.Info);
            verdicts.AddRange(scan.Verdicts);
        }

        OverlayFrame frame = OverlayFrame.Ghosting(conveyors.Contains);
        Dictionary<int, int> ranks = ConveyorAnalysis.RankNetworks(info);
        foreach (ConveyorGrid scan in scans)
        {
            for (int i = 0; i < scan.Blocks.Count; i++)
            {
                int rank = ranks[scan.Info[i].Network];
                frame.Highlights.Add((scan.Blocks[i], rank < 0 ? Palette.Red : Palette.Network(rank), rank < 0));
            }

            var marked = new HashSet<(int, int, int, PortState)>();
            foreach (PortVerdict v in scan.Verdicts)
            {
                ColorSRGB color;
                switch (v.State)
                {
                    case PortState.NotLinked: color = Palette.Red; break;
                    case PortState.UnderConstruction: color = Palette.Yellow; break;
                    case PortState.NearMiss: color = Palette.Orange; break;
                    case PortState.OpenEnd: color = Palette.Grey; break;
                    default: continue;
                }

                if (marked.Add((v.CellX, v.CellY, v.CellZ, v.State)))
                    frame.Boxes.Add((scan.Grid, new CellBox(v.CellX, v.CellY, v.CellZ, v.CellX, v.CellY, v.CellZ), color, 3f));
            }
        }

        // Touching pairs are seen from both ports; near misses once. Open ends are normal (unused ports). Isolated blocks
        // (linked to nothing while there are other networks) count too.
        int isolated = 0;
        foreach (int rank in ranks.Values)
            if (rank < 0)
                isolated++;

        frame.Issues = verdicts.Count(v => v.State == PortState.NotLinked || v.State == PortState.UnderConstruction) / 2
            + verdicts.Count(v => v.State == PortState.NearMiss) + isolated;
        frame.Summary = ConveyorAnalysis.Summarize(info, verdicts) +
            (grids.Count > 1 ? " (" + grids.Count + " grids: the target and its subgrids or docked ships)" : string.Empty);
        return frame;
    }
}

/// <summary>
/// Conveyor trace between two marked blocks: the shortest chain of blocks whose ports link is highlighted and everything
/// else ghosts. Without a route it says why: different networks (both shown), or one network through a connector, piston or rotor.
/// </summary>
internal sealed class TraceOverlay : Overlay
{
    private readonly object _a;
    private readonly object _b;

    public TraceOverlay(GridRef root, object a, object b)
        : base(root)
    {
        _a = a;
        _b = b;
    }

    public override string Name => "Conveyor trace";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Green, "Start (A)"),
        (Palette.Magenta, "End (B)"),
        (Palette.Yellow, "The route between them"),
    };

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        if (Rf.TryGetValue(_a, "IsDestroyed") is true || Rf.TryGetValue(_b, "IsDestroyed") is true)
            throw new InvalidOperationException("A marked block is gone");

        List<ConveyorGrid> scans = ConveyorScan.Scan(grids);
        var keep = new HashSet<object>(ReferenceEqualityComparer.Instance) { _a, _b };
        OverlayFrame frame = OverlayFrame.Ghosting(keep.Contains);
        (ConveyorGrid? scanA, int ia) = Locate(scans, _a);
        (ConveyorGrid? scanB, int ib) = Locate(scans, _b);
        Label(frame, scanA?.Grid ?? Root, _a, "A", Palette.Green);
        Label(frame, scanB?.Grid ?? Root, _b, "B", Palette.Magenta);
        if (scanA == null || scanB == null)
        {
            frame.Summary = (scanA == null ? "A (" + BlockInfo.TypeName(_a) + ")" : "B (" + BlockInfo.TypeName(_b) + ")") + " has no conveyor ports";
            return frame;
        }

        int netA = scanA.Info[ia].Network, netB = scanB.Info[ib].Network;
        if (ReferenceEquals(scanA, scanB))
        {
            List<(int A, int B)> links = ConveyorAnalysis.Links(scanA.Info, scanA.Ports, scanA.Verdicts, scanA.Partners);
            if (ConveyorAnalysis.Route(scanA.Blocks.Count, links, ia, ib) is { } route)
            {
                var via = new List<string>();
                for (int i = 0; i < route.Count; i++)
                {
                    object block = scanA.Blocks[route[i]];
                    keep.Add(block);
                    frame.Highlights.Add((block, Palette.Yellow, false));
                    if (i > 0 && i < route.Count - 1)
                        via.Add(BlockInfo.TypeName(block));
                }

                frame.Summary = "route of " + route.Count + " blocks from A to B" + (via.Count > 0 ? " via " + BlockFilter.Types(via) : string.Empty);
                return frame;
            }
        }

        // No drawable route: show both networks.
        int countA = ShowNetwork(frame, scans, netA, Palette.Network(0), keep);
        int countB = netB == netA ? countA : ShowNetwork(frame, scans, netB, Palette.Network(1), keep);
        frame.Summary = netA == netB
            ? "A and B are on one network, linked through a connector, piston or rotor; the route is not drawn across grids"
            : "not connected: A's network (" + countA + " blocks, blue) and B's network (" + countB + " blocks, orange) do not meet";
        return frame;
    }

    private static (ConveyorGrid? Scan, int Index) Locate(List<ConveyorGrid> scans, object block)
    {
        foreach (ConveyorGrid scan in scans)
            if (scan.Index.TryGetValue(block, out int i))
                return (scan, i);

        return (null, -1);
    }

    private static int ShowNetwork(OverlayFrame frame, List<ConveyorGrid> scans, int network, ColorSRGB color, HashSet<object> keep)
    {
        int count = 0;
        foreach (ConveyorGrid scan in scans)
        {
            for (int i = 0; i < scan.Blocks.Count; i++)
            {
                if (scan.Info[i].Network != network)
                    continue;

                count++;
                keep.Add(scan.Blocks[i]);
                frame.Highlights.Add((scan.Blocks[i], color, false));
            }
        }

        return count;
    }

    private static void Label(OverlayFrame frame, GridRef grid, object block, string text, ColorSRGB color)
    {
        CellBox box = BlockInfo.Box(block);
        frame.Boxes.Add((grid, box, color, 3f));
        frame.Label(grid, box, text + ": " + BlockInfo.TypeName(block), color);
    }
}
