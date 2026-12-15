// Copied from the plugin's ClientPlugin/ExhaustMath.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
#nullable enable
using System;

namespace Farvane.BuildTools.Mod;

/// <summary>Flame volume maths (game-independent).</summary>
public static class ExhaustMath
{
    /// <summary>
    /// Cells of a flame: the block's box cross-section, from its face on <paramref name="direction"/> (Base6Directions
    /// order: 0 Forward −Z, 1 Backward +Z, 2 Left −X, 3 Right +X, 4 Up +Y, 5 Down −Y) outward by <paramref name="length"/> metres.
    /// </summary>
    public static CellBox FlameBox(CellBox block, int direction, float length, double cellSize)
    {
        var n = Math.Max(1, (int)Math.Ceiling(length / cellSize));
        var b = block;
        return direction switch
        {
            0 => b with { MinZ = b.MinZ - n, MaxZ = b.MinZ - 1 },
            1 => b with { MinZ = b.MaxZ + 1, MaxZ = b.MaxZ + n },
            2 => b with { MinX = b.MinX - n, MaxX = b.MinX - 1 },
            3 => b with { MinX = b.MaxX + 1, MaxX = b.MaxX + n },
            4 => b with { MinY = b.MaxY + 1, MaxY = b.MaxY + n },
            5 => b with { MinY = b.MinY - n, MaxY = b.MinY - 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(direction)),
        };
    }
}
