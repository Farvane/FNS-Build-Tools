using Farvane.BuildTools;
using Xunit;

public class SectionTests
{
    [Fact]
    public void CutHidesBlocksWhoseCentreIsPastThePlane()
    {
        var cut = new SectionCut(0, 8, +1, null); // hide x >= 8 cells (2 m)
        Assert.Equal(Look.Normal, cut.BlockLook(0, 0, 0, 3, 3, 3));   // centre 2
        Assert.Equal(Look.Hidden, cut.BlockLook(8, 0, 0, 11, 3, 3));  // centre 10
    }

    [Fact]
    public void BlockCentredOnThePlaneIsCut()
    {
        var cut = new SectionCut(0, 8, +1, null);
        Assert.Equal(Look.Hidden, cut.BlockLook(4, 0, 0, 11, 3, 3));
    }

    [Fact]
    public void FlippedCutHidesTheOtherSide()
    {
        var cut = new SectionCut(1, 8, +1, null).Flipped();
        Assert.Equal(Look.Hidden, cut.BlockLook(0, 0, 0, 3, 3, 3));
        Assert.Equal(Look.Normal, cut.BlockLook(0, 8, 0, 3, 11, 3));
    }

    [Fact]
    public void SlabKeepsOneDeck()
    {
        var cut = new SectionCut(1, 10, +1, 10); // keep y in [10, 20)
        Assert.Equal(Look.Hidden, cut.BlockLook(0, 0, 0, 3, 3, 3));
        Assert.Equal(Look.Normal, cut.BlockLook(0, 12, 0, 3, 15, 3));
        Assert.Equal(Look.Hidden, cut.BlockLook(0, 20, 0, 3, 23, 3));
    }

    [Fact]
    public void SectorsAreHiddenGhostedOrNormal()
    {
        var cut = new SectionCut(2, 40, +1, null); // hide z >= 40
        Assert.Equal(Look.Normal, cut.SectorLook(0, 0, 0, 32, 32, 32));
        Assert.Equal(Look.Ghost, cut.SectorLook(0, 0, 32, 32, 32, 64));
        Assert.Equal(Look.Hidden, cut.SectorLook(0, 0, 64, 32, 32, 96));
    }

    [Fact]
    public void SlabSectorsOutsideAreHidden()
    {
        var cut = new SectionCut(2, 40, +1, 10);
        Assert.Equal(Look.Hidden, cut.SectorLook(0, 0, 0, 32, 32, 32));
        Assert.Equal(Look.Ghost, cut.SectorLook(0, 0, 32, 32, 32, 64));
    }

    [Fact]
    public void MovingAndDescribing()
    {
        var cut = new SectionCut(0, 8, +1, null).Moved(-4);
        Assert.Equal(4, cut.Boundary);
        Assert.Equal("X cut at 1.00 m, hiding the +X side", cut.Describe());
        Assert.Equal("X slab 1.00 m to 3.50 m (2.50 m thick)", cut.WithSlab(SectionCut.DefaultSlab).Describe());
    }
}
