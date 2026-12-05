using Farvane.BuildTools;
using Xunit;

public class SplitAnalysisTests
{
    private static Func<int, IEnumerable<int>> Graph(params (int, int)[] edges)
    {
        var map = new Dictionary<int, List<int>>();
        foreach (var (a, b) in edges)
        {
            (map.TryGetValue(a, out var la) ? la : map[a] = new()).Add(b);
            (map.TryGetValue(b, out var lb) ? lb : map[b] = new()).Add(a);
        }
        return n => map.TryGetValue(n, out var l) ? l : Enumerable.Empty<int>();
    }

    // Main body 0-1-2-3-4-5 in a ring, 2 holds a tail 6-7-8.
    private static readonly Func<int, IEnumerable<int>> Ship = Graph((0, 1), (1, 2), (2, 3), (3, 4), (4, 5), (5, 0), (2, 6), (6, 7), (7, 8));

    [Fact]
    public void RemovingTheTailAnchorDetachesTheTail()
    {
        var r = SplitAnalysis.Detached(2, Ship(2), Ship, 1000);
        Assert.Equal(SplitStatus.Splits, r.Status);
        var piece = Assert.Single(r.Pieces);
        Assert.Equal(new[] { 6, 7, 8 }, piece);
    }

    [Fact]
    public void RemovingARingBlockHolds()
    {
        var r = SplitAnalysis.Detached(4, Ship(4), Ship, 1000);
        Assert.Equal(SplitStatus.Holds, r.Status);
    }

    [Fact]
    public void RemovingAMidTailBlockDetachesItsEnd()
    {
        var r = SplitAnalysis.Detached(7, Ship(7), Ship, 1000);
        Assert.Equal(new[] { 8 }, Assert.Single(r.Pieces));
    }

    [Fact]
    public void LeafBlockHolds() => Assert.Equal(SplitStatus.Holds, SplitAnalysis.Detached(8, Ship(8), Ship, 1000).Status);

    [Fact]
    public void BudgetStopsTheSearch()
    {
        // A long chain cut in the middle: both halves large.
        var edges = Enumerable.Range(0, 2000).Select(i => (i, i + 1)).ToArray();
        var g = Graph(edges);
        Assert.Equal(SplitStatus.TooLarge, SplitAnalysis.Detached(1000, g(1000), g, 100).Status);
    }

    [Fact]
    public void WeakPointsListWhatTheyHold()
    {
        var weak = SplitAnalysis.WeakPoints(9, Ship);
        Assert.Contains((2, 3), weak);   // holds the 6-7-8 tail
        Assert.Contains((6, 2), weak);   // holds 7-8
        Assert.Contains((7, 1), weak);   // holds 8
        Assert.DoesNotContain(weak, w => w.Block is 0 or 1 or 3 or 4 or 5 or 8);
        Assert.Equal(2, weak[0].Block);  // largest first
    }

    [Fact]
    public void WeakPointsReportTheSmallerSide()
    {
        // 0-1-2-3-4: removing 1 cuts off {0} (1 block), not {2,3,4}.
        var chain = Graph((0, 1), (1, 2), (2, 3), (3, 4));
        var weak = SplitAnalysis.WeakPoints(5, chain);
        Assert.Contains((1, 1), weak);
        Assert.Contains((2, 2), weak);
        Assert.Contains((3, 1), weak);
    }
}

public class SplitMergeTests
{
    [Fact]
    public void MergedSearchStillVisitsTheRestOfTheBlock()
    {
        // Removed block 0 touches 1, 2 and 9. 1 and 2 meet at 3; 3 also leads to a tail 4-5 reachable only through it.
        // 9 is the big main body. The tail must come loose together with 1, 2, 3.
        var edges = new List<(int, int)> { (0, 1), (0, 2), (0, 9), (1, 3), (2, 3), (3, 4), (4, 5) };
        for (var i = 9; i < 60; i++) edges.Add((i, i + 1));
        edges.Add((60, 9));
        var map = new Dictionary<int, List<int>>();
        foreach (var (a, b) in edges)
        {
            (map.TryGetValue(a, out var la) ? la : map[a] = new()).Add(b);
            (map.TryGetValue(b, out var lb) ? lb : map[b] = new()).Add(a);
        }
        IEnumerable<int> N(int n) => map.TryGetValue(n, out var l) ? l : Enumerable.Empty<int>();
        var r = SplitAnalysis.Detached(0, N(0), N, 10000);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, Assert.Single(r.Pieces));
    }
}
