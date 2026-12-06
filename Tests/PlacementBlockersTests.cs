using Farvane.BuildTools;
using Xunit;

public class PlacementBlockersTests
{
    private static readonly object Cargo = "cargo", Armour = "armour";

    /// <summary>A grid with the given occupant boxes; a cell outside them all is empty.</summary>
    private static Func<int, int, int, object?> Grid(params (object Block, CellBox Box)[] blocks) => (x, y, z) =>
    {
        foreach (var (block, b) in blocks)
            if (x >= b.MinX && x <= b.MaxX && y >= b.MinY && y <= b.MaxY && z >= b.MinZ && z <= b.MaxZ) return block;
        return null;
    };

    [Fact]
    public void Free_space_has_no_blockers()
    {
        var found = PlacementBlockers.Find(new[] { new CellBox(0, 0, 0, 1, 1, 1) }, Grid((Cargo, new CellBox(5, 0, 0, 9, 4, 4))), 1000, out var truncated);
        Assert.Empty(found);
        Assert.False(truncated);
    }

    [Fact]
    public void A_blocker_reports_only_the_cells_it_shares_with_the_placement()
    {
        // A 2x2x2 block placed half into a cargo container: the shared cells are one 1x2x2 slice.
        var found = PlacementBlockers.Find(new[] { new CellBox(4, 0, 0, 5, 1, 1) }, Grid((Cargo, new CellBox(5, 0, 0, 9, 4, 4))), 1000, out _);
        var conflict = Assert.Single(found);
        Assert.Same(Cargo, conflict.Occupant);
        Assert.Equal(new CellBox(5, 0, 0, 5, 1, 1), conflict.Cells);
        Assert.Equal(4, conflict.Count);
    }

    [Fact]
    public void Each_blocker_is_listed_once_across_cell_groups()
    {
        // Two cell groups of one placement; the cargo container is in both, the armour block only in the second.
        var footprint = new[] { new CellBox(0, 0, 0, 1, 0, 0), new CellBox(0, 1, 0, 3, 1, 0) };
        var grid = Grid((Cargo, new CellBox(1, 0, 0, 1, 1, 0)), (Armour, new CellBox(3, 1, 0, 3, 1, 0)));
        var found = PlacementBlockers.Find(footprint, grid, 1000, out _);
        Assert.Equal(2, found.Count);
        Assert.Same(Cargo, found[0].Occupant);
        Assert.Equal(new CellBox(1, 0, 0, 1, 1, 0), found[0].Cells);
        Assert.Equal(2, found[0].Count);
        Assert.Same(Armour, found[1].Occupant);
        Assert.Equal(1, found[1].Count);
    }

    [Fact]
    public void Occupancy_smaller_than_the_bounding_box_does_not_block()
    {
        // An L-shaped blocker: its bounding box covers the placement, its cells do not.
        Func<int, int, int, object?> lShape = (x, y, z) => (y == 0 || x == 0) && x is >= 0 and <= 3 && y is >= 0 and <= 3 && z == 0 ? Cargo : null;
        Assert.Empty(PlacementBlockers.Find(new[] { new CellBox(2, 2, 0, 3, 3, 0) }, lShape, 1000, out _));
        Assert.Single(PlacementBlockers.Find(new[] { new CellBox(0, 2, 0, 3, 3, 0) }, lShape, 1000, out _));
    }

    [Fact]
    public void A_huge_placement_stops_at_the_cell_budget()
    {
        var found = PlacementBlockers.Find(new[] { new CellBox(0, 0, 0, 99, 99, 99) }, Grid((Cargo, new CellBox(0, 0, 0, 0, 0, 0))), 500, out var truncated);
        Assert.True(truncated);
        Assert.Single(found);
    }

    [Fact]
    public void Reasons_name_what_is_not_a_block()
    {
        Assert.Empty(PlacementBlockers.OtherReasons(PlacementBlockers.OccupiedCells, cellBlockersFound: true, collisionBlockersFound: false));
        Assert.Equal(new[] { "the space is taken by a projection or a block still being added" },
            PlacementBlockers.OtherReasons(PlacementBlockers.OccupiedCells, false, false));
        Assert.Equal(new[] { "no mount point here", "too far away" },
            PlacementBlockers.OtherReasons(PlacementBlockers.MountPoint | PlacementBlockers.Distance, false, false));
        Assert.Empty(PlacementBlockers.OtherReasons(PlacementBlockers.Collision, false, collisionBlockersFound: true));
        Assert.Single(PlacementBlockers.OtherReasons(PlacementBlockers.Collision, false, false));
        Assert.Equal(new[] { "PCU limit reached", "needs supports" },
            PlacementBlockers.OtherReasons(PlacementBlockers.Pcu | PlacementBlockers.Unsupported, false, false));
    }

    [Fact]
    public void Summary_counts_blockers_by_type_then_lists_other_reasons()
    {
        Assert.Equal("1 block in the way: 1 CargoContainer150",
            PlacementBlockers.Summary(new[] { "CargoContainer150" }, Array.Empty<string>()));
        Assert.Equal("3 blocks in the way: 2 LightArmorBlock, 1 CargoContainer150; no mount point here",
            PlacementBlockers.Summary(new[] { "LightArmorBlock", "CargoContainer150", "LightArmorBlock" }, new[] { "no mount point here" }));
        Assert.Equal("too far away", PlacementBlockers.Summary(Array.Empty<string>(), new[] { "too far away" }));
        Assert.Equal("nothing in the way: no grid or terrain to build on here",
            PlacementBlockers.Summary(Array.Empty<string>(), Array.Empty<string>()));
        Assert.EndsWith("too large to check every cell", PlacementBlockers.Summary(new[] { "A" }, Array.Empty<string>(), truncated: true));
    }
}
