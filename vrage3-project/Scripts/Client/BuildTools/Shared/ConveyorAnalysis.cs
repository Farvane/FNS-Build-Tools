// Copied from the plugin's ClientPlugin/ConveyorAnalysis.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
// Differs: verdicts are a List (arrays of mod structs are banned in mod scripts).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Farvane.BuildTools.Mod;

/// <summary>What a conveyor port's surroundings say about it.</summary>
internal enum PortState
{
    /// <summary>Touches a port of another block on the same network.</summary>
    Linked,
    /// <summary>Touches a port of another block, but the game put them on different networks.</summary>
    NotLinked,
    /// <summary>Touches a port of a block that is not fully built, so the game has not linked it yet.</summary>
    UnderConstruction,
    /// <summary>Free, and the block it faces has its own free port close by: probably rotated or offset.</summary>
    NearMiss,
    /// <summary>Free port of a tube (a two-port transport block) facing empty space: a dead end.</summary>
    OpenEnd,
    /// <summary>Free port with nothing to say (a spare cargo port, a port against armour).</summary>
    Free,
}

/// <summary>A conveyor block: its network (the game's conveyor group) and cell box (max-inclusive).</summary>
internal readonly record struct ConveyorBlock(int Network, bool Built, bool Mechanical, bool Transport,
    int MinX, int MinY, int MinZ, int MaxX, int MaxY, int MaxZ);

/// <summary>A pipeable dummy (port) in grid-local metres, owned by <see cref="Block"/>.</summary>
internal readonly record struct ConveyorPort(int Block, float X, float Y, float Z);

internal readonly record struct PortVerdict(int Port, PortState State, int CellX, int CellY, int CellZ);

/// <summary>
/// Game-independent conveyor checks for the conveyor view (verified against SE2 4.0.0.3169's own
/// conveyor graph on Quick Start Survival, 2026-12-04):
/// - two ports of different blocks within <see cref="PairTolerance"/> are a pair (real pairs sit ≤ 0.05 m apart);
///   a pair on one network is linked, a pair on two networks is not (unless a block is mechanical, such as
///   a piston head, whose links cross into another conveyor system, or is still being built);
/// - a free port's outward cell is the one past the nearest face of its block's cell box (ports sit up to
///   ~0.15 m inside the face);
/// - a near miss needs the faced block to have its own free port within <see cref="NearMissRange"/>: a tube
///   merely running past a port is normal.
/// </summary>
internal static class ConveyorAnalysis
{
    internal const float CellSize = 0.25f;
    internal const float PairTolerance = 0.1f;
    internal const float NearMissRange = 0.5f;

    /// <summary>Occupant of a cell: a conveyor block index, <see cref="Empty"/> or <see cref="OtherBlock"/>.</summary>
    internal const int Empty = -1;
    internal const int OtherBlock = -2;

    public static List<PortVerdict> Classify(IReadOnlyList<ConveyorBlock> blocks, IReadOnlyList<ConveyorPort> ports,
        Func<int, int, int, int> occupant) => Classify(blocks, ports, occupant, out _);

    /// <summary>As <see cref="Classify(IReadOnlyList{ConveyorBlock}, IReadOnlyList{ConveyorPort}, Func{int, int, int, int})"/>;
    /// <paramref name="partners"/> holds each port's paired port index, or -1.</summary>
    public static List<PortVerdict> Classify(IReadOnlyList<ConveyorBlock> blocks, IReadOnlyList<ConveyorPort> ports,
        Func<int, int, int, int> occupant, out int[] partners)
    {
        var buckets = new Dictionary<(int, int, int), List<int>>();
        for (var i = 0; i < ports.Count; i++)
        {
            var key = Bucket(ports[i]);
            if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<int>();
            list.Add(i);
        }

        var partner = new int[ports.Count];
        for (var i = 0; i < ports.Count; i++) partner[i] = Nearest(i, ports, buckets, PairTolerance, _ => true);
        partners = partner;

        var verdicts = new List<PortVerdict>(ports.Count);
        for (var i = 0; i < ports.Count; i++)
        {
            var port = ports[i];
            var own = blocks[port.Block];
            var j = partner[i];
            if (j >= 0)
            {
                var other = blocks[ports[j].Block];
                var state = own.Network == other.Network || own.Mechanical || other.Mechanical
                    ? PortState.Linked
                    : !own.Built || !other.Built ? PortState.UnderConstruction : PortState.NotLinked;
                var cell = CellOf(port.X, port.Y, port.Z);
                verdicts.Add(new PortVerdict(i, state, cell.X, cell.Y, cell.Z));
                continue;
            }

            var (cx, cy, cz) = OutwardCell(own, port);
            var occ = occupant(cx, cy, cz);
            var verdict = PortState.Free;
            if (occ >= 0 && occ != port.Block &&
                Nearest(i, ports, buckets, NearMissRange, k => ports[k].Block == occ && partner[k] < 0) >= 0)
                verdict = PortState.NearMiss;
            else if (occ == Empty && own.Transport)
                verdict = PortState.OpenEnd;
            verdicts.Add(new PortVerdict(i, verdict, cx, cy, cz));
        }
        return verdicts;
    }

    /// <summary>The cell just past the face of the block's box nearest to the port.</summary>
    public static (int X, int Y, int Z) OutwardCell(ConveyorBlock block, ConveyorPort port)
    {
        float[] lo = { block.MinX * CellSize, block.MinY * CellSize, block.MinZ * CellSize };
        float[] hi = { (block.MaxX + 1) * CellSize, (block.MaxY + 1) * CellSize, (block.MaxZ + 1) * CellSize };
        float[] p = { port.X, port.Y, port.Z };
        int axis = 0, side = -1;
        var best = float.MaxValue;
        for (var a = 0; a < 3; a++)
        {
            var toLow = Math.Abs(p[a] - lo[a]);
            var toHigh = Math.Abs(hi[a] - p[a]);
            if (toLow < best) (best, axis, side) = (toLow, a, -1);
            if (toHigh < best) (best, axis, side) = (toHigh, a, 1);
        }
        p[axis] = side > 0 ? hi[axis] + CellSize / 2 : lo[axis] - CellSize / 2;
        var cell = CellOf(p[0], p[1], p[2]);
        return (cell.X, cell.Y, cell.Z);
    }

    /// <summary>
    /// Block-to-block links: two blocks whose ports pair and that the game put on one network (or through a
    /// mechanical block). Each link once, lower index first.
    /// </summary>
    public static List<(int A, int B)> Links(IReadOnlyList<ConveyorBlock> blocks, IReadOnlyList<ConveyorPort> ports,
        IReadOnlyList<PortVerdict> verdicts, IReadOnlyList<int> partners)
    {
        var links = new HashSet<(int, int)>();
        for (var i = 0; i < ports.Count; i++)
        {
            if (partners[i] < 0 || verdicts[i].State != PortState.Linked) continue;
            var a = ports[i].Block;
            var b = ports[partners[i]].Block;
            if (a != b) links.Add(a < b ? (a, b) : (b, a));
        }
        return links.ToList();
    }

    /// <summary>Shortest chain of blocks from <paramref name="from"/> to <paramref name="to"/> over
    /// <paramref name="links"/>, both ends included; null when they are not connected.</summary>
    public static List<int>? Route(int blockCount, IEnumerable<(int A, int B)> links, int from, int to)
    {
        if (from == to) return new List<int> { from };
        var next = new List<int>[blockCount];
        foreach (var (a, b) in links)
        {
            (next[a] ??= new List<int>()).Add(b);
            (next[b] ??= new List<int>()).Add(a);
        }
        var previous = new int[blockCount];
        Array.Fill(previous, -1);
        previous[from] = from;
        var queue = new Queue<int>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            if (next[at] is null) continue;
            foreach (var n in next[at])
            {
                if (previous[n] >= 0) continue;
                previous[n] = at;
                if (n == to)
                {
                    var path = new List<int> { to };
                    for (var k = at; k != from; k = previous[k]) path.Add(k);
                    path.Add(from);
                    path.Reverse();
                    return path;
                }
                queue.Enqueue(n);
            }
        }
        return null;
    }

    public static (int X, int Y, int Z) CellOf(float x, float y, float z) =>
        ((int)Math.Floor(x / CellSize), (int)Math.Floor(y / CellSize), (int)Math.Floor(z / CellSize));

    /// <summary>
    /// Display order of networks: largest first. Index 0 is the main network; networks with one block are
    /// isolated (rank -1). Returns rank per network id.
    /// </summary>
    public static Dictionary<int, int> RankNetworks(IReadOnlyList<ConveyorBlock> blocks)
    {
        var sizes = blocks.GroupBy(b => b.Network).Select(g => (Network: g.Key, Size: g.Count()))
            .OrderByDescending(n => n.Size).ThenBy(n => n.Network).ToList();
        var ranks = new Dictionary<int, int>();
        var rank = 0;
        foreach (var (network, size) in sizes) ranks[network] = size == 1 && sizes.Count > 1 ? -1 : rank++;
        return ranks;
    }

    public static string Summarize(IReadOnlyList<ConveyorBlock> blocks, IReadOnlyList<PortVerdict> verdicts)
    {
        if (blocks.Count == 0) return "No conveyor blocks on this grid";
        var sizes = blocks.GroupBy(b => b.Network).Select(g => g.Count()).OrderByDescending(s => s).ToList();
        var networks = sizes.Where(s => s > 1 || sizes.Count == 1).ToList();
        var isolated = sizes.Count(s => s == 1 && sizes.Count > 1);
        int Count(PortState state) => verdicts.Count(v => v.State == state);
        // Each touching pair is seen from both ports; report pairs.
        var notLinked = Count(PortState.NotLinked) / 2;
        var building = Count(PortState.UnderConstruction) / 2;
        var text = networks.Count switch
        {
            0 => "No connected network",
            1 => string.Format(CultureInfo.InvariantCulture, "One network of {0} blocks", networks[0]),
            _ => string.Format(CultureInfo.InvariantCulture, "{0} networks: main {1} blocks, others {2}",
                networks.Count, networks[0], string.Join(", ", networks.Skip(1))),
        };
        var issues = new List<string>();
        if (isolated > 0) issues.Add(isolated + " isolated block" + (isolated == 1 ? "" : "s"));
        if (notLinked > 0) issues.Add(notLinked + " touching but not linked");
        if (building > 0) issues.Add(building + " waiting for construction");
        var near = Count(PortState.NearMiss);
        if (near > 0) issues.Add(near + " near miss" + (near == 1 ? "" : "es"));
        var open = Count(PortState.OpenEnd);
        if (open > 0) issues.Add(open + " open end" + (open == 1 ? "" : "s"));
        return issues.Count == 0 ? text + "; every port checks out" : text + "; " + string.Join(", ", issues);
    }

    private static (int, int, int) Bucket(ConveyorPort p) =>
        ((int)Math.Floor(p.X / NearMissRange), (int)Math.Floor(p.Y / NearMissRange), (int)Math.Floor(p.Z / NearMissRange));

    /// <summary>Closest port of another block within <paramref name="range"/> that passes <paramref name="accept"/>; -1 if none.</summary>
    private static int Nearest(int i, IReadOnlyList<ConveyorPort> ports, Dictionary<(int, int, int), List<int>> buckets,
        float range, Func<int, bool> accept)
    {
        var p = ports[i];
        var (bx, by, bz) = Bucket(p);
        var best = -1;
        var bestD2 = range * range;
        for (var x = bx - 1; x <= bx + 1; x++)
        for (var y = by - 1; y <= by + 1; y++)
        for (var z = bz - 1; z <= bz + 1; z++)
        {
            if (!buckets.TryGetValue((x, y, z), out var list)) continue;
            foreach (var k in list)
            {
                if (ports[k].Block == p.Block || !accept(k)) continue;
                var dx = ports[k].X - p.X;
                var dy = ports[k].Y - p.Y;
                var dz = ports[k].Z - p.Z;
                var d2 = dx * dx + dy * dy + dz * dz;
                if (d2 < bestD2) (bestD2, best) = (d2, k);
            }
        }
        return best;
    }
}
