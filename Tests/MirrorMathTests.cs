using Farvane.BuildTools;
using Xunit;

public class MirrorMathTests
{
    private static readonly (int, int, int) Fwd = (0, 0, -1), Up = (0, 1, 0), Right = (1, 0, 0), Left = (-1, 0, 0), Back = (0, 0, 1), Down = (0, -1, 0);

    [Fact]
    public void IdentityFromDefaultForwardUp()
    {
        Assert.Equal(Orient.Identity, Orient.FromForwardUp(Fwd, Up));
        var o = Orient.FromForwardUp(Right, Up); // facing +X
        Assert.Equal(Right, o.Forward);
        Assert.Equal(Up, o.Up);
        Assert.Equal(1, o.Determinant);
    }

    [Fact]
    public void CounterpartOrientationIsAProperRotation()
    {
        foreach (var f in new[] { Fwd, Back, Right, Left, Up, Down })
        foreach (var u in new[] { Fwd, Back, Right, Left, Up, Down })
        {
            if (f == u || f == (-u.Item1, -u.Item2, -u.Item3)) continue;
            var o = Orient.FromForwardUp(f, u);
            for (var plane = 0; plane < 3; plane++)
            for (var chiral = 0; chiral < 3; chiral++)
                Assert.Equal(1, MirrorMath.CounterpartOrientation(o, plane, chiral).Determinant);
        }
    }

    [Fact]
    public void MirroringAcrossXKeepsFacingButSwapsHand()
    {
        // A left block facing -Z, mirrored across the X plane: its counterpart also faces -Z, upright.
        var r = MirrorMath.CounterpartOrientation(Orient.Identity, planeAxis: 0, chiralAxis: 0);
        Assert.Equal(Orient.Identity, r);
        // Mirrored across Z instead: it turns to face +Z (the reflection flips the facing), still upright.
        var z = MirrorMath.CounterpartOrientation(Orient.Identity, planeAxis: 2, chiralAxis: 0);
        Assert.Equal(Up, z.Up);
        Assert.Equal(Back, z.Forward);
    }

    [Fact]
    public void PivotLandsTheBlockOnTheExpectedBox()
    {
        // Definition box: 4 x 2 x 6 cells, pivot-relative -2..1, 0..1, -3..2. Rotated to face +X.
        var o = Orient.FromForwardUp(Right, Up);
        var (rmin, rmax) = MirrorMath.RotateBox((-2, 0, -3), (1, 1, 2), o);
        var expected = new CellBox(10, 20, 30, 10 + rmax.X - rmin.X, 20 + rmax.Y - rmin.Y, 30 + rmax.Z - rmin.Z);
        var pivot = MirrorMath.Pivot(expected, (-2, 0, -3), (1, 1, 2), o);
        Assert.NotNull(pivot);
        var (bmin, _) = MirrorMath.RotateBox((-2, 0, -3), (1, 1, 2), o);
        Assert.Equal((10, 20, 30), (pivot!.Value.X + bmin.X, pivot.Value.Y + bmin.Y, pivot.Value.Z + bmin.Z));
    }

    [Fact]
    public void PivotRefusesAWrongSize() =>
        Assert.Null(MirrorMath.Pivot(new CellBox(0, 0, 0, 3, 3, 3), (0, 0, 0), (1, 1, 1), Orient.Identity));

    [Fact]
    public void ChiralAxisFindsTheMirrorAxis()
    {
        // Left: an L-shape in a 2x1x2 box occupying (0,0,0), (0,0,1), (1,0,1). Right: mirrored across X.
        var box = new CellBox(0, 0, 0, 1, 0, 1);
        var left = new[] { new CellBox(0, 0, 0, 0, 0, 1), new CellBox(1, 0, 1, 1, 0, 1) };
        var right = new[] { new CellBox(1, 0, 0, 1, 0, 1), new CellBox(0, 0, 1, 0, 0, 1) };
        Assert.Equal(0, MirrorMath.ChiralAxis(left, box, right, box));
        // Mirrored across Z instead.
        var rightZ = new[] { new CellBox(0, 0, 0, 0, 0, 1), new CellBox(1, 0, 0, 1, 0, 0) };
        Assert.Equal(2, MirrorMath.ChiralAxis(left, box, rightZ, box));
    }

    [Fact]
    public void ChiralAxisPrefersXWhenAmbiguousAndNullWhenNothingFits()
    {
        var box = new CellBox(0, 0, 0, 1, 1, 1);
        var full = new[] { box };
        Assert.Equal(0, MirrorMath.ChiralAxis(full, box, full, box));
        var other = new[] { new CellBox(0, 0, 0, 0, 0, 0) };
        Assert.Null(MirrorMath.ChiralAxis(full, box, other, box));
    }

    [Fact]
    public void RotatedCellsTellSameFootprintApart()
    {
        // A half block: bottom half of a 2x2x2 box.
        var half = new[] { new CellBox(0, 0, 0, 1, 0, 1) };
        var turned = Orient.FromForwardUp(Back, Up); // 180° about Y: same footprint
        Assert.True(MirrorMath.RotatedCells(half, Orient.Identity).SetEquals(MirrorMath.RotatedCells(half, turned)));
        var tipped = Orient.FromForwardUp(Fwd, Right); // rolled onto its side: different footprint
        Assert.False(MirrorMath.RotatedCells(half, Orient.Identity).SetEquals(MirrorMath.RotatedCells(half, tipped)));
    }

    [Theory]
    [InlineData("FNSHalfSlopedPanel2x1LeftHeavy250", "FNSHalfSlopedPanel2x1RightHeavy250")]
    [InlineData("FNSBulwarkPassageRailEndRightAccent", "FNSBulwarkPassageRailEndLeftAccent")]
    [InlineData("WindowCurvedwithSideLeft250", "WindowCurvedwithSideRight250")]
    [InlineData("Wing_LH_Large", "Wing_RH_Large")]
    [InlineData("OPC_Battery_L1", null)]
    [InlineData("CargoContainer150", null)]
    [InlineData("LHAntenna", "RHAntenna")]
    [InlineData("SHELHouse", null)]
    public void CounterpartNames(string name, string? expected) => Assert.Equal(expected, MirrorMath.CounterpartName(name));
}
