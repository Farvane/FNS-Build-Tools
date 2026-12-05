using Farvane.BuildTools;
using Xunit;

public class BlockFilterTests
{
    [Theory]
    [InlineData("cargo 150", true)]
    [InlineData("CARGO", true)]
    [InlineData("cargo 250", false)]
    [InlineData("", false)]
    public void WordsMustAllAppear(string query, bool expected) =>
        Assert.Equal(expected, BlockFilter.MatchesWords(query, "CargoContainer150", null));

    [Fact]
    public void WordsCanSpanTexts() => Assert.True(BlockFilter.MatchesWords("light port", "InteriorLight", "PORT HGR LIGHT 01"));

    [Fact]
    public void HexListParsing()
    {
        var list = BlockFilter.ParseHexList("#3584C4, e96512; nope #42B77B");
        Assert.Equal(3, list.Count);
        Assert.Equal((0x35, 0x84, 0xC4), list[0]);
    }

    [Fact]
    public void NearWithinTolerance()
    {
        Assert.True(BlockFilter.Near((100, 100, 100), (104, 96, 106)));
        Assert.False(BlockFilter.Near((100, 100, 100), (107, 100, 100)));
        Assert.True(BlockFilter.NearAny((10, 10, 10), new[] { ((byte)200, (byte)0, (byte)0), ((byte)12, (byte)9, (byte)10) }));
    }

    [Fact]
    public void SummaryGroupsLargestFirst()
    {
        Assert.Equal("5 matches: 3 Light, 2 Cargo", BlockFilter.Summarize(new[] { "Cargo", "Light", "Light", "Cargo", "Light" }));
        Assert.Equal("No matches", BlockFilter.Summarize(System.Array.Empty<string>()));
        Assert.Equal("3 matches: 1 A, 1 B, 1 more types", BlockFilter.Summarize(new[] { "A", "B", "C" }, groups: 2));
    }

    [Fact]
    public void BlockNameDropsCompositionSuffix() =>
        Assert.Equal("Connector150", BlockFilter.BlockName("Connector150_ServerComposition"));
}
