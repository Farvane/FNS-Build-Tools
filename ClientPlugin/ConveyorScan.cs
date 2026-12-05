using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>The conveyor blocks, ports and port verdicts of one grid, with networks numbered across the group.</summary>
internal sealed class ConveyorGrid
{
    public ConveyorGrid(CubeGridComponent grid) => Grid = grid;
    public CubeGridComponent Grid { get; }
    public List<CubeBlockComponent> Blocks { get; } = new();
    public List<BlockRenderComponent?> Renders { get; } = new();
    public List<ConveyorBlock> Info { get; } = new();
    public List<ConveyorPort> Ports { get; } = new();
    public PortVerdict[] Verdicts { get; set; } = Array.Empty<PortVerdict>();
    public int[] Partners { get; set; } = Array.Empty<int>();
    public Dictionary<CubeBlockComponent, int> Index { get; } = new(ReferenceEqualityComparer.Instance);
}

/// <summary>
/// Reads conveyors from the client's own conveyor systems (SE2 4.0.0.3169: the client builds the same graph as
/// the server in single-player). Groups linked across grids (ConveyorGroupConnections: through pistons, rotors,
/// hinges and connectors) share one network id. Ports come from each block model's pipeable dummies.
/// </summary>
internal static class ConveyorScan
{
    private static readonly AccessTools.FieldRef<ConveyorSystemComponent, List<ConveyorGroup>> Groups =
        Reflect.FieldRef<ConveyorSystemComponent, List<ConveyorGroup>>("_groups");

    public static List<ConveyorGrid> Scan(IReadOnlyList<CubeGridComponent> grids)
    {
        var networkOf = Networks(grids);
        var isolatedId = -1;
        var result = new List<ConveyorGrid>();
        foreach (var grid in grids)
        {
            var scan = new ConveyorGrid(grid);
            result.Add(scan);
            var pipeable = grid.Entity.TryGet<ConveyorSystemComponent>(default)?.Configuration.PipeableDummies;
            if (pipeable is null) continue;
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block is null) continue;
                var entity = block.Entity;
                if (entity.TryGet<ConveyorComponent>(default) is not { } conveyor) continue;
                var box = block.AABB;
                var network = networkOf.TryGetValue(entity.DEntity, out var n) ? n : isolatedId--; // in no group: its own network
                var index = scan.Blocks.Count;
                var placement = entity.Data.Get<RelativeTransform>();
                var portCount = 0;
                foreach (var dummy in conveyor.Model.Definition.Dummies)
                {
                    if (!pipeable.Contains(dummy.Type)) continue;
                    var p = RelativeTransform.Transform(dummy.Transform.Transform.Position, placement);
                    scan.Ports.Add(new ConveyorPort(index, p.X, p.Y, p.Z));
                    portCount++;
                }
                scan.Blocks.Add(block);
                scan.Renders.Add(entity.TryGet<BlockRenderComponent>(default));
                scan.Info.Add(new ConveyorBlock(network, block.BuildProgress >= 1f,
                    entity.TryGet<MechanicalConveyorComponent>(default) is not null,
                    portCount == 2 && IsTransport(block, conveyor),
                    box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z));
                scan.Index[block] = index;
            }
            var storage = grid.CubeBlockStorage;
            scan.Verdicts = ConveyorAnalysis.Classify(scan.Info, scan.Ports, (x, y, z) =>
            {
                var occupant = storage.TryGetCubeBlock(new Vector3I(x, y, z));
                if (occupant is null) return ConveyorAnalysis.Empty;
                return scan.Index.TryGetValue(occupant, out var i) ? i : ConveyorAnalysis.OtherBlock;
            }, out var partners);
            scan.Partners = partners;
        }
        return result;
    }

    /// <summary>
    /// Pure transport (tube, junction, sorter): no inventory, and either a stock "Conveyor*" block or not a
    /// functional block. Tanks, thrusters and generators have conveyor ports but are endpoints. Only two-port
    /// transport blocks (tubes) report open ends (Quick Start Survival: 46 → 20 on a damaged ship, 0-4 elsewhere).
    /// </summary>
    private static bool IsTransport(CubeBlockComponent block, ConveyorComponent conveyor)
    {
        // Inventories show up as inventory tags on the block's conveyor subgraph nodes (TryGet<InventoryComponent>
        // with the default tag trips an engine assertion: inventories are tagged).
        if (conveyor.ConveyorSubgraph is { } subgraph)
            foreach (var node in subgraph.Nodes)
                if (node.InventoryTags.Count > 0) return false;
        return block is not FunctionalBlockComponent || BlockCatalog.NameOf(block).StartsWith("Conveyor", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Network id per block entity: each grid's conveyor groups, merged where the game links groups across grids.</summary>
    private static Dictionary<object, int> Networks(IReadOnlyList<CubeGridComponent> grids)
    {
        var parent = new Dictionary<ConveyorGroup, ConveyorGroup>(ReferenceEqualityComparer.Instance);
        ConveyorGroup Find(ConveyorGroup g)
        {
            while (!ReferenceEquals(parent[g], g)) g = parent[g] = parent[parent[g]];
            return g;
        }
        void Union(ConveyorGroup a, ConveyorGroup b)
        {
            if (!parent.ContainsKey(a) || !parent.ContainsKey(b)) return;
            var (ra, rb) = (Find(a), Find(b));
            if (!ReferenceEquals(ra, rb)) parent[ra] = rb;
        }
        var systems = new List<ConveyorSystemComponent>();
        foreach (var grid in grids)
        {
            if (grid.Entity.TryGet<ConveyorSystemComponent>(default) is not { } system) continue;
            systems.Add(system);
            foreach (var group in Groups(system) ?? new List<ConveyorGroup>()) parent[group] = group;
        }
        foreach (var system in systems)
        {
            try
            {
                foreach (var cluster in system.ConveyorGroupConnections.Groups)
                    for (var i = 1; i < cluster.Count; i++) Union(cluster[0].Group, cluster[i].Group);
            }
            catch (Exception error)
            {
                // Without cross-grid links each grid's networks are shown separately.
                Diag.Info("Conveyors: cross-grid links unavailable (" + error.GetType().Name + ")");
            }
        }
        var ids = new Dictionary<ConveyorGroup, int>(ReferenceEqualityComparer.Instance);
        var networkOf = new Dictionary<object, int>();
        foreach (var group in parent.Keys)
        {
            var root = Find(group);
            if (!ids.TryGetValue(root, out var id)) ids[root] = id = ids.Count;
            foreach (var member in group.Blocks) networkOf[member] = id;
        }
        return networkOf;
    }
}
