using System.Linq;
using Farvane.BuildTools;
using Xunit;

public class PowerBudgetTests
{
    [Fact]
    public void TotalsEachResourceApartAndFlagsShortfalls()
    {
        var pools = PowerBudget.Pools(new[]
        {
            new PowerLine("Electricity", PowerRole.Generator, "Reactor250", 20000),
            new PowerLine("Electricity", PowerRole.Storage, "Battery150", 1600),
            new PowerLine("Electricity", PowerRole.Peak, "SolarPanel1000", 4000),
            new PowerLine("Electricity", PowerRole.Thrust, "IonThruster750", 8000),
            new PowerLine("Electricity", PowerRole.Thrust, "IonThruster750", 8000),
            new PowerLine("Electricity", PowerRole.Use, "Antenna1250", 150),
            new PowerLine("Hydrogen", PowerRole.Generator, "O2H2Generator250", 900),
            new PowerLine("Hydrogen", PowerRole.Thrust, "HydrogenThruster750", 120),
            new PowerLine("Hydrogen", PowerRole.Thrust, "HydrogenThruster750", 120),
            new PowerLine("Oxygen", PowerRole.Use, "Vent", 0), // zero lines are dropped
        });
        Assert.Equal(new[] { "Electricity", "Hydrogen" }, pools.Select(p => p.Resource));
        var e = pools[0];
        Assert.Equal(25600, e.Supply);
        Assert.Equal(16150, e.Draw);
        Assert.Equal(21600 - 16150, e.SteadyMargin);
        Assert.Equal("IonThruster750", e.TopDraw[0].Block);
        Assert.Equal(16000, e.TopDraw[0].Amount);
        Assert.Equal(0, PowerBudget.Shortfalls(pools));
        var text = PowerBudget.Format(pools);
        Assert.Contains("Electricity (kW): supply generators 20,000 + storage 1,600 + solar peak 4,000; full draw thrusters 16,000 + blocks 150", text);
        Assert.Contains("Covers full draw with 5,450 kW to spare; solar not counted", text);
        Assert.Contains("Hydrogen (L/s)", text);
    }

    [Fact]
    public void ReportsShortBy()
    {
        var pools = PowerBudget.Pools(new[]
        {
            new PowerLine("Electricity", PowerRole.Storage, "Battery150", 1600),
            new PowerLine("Electricity", PowerRole.Thrust, "IonThruster750", 8000),
        });
        Assert.Equal(1, PowerBudget.Shortfalls(pools));
        Assert.Contains("Short by 6,400 kW at full draw (20% covered)", PowerBudget.Format(pools));
    }
}

public class ExhaustMathTests
{
    [Theory]
    [InlineData(0, 0, 0, -8, 3, 3, -1)]   // Forward (−Z)
    [InlineData(1, 0, 0, 4, 3, 3, 11)]    // Backward (+Z)
    [InlineData(2, -8, 0, 0, -1, 3, 3)]   // Left (−X)
    [InlineData(3, 4, 0, 0, 11, 3, 3)]    // Right (+X)
    [InlineData(4, 0, 4, 0, 3, 11, 3)]    // Up (+Y)
    [InlineData(5, 0, -8, 0, 3, -1, 3)]   // Down (−Y)
    public void FlameStartsAtTheFaceAndRunsItsLength(int direction, int x0, int y0, int z0, int x1, int y1, int z1)
    {
        var block = new CellBox(0, 0, 0, 3, 3, 3);
        Assert.Equal(new CellBox(x0, y0, z0, x1, y1, z1), ExhaustMath.FlameBox(block, direction, 2f, 0.25));
    }

    [Fact]
    public void ShortFlamesTakeAtLeastOneCell() =>
        Assert.Equal(new CellBox(0, 0, 4, 3, 3, 4), ExhaustMath.FlameBox(new CellBox(0, 0, 0, 3, 3, 3), 1, 0.01f, 0.25));
}

public class SpacesTests
{
    /// <summary>A hollow box: walls at 0 and 9 on every axis, open inside; optional hole in the +X wall at (9, 4, 4).</summary>
    private static OpenGrid Box(bool hole, int margin = 1) =>
        OpenGrid.Sample((0, 0, 0), (9, 9, 9), margin, (x, y, z) =>
        {
            var wall = x == 0 || y == 0 || z == 0 || x == 9 || y == 9 || z == 9;
            if (hole && x == 9 && y == 4 && z == 4) return true;
            return !wall;
        }, 10_000_000)!;

    [Fact]
    public void FindsOneSealedRoom()
    {
        var rooms = Spaces.Rooms(Box(hole: false), minCells: 64);
        var room = Assert.Single(rooms.Rooms);
        Assert.Equal(8 * 8 * 8, room.Cells);
        Assert.Equal(new CellBox(1, 1, 1, 8, 8, 8), room.Bounds);
        Assert.Equal(0, rooms.Pockets);
    }

    [Fact]
    public void AHoleMakesTheRoomPartOfTheOutside()
    {
        var rooms = Spaces.Rooms(Box(hole: true), minCells: 64);
        Assert.Empty(rooms.Rooms);
    }

    [Fact]
    public void SmallSpacesArePockets()
    {
        var rooms = Spaces.Rooms(Box(hole: false), minCells: 1000);
        Assert.Empty(rooms.Rooms);
        Assert.Equal(1, rooms.Pockets);
    }

    [Fact]
    public void TooLargeBoundsAreRefused() =>
        Assert.Null(OpenGrid.Sample((0, 0, 0), (999, 999, 999), 1, (_, _, _) => true, 1_000_000));

    [Fact]
    public void AnEngineerFillsTheRoomButNotTheWalls()
    {
        var g = Box(hole: false, margin: 8);
        var result = Spaces.Reach(g, (4, 1, 4), width: 3, height: 7, maxPositions: 1_000_000);
        Assert.True(result.StartFits);
        Assert.False(result.OpenToOutside);
        // A block inside the room is reached; one beyond the walls, 4 cells out, is not (reach 2 cells).
        Assert.True(result.Reaches(new CellBox(5, 5, 5, 5, 5, 5), 2));
        Assert.False(result.Reaches(new CellBox(13, 4, 4, 13, 4, 4), 2));
    }

    [Fact]
    public void ANarrowHoleDoesNotLetAnEngineerOut()
    {
        var g = Box(hole: true, margin: 8);
        var result = Spaces.Reach(g, (4, 1, 4), 3, 7, 1_000_000);
        Assert.False(result.OpenToOutside); // a one-cell hole is air-tight-breaking but no door
    }

    [Fact]
    public void NoRoomToStand()
    {
        var g = OpenGrid.Sample((0, 0, 0), (9, 9, 9), 8, (_, _, _) => false, 10_000_000)!;
        Assert.False(Spaces.Reach(g, (4, 4, 4), 3, 7, 1000).StartFits);
    }
}

public class SnapshotDiffTests
{
    private static SnapBlock B(string name, int x, int forward = 0, string? paint = "#3584C4") => new(name, new CellBox(x, 0, 0, x, 0, 0), forward, 4, paint);

    [Fact]
    public void ClassifiesChanges()
    {
        var before = new[] { B("Armor", 0), B("Armor", 1), B("Light", 2), B("Armor", 3) };
        var after = new[] { B("Armor", 0), B("Armor", 1, paint: "#FFFFFF"), B("Light", 2, forward: 1), B("Cargo", 5) };
        var diff = SnapshotDiff.Compare(before, after);
        Assert.Equal(DiffKind.Repainted, diff.Single(d => d.Block.Box.MinX == 1).Kind);
        Assert.Equal(DiffKind.Replaced, diff.Single(d => d.Block.Box.MinX == 2).Kind);
        Assert.Equal(DiffKind.Added, diff.Single(d => d.Block.Box.MinX == 5).Kind);
        Assert.Equal(DiffKind.Removed, diff.Single(d => d.Block.Box.MinX == 3).Kind);
        Assert.Equal(4, diff.Count);
        Assert.Equal("1 added (green), 1 removed (red outlines), 1 replaced or turned (yellow), 1 repainted (cyan)", SnapshotDiff.Describe(diff));
    }

    [Fact]
    public void PaintCaseDoesNotCount() =>
        Assert.Empty(SnapshotDiff.Compare(new[] { B("Armor", 0, paint: "#3584c4") }, new[] { B("Armor", 0, paint: "#3584C4") }));

    [Fact]
    public void RoundTripsThroughJson()
    {
        var file = new SnapshotFile(1, "Aquila", new System.DateTime(2026, 12, 5, 12, 0, 0, System.DateTimeKind.Utc), new() { B("Armor", 0), B("Light", 2, paint: null) });
        var back = SnapshotDiff.Deserialize(SnapshotDiff.Serialize(file))!;
        Assert.Equal("Aquila", back.Grid);
        Assert.Equal(file.Blocks, back.Blocks);
        Assert.Empty(SnapshotDiff.Compare(file.Blocks, back.Blocks));
    }

    [Theory]
    [InlineData("Aquila", "Aquila.json")]
    [InlineData("FNS: CIC/Bridge v2.1", "FNS_ CIC_Bridge v2_1.json")]
    [InlineData("   ", "Grid.json")]
    public void FileNamesAreSafe(string grid, string file) => Assert.Equal(file, SnapshotDiff.FileName(grid));
}

public class NearestColourTests
{
    [Fact]
    public void PicksTheClosestPaletteColour()
    {
        var palette = new (byte, byte, byte)[] { (0x35, 0x84, 0xC4), (0xF2, 0xF2, 0xF2), (0x20, 0x20, 0x20) };
        Assert.Equal(((byte)0x35, (byte)0x84, (byte)0xC4), BlockFilter.Nearest((0x30, 0x80, 0xD0), palette));
        Assert.Equal(((byte)0xF2, (byte)0xF2, (byte)0xF2), BlockFilter.Nearest((0xFF, 0xFF, 0xFF), palette));
        Assert.Equal(((byte)0x20, (byte)0x20, (byte)0x20), BlockFilter.Nearest((0, 0, 0), palette));
    }
}
