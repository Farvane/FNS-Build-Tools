using Farvane.BuildTools;
using Xunit;

public class GridStatsTests
{
    [Fact]
    public void FormatsHeaderAndTables()
    {
        var data = new GridStatsData("Aquila", 1, 2451, 12345, 52_300, (34.25, 18.5, 9), new[] { ("ArmorLight", 1203), ("ConveyorStraight50", 22) },
            new[] { ("SteelPlate", 4512.0), ("Computer", 33.5) });
        var text = GridStats.Format(data);
        var lines = text.Split('\n');
        Assert.Equal("Aquila — 2,451 blocks, PCU 12,345, 52.3 t, 34.25 × 18.5 × 9 m", lines[0]);
        Assert.Equal("Blocks:", lines[1]);
        Assert.Equal("  1,203  ArmorLight", lines[2]);
        Assert.Equal("     22  ConveyorStraight50", lines[3]);
        Assert.Equal("Components:", lines[4]);
        Assert.Equal("  4,512  SteelPlate", lines[5]);
        Assert.Equal("   33.5  Computer", lines[6]);
    }

    [Fact]
    public void LongTablesAreCut()
    {
        var types = Enumerable.Range(0, 30).Select(i => ("T" + i, 30 - i)).ToArray();
        var text = GridStats.Format(new GridStatsData("S", 2, 465, 0, 900, (1, 1, 1), types, System.Array.Empty<(string, double)>()), maxRows: 5);
        Assert.Contains("(2 grids)", text);
        Assert.Contains("25 more (", text);
        Assert.DoesNotContain("Components", text);
        Assert.Contains("900 kg", text);
    }

    [Fact]
    public void TotalsAddUpAndSort() =>
        Assert.Equal(new[] { ("B", 5.0), ("A", 2.0) }, GridStats.Totals(new[] { ("A", 1.0), ("B", 5.0), ("A", 1.0) }));
}
