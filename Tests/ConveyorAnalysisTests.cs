using Farvane.BuildTools;
using Xunit;

public class ConveyorAnalysisTests
{
    // Two 1 m cubes side by side on X: A in cells 0..3, B in cells 4..7 (y, z 0..3).
    private static ConveyorBlock Cube(int network, int x0, bool built = true, bool mechanical = false, bool transport = false) =>
        new(network, built, mechanical, transport, x0, 0, 0, x0 + 3, 3, 3);

    private static PortVerdict[] Run(ConveyorBlock[] blocks, ConveyorPort[] ports, Func<int, int, int, int>? occupant = null) =>
        ConveyorAnalysis.Classify(blocks, ports, occupant ?? ((x, y, z) =>
        {
            for (var i = 0; i < blocks.Length; i++)
            {
                var b = blocks[i];
                if (x >= b.MinX && x <= b.MaxX && y >= b.MinY && y <= b.MaxY && z >= b.MinZ && z <= b.MaxZ) return i;
            }
            return ConveyorAnalysis.Empty;
        }));

    [Fact]
    public void TouchingPortsOnOneNetworkAreLinked()
    {
        var v = Run(new[] { Cube(1, 0), Cube(1, 4) }, new[] { new ConveyorPort(0, 0.99f, 0.5f, 0.5f), new ConveyorPort(1, 1.01f, 0.5f, 0.5f) });
        Assert.All(v, p => Assert.Equal(PortState.Linked, p.State));
    }

    [Fact]
    public void TouchingPortsOnTwoNetworksAreNotLinked()
    {
        var v = Run(new[] { Cube(1, 0), Cube(2, 4) }, new[] { new ConveyorPort(0, 1f, 0.5f, 0.5f), new ConveyorPort(1, 1.04f, 0.5f, 0.5f) });
        Assert.All(v, p => Assert.Equal(PortState.NotLinked, p.State));
    }

    [Fact]
    public void UnbuiltBlockIsUnderConstruction()
    {
        var v = Run(new[] { Cube(1, 0), Cube(2, 4, built: false) }, new[] { new ConveyorPort(0, 1f, 0.5f, 0.5f), new ConveyorPort(1, 1f, 0.5f, 0.5f) });
        Assert.All(v, p => Assert.Equal(PortState.UnderConstruction, p.State));
    }

    [Fact]
    public void MechanicalLinksAcrossSystemsAreNotFlagged()
    {
        var v = Run(new[] { Cube(1, 0, mechanical: true), Cube(2, 4) }, new[] { new ConveyorPort(0, 1f, 0.5f, 0.5f), new ConveyorPort(1, 1f, 0.5f, 0.5f) });
        Assert.All(v, p => Assert.Equal(PortState.Linked, p.State));
    }

    [Fact]
    public void PortsFartherThanToleranceDoNotPair()
    {
        var v = Run(new[] { Cube(1, 0), Cube(1, 4) }, new[] { new ConveyorPort(0, 0.86f, 0.5f, 0.5f), new ConveyorPort(1, 1.2f, 0.5f, 0.5f) });
        Assert.DoesNotContain(v, p => p.State == PortState.Linked);
    }

    [Fact]
    public void OutwardCellIsPastTheNearestFaceEvenWhenInset()
    {
        // Port 0.14 m inside the +X face (x = 1.0 m) of cells 0..3.
        var cell = ConveyorAnalysis.OutwardCell(Cube(1, 0), new ConveyorPort(0, 0.86f, 0.5f, 0.6f));
        Assert.Equal((4, 2, 2), cell);
        var low = ConveyorAnalysis.OutwardCell(Cube(1, 0), new ConveyorPort(0, 0.5f, 0.05f, 0.5f));
        Assert.Equal((2, -1, 2), low);
    }

    [Fact]
    public void FreePortFacingAFreePortNearbyIsANearMiss()
    {
        // A's +X port faces B, whose own port is 0.3 m away (offset in Y): rotated or misplaced.
        var v = Run(new[] { Cube(1, 0), Cube(2, 4) }, new[] { new ConveyorPort(0, 0.95f, 0.5f, 0.5f), new ConveyorPort(1, 1.05f, 0.8f, 0.5f) });
        Assert.Equal(PortState.NearMiss, v[0].State);
    }

    [Fact]
    public void TubeRunningPastIsNotANearMiss()
    {
        // B has no port near A's: a tube passing by. A's port stays plain free.
        var v = Run(new[] { Cube(1, 0), Cube(2, 4) }, new[] { new ConveyorPort(0, 0.95f, 0.5f, 0.5f), new ConveyorPort(1, 1.95f, 0.5f, 0.5f) });
        Assert.Equal(PortState.Free, v[0].State);
    }

    [Fact]
    public void TransportBlockFacingEmptySpaceIsAnOpenEnd()
    {
        var v = Run(new[] { Cube(1, 0, transport: true) }, new[] { new ConveyorPort(0, 0.95f, 0.5f, 0.5f) });
        Assert.Equal(PortState.OpenEnd, v[0].State);
        Assert.Equal((4, 2, 2), (v[0].CellX, v[0].CellY, v[0].CellZ));
    }

    [Fact]
    public void CargoPortFacingEmptySpaceIsJustFree()
    {
        var v = Run(new[] { Cube(1, 0) }, new[] { new ConveyorPort(0, 0.95f, 0.5f, 0.5f) });
        Assert.Equal(PortState.Free, v[0].State);
    }

    [Fact]
    public void TransportPortAgainstArmourIsFreeNotOpen()
    {
        var v = Run(new[] { Cube(1, 0, transport: true) }, new[] { new ConveyorPort(0, 0.95f, 0.5f, 0.5f) }, (_, _, _) => ConveyorAnalysis.OtherBlock);
        Assert.Equal(PortState.Free, v[0].State);
    }

    [Fact]
    public void NetworksRankLargestFirstAndSingletonsAreIsolated()
    {
        var blocks = new[] { Cube(7, 0), Cube(7, 0), Cube(3, 0), Cube(3, 0), Cube(3, 0), Cube(9, 0), Cube(5, 0) };
        var ranks = ConveyorAnalysis.RankNetworks(blocks);
        Assert.Equal(0, ranks[3]);
        Assert.Equal(1, ranks[7]);
        Assert.Equal(-1, ranks[9]);
        Assert.Equal(-1, ranks[5]);
    }

    [Fact]
    public void LoneNetworkIsNotIsolated()
    {
        Assert.Equal(0, ConveyorAnalysis.RankNetworks(new[] { Cube(4, 0) })[4]);
    }

    [Fact]
    public void SummaryCountsPairsOnceAndListsIssues()
    {
        var blocks = new[] { Cube(1, 0), Cube(1, 4), Cube(1, 8), Cube(2, 12) };
        var verdicts = new[]
        {
            new PortVerdict(0, PortState.NotLinked, 0, 0, 0), new PortVerdict(1, PortState.NotLinked, 0, 0, 0),
            new PortVerdict(2, PortState.OpenEnd, 0, 0, 0), new PortVerdict(3, PortState.Linked, 0, 0, 0),
        };
        Assert.Equal("One network of 3 blocks; 1 isolated block, 1 touching but not linked, 1 open end",
            ConveyorAnalysis.Summarize(blocks, verdicts));
    }

    [Fact]
    public void CleanGridSaysSo()
    {
        var blocks = new[] { Cube(1, 0), Cube(1, 4) };
        Assert.Equal("One network of 2 blocks; every port checks out",
            ConveyorAnalysis.Summarize(blocks, new[] { new PortVerdict(0, PortState.Linked, 0, 0, 0) }));
    }
}

public class ConveyorRouteTests
{
    [Fact]
    public void RouteFollowsShortestChain()
    {
        var links = new[] { (0, 1), (1, 2), (2, 3), (0, 4), (4, 3) };
        Assert.Equal(new[] { 0, 4, 3 }, ConveyorAnalysis.Route(5, links, 0, 3));
    }

    [Fact]
    public void DisconnectedBlocksHaveNoRoute() =>
        Assert.Null(ConveyorAnalysis.Route(4, new[] { (0, 1), (2, 3) }, 0, 3));

    [Fact]
    public void LinksComeFromLinkedPairsOnly()
    {
        var blocks = new[] { new ConveyorBlock(1, true, false, false, 0, 0, 0, 3, 3, 3), new ConveyorBlock(1, true, false, false, 4, 0, 0, 7, 3, 3),
            new ConveyorBlock(2, true, false, false, 8, 0, 0, 11, 3, 3) };
        var ports = new[] { new ConveyorPort(0, 1f, 0.5f, 0.5f), new ConveyorPort(1, 1f, 0.5f, 0.5f), new ConveyorPort(1, 2f, 0.5f, 0.5f), new ConveyorPort(2, 2f, 0.5f, 0.5f) };
        var verdicts = ConveyorAnalysis.Classify(blocks, ports, (_, _, _) => ConveyorAnalysis.Empty, out var partners);
        Assert.Equal(new[] { (0, 1) }, ConveyorAnalysis.Links(blocks, ports, verdicts, partners));
    }
}
