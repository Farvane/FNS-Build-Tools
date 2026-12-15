// Copied from the plugin's ClientPlugin/SplitAnalysis.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
// Differs: Enumerable.Range is a loop (no System.Linq in mod scripts; see Seq.cs).
#nullable enable
using System;
using System.Collections.Generic;

namespace Farvane.BuildTools.Mod;

internal enum SplitStatus
{
    /// <summary>Nothing would come loose.</summary>
    Holds,
    /// <summary>One or more pieces would come loose (<see cref="SplitResult.Pieces"/>).</summary>
    Splits,
    /// <summary>The check visited more than its budget and stopped.</summary>
    TooLarge,
}

internal sealed record SplitResult(SplitStatus Status, IReadOnlyList<IReadOnlyList<int>> Pieces, int Visited);

/// <summary>
/// Game-independent structure checks over a block contact graph (block indices; neighbours supplied by the caller).
/// </summary>
internal static class SplitAnalysis
{
    /// <summary>
    /// What comes loose if <paramref name="removed"/> goes. One search starts from each of its neighbours and all
    /// advance in lockstep, merging when they meet. Small loose pieces run out first; once a single search is
    /// still running it is the main body, so only the loose pieces (and as much of the main body) are visited.
    /// </summary>
    public static SplitResult Detached(int removed, IEnumerable<int> neighboursOfRemoved, Func<int, IEnumerable<int>> neighbours, int maxVisits)
    {
        var label = new Dictionary<int, int>();
        var parent = new List<int>();
        var queues = new List<Queue<int>>();
        int Find(int s)
        {
            while (parent[s] != s) s = parent[s] = parent[parent[s]];
            return s;
        }
        List<int> Roots()
        {
            var list = new List<int>();
            for (var s = 0; s < parent.Count; s++)
                if (Find(s) == s) list.Add(s);
            return list;
        }
        foreach (var n in neighboursOfRemoved.Distinct())
        {
            if (n == removed || label.ContainsKey(n)) continue;
            var id = parent.Count;
            parent.Add(id);
            queues.Add(new Queue<int>(new[] { n }));
            label[n] = id;
        }
        if (parent.Count <= 1) return new SplitResult(SplitStatus.Holds, Array.Empty<IReadOnlyList<int>>(), label.Count);

        var visited = 0;
        while (true)
        {
            var roots = Roots();
            var active = roots.Where(s => queues[s].Count > 0).ToList();
            if (roots.Count == 1) return new SplitResult(SplitStatus.Holds, Array.Empty<IReadOnlyList<int>>(), visited);
            if (active.Count <= 1)
            {
                // The one search still running (or, if all ran out, the largest piece) is the main body.
                int main;
                if (active.Count == 1) main = active[0];
                else main = roots.OrderByDescending(r => label.Count(kv => Find(kv.Value) == r)).First();
                var pieces = label.GroupBy(kv => Find(kv.Value)).Where(g => g.Key != main)
                    .Select(g => (IReadOnlyList<int>)g.Select(kv => kv.Key).OrderBy(x => x).ToList())
                    .OrderBy(p => p.Count).ToList();
                return new SplitResult(SplitStatus.Splits, pieces, visited);
            }
            foreach (var s in active)
            {
                var root = Find(s);
                if (root != s || queues[s].Count == 0) continue;
                var at = queues[s].Dequeue();
                if (++visited > maxVisits) return new SplitResult(SplitStatus.TooLarge, Array.Empty<IReadOnlyList<int>>(), visited);
                var current = s;
                foreach (var n in neighbours(at))
                {
                    if (n == removed) continue;
                    if (!label.TryGetValue(n, out var other))
                    {
                        label[n] = current;
                        queues[current].Enqueue(n);
                        continue;
                    }
                    var otherRoot = Find(other);
                    if (otherRoot == current) continue;
                    // Two searches met: one piece. Keep the larger queue's id and carry on under it, so this
                    // block's remaining neighbours are still visited.
                    var (keep, drop) = queues[otherRoot].Count >= queues[current].Count ? (otherRoot, current) : (current, otherRoot);
                    parent[drop] = keep;
                    while (queues[drop].Count > 0) queues[keep].Enqueue(queues[drop].Dequeue());
                    current = keep;
                }
            }
        }
    }

    /// <summary>
    /// Weak points: blocks whose removal splits the graph (articulation points), each with the size of the
    /// smaller side it would cut off (iterative Tarjan over every connected component).
    /// </summary>
    public static List<(int Block, int Holds)> WeakPoints(int count, Func<int, IEnumerable<int>> neighbours)
    {
        var disc = new int[count];
        var low = new int[count];
        var size = new int[count];
        var holds = new int[count];
        var componentOf = new int[count];
        Array.Fill(disc, -1);
        var time = 0;
        var componentSizes = new List<int>();
        var adjacency = new int[count][];
        for (var i = 0; i < count; i++) adjacency[i] = neighbours(i).Distinct().Where(n => n != i).ToArray();
        for (var root = 0; root < count; root++)
        {
            if (disc[root] >= 0) continue;
            var component = componentSizes.Count;
            var members = new List<int>();
            var stack = new Stack<(int Node, int Parent, int Next)>();
            stack.Push((root, -1, 0));
            disc[root] = low[root] = time++;
            size[root] = 1;
            members.Add(root);
            var rootChildren = 0;
            while (stack.Count > 0)
            {
                var (node, par, next) = stack.Pop();
                if (next < adjacency[node].Length)
                {
                    stack.Push((node, par, next + 1));
                    var child = adjacency[node][next];
                    if (child == par) continue;
                    if (disc[child] < 0)
                    {
                        disc[child] = low[child] = time++;
                        size[child] = 1;
                        members.Add(child);
                        if (node == root) rootChildren++;
                        stack.Push((child, node, 0));
                    }
                    else low[node] = Math.Min(low[node], disc[child]);
                    continue;
                }
                if (par < 0) continue;
                low[par] = Math.Min(low[par], low[node]);
                size[par] += size[node];
                if (low[node] >= disc[par]) holds[par] = Math.Max(holds[par], size[node]); // subtree cut off if par goes
            }
            foreach (var m in members) componentOf[m] = component;
            componentSizes.Add(members.Count);
            // The root is a weak point only with two or more DFS children; its pieces are its child subtrees.
            if (rootChildren < 2) holds[root] = 0;
        }
        var result = new List<(int, int)>();
        for (var i = 0; i < count; i++)
        {
            if (holds[i] <= 0) continue;
            var total = componentSizes[componentOf[i]];
            // Report the smaller side: a block holding most of the ship is holding the rest of it from the other end.
            var smaller = Math.Min(holds[i], total - 1 - holds[i]);
            if (smaller > 0) result.Add((i, smaller));
        }
        return result.OrderByDescending(r => r.Item2).ThenBy(r => r.Item1).ToList();
    }
}
