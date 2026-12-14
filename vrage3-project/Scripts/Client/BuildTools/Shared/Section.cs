// Copied from the plugin's ClientPlugin/Section.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
#nullable enable
using System;
using System.Globalization;

namespace Farvane.BuildTools.Mod;

/// <summary>
/// A section cut through a grid along one axis, on the cell boundary <see cref="Boundary"/> (cell index: the
/// plane sits at Boundary × 0.25 m). Without a slab, the side <see cref="Side"/> points to is hidden (+1 hides
/// cells ≥ Boundary, -1 hides cells &lt; Boundary). With <see cref="Slab"/> cells, only cells in
/// [Boundary, Boundary + Slab) stay: a deck plan. Blocks go by their centre (whole blocks); armour, drawn in
/// 32-cell sectors, is hidden when a sector is wholly cut and ghosted when the plane crosses it.
/// </summary>
internal readonly record struct SectionCut(int Axis, int Boundary, int Side, int? Slab)
{
    public const int DefaultSlab = 10; // 2.5 m: one deck of large blocks

    /// <summary>Hidden or normal for a block with this cell box (max-inclusive).</summary>
    public Look BlockLook(int minX, int minY, int minZ, int maxX, int maxY, int maxZ)
    {
        var (min, max) = Along(minX, minY, minZ, maxX, maxY, maxZ);
        // Centre in doubled cells: the box spans [min, max + 1).
        var centre2 = min + max + 1;
        return Kept(centre2) ? Look.Normal : Look.Hidden;
    }

    /// <summary>Normal, ghost (the plane crosses it) or hidden for an armour sector covering [min, max) cells.</summary>
    public Look SectorLook(int minX, int minY, int minZ, int maxX, int maxY, int maxZ)
    {
        var (min, max) = Along(minX, minY, minZ, maxX, maxY, maxZ);
        var (keepFrom, keepTo) = KeptRange();
        if (max <= keepFrom || min >= keepTo) return Look.Hidden;
        if (min >= keepFrom && max <= keepTo) return Look.Normal;
        return Look.Ghost;
    }

    /// <summary>Kept cells as [from, to), in cells along the axis.</summary>
    public (long From, long To) KeptRange()
    {
        if (Slab is { } slab) return (Boundary, (long)Boundary + slab);
        return Side > 0 ? (long.MinValue, Boundary) : (Boundary, long.MaxValue);
    }

    public SectionCut Moved(int cells) => this with { Boundary = Boundary + cells };
    public SectionCut Flipped() => this with { Side = -Side };
    public SectionCut WithSlab(int? slab) => this with { Slab = slab is { } s ? Math.Max(1, s) : null };

    public string Describe() => Slab is { } slab
        ? string.Format(CultureInfo.InvariantCulture, "{0} slab {1:0.00} m to {2:0.00} m ({3:0.00} m thick)", "XYZ"[Axis],
            Boundary * GridMath.CellSize, (Boundary + slab) * GridMath.CellSize, slab * GridMath.CellSize)
        : string.Format(CultureInfo.InvariantCulture, "{0} cut at {1:0.00} m, hiding the {2} side", "XYZ"[Axis],
            Boundary * GridMath.CellSize, Side > 0 ? "+" + "XYZ"[Axis] : "-" + "XYZ"[Axis]);

    private bool Kept(long centre2)
    {
        var (from, to) = KeptRange();
        // centre in [from, to) <=> centre2 in [2 from, 2 to)
        var lo = from == long.MinValue ? long.MinValue : 2 * from;
        var hi = to == long.MaxValue ? long.MaxValue : 2 * to;
        return centre2 >= lo && centre2 < hi;
    }

    private (long Min, long Max) Along(int minX, int minY, int minZ, int maxX, int maxY, int maxZ) => Axis switch
    {
        0 => (minX, maxX),
        1 => (minY, maxY),
        _ => (minZ, maxZ),
    };
}
