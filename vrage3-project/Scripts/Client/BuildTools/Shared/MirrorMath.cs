// Copied from the plugin's ClientPlugin/MirrorMath.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
// Differs: CounterpartName scans by hand (no Regex in mod scripts).
#nullable enable
using System;
using System.Collections.Generic;

namespace Farvane.BuildTools.Mod;

/// <summary>
/// A 90°-step block orientation as an integer 3x3 matrix whose columns are where the block's local X, Y and Z
/// axes point in grid axes. Built from SE2's Forward/Up: local Forward is -Z and local Up is +Y, so
/// column Y = Up, column Z = -Forward, column X = Forward × Up.
/// </summary>
internal readonly record struct Orient(int M00, int M01, int M02, int M10, int M11, int M12, int M20, int M21, int M22)
{
    public static readonly Orient Identity = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    public static Orient FromForwardUp((int X, int Y, int Z) f, (int X, int Y, int Z) u)
    {
        var x = (f.Y * u.Z - f.Z * u.Y, f.Z * u.X - f.X * u.Z, f.X * u.Y - f.Y * u.X); // Forward × Up = Right
        return new Orient(x.Item1, u.X, -f.X, x.Item2, u.Y, -f.Y, x.Item3, u.Z, -f.Z);
    }

    public (int X, int Y, int Z) Forward => (-M02, -M12, -M22);
    public (int X, int Y, int Z) Up => (M01, M11, M21);

    public static Orient Diagonal(int x, int y, int z) => new(x, 0, 0, 0, y, 0, 0, 0, z);

    /// <summary>Reflection across the plane normal to <paramref name="axis"/> (0 = X).</summary>
    public static Orient Reflection(int axis) => Diagonal(axis == 0 ? -1 : 1, axis == 1 ? -1 : 1, axis == 2 ? -1 : 1);

    public static Orient operator *(Orient a, Orient b) => new(
        a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20, a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21, a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
        a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20, a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21, a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
        a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20, a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21, a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22);

    public int Determinant =>
        M00 * (M11 * M22 - M12 * M21) - M01 * (M10 * M22 - M12 * M20) + M02 * (M10 * M21 - M11 * M20);

    public (int X, int Y, int Z) Apply((int X, int Y, int Z) v) =>
        (M00 * v.X + M01 * v.Y + M02 * v.Z, M10 * v.X + M11 * v.Y + M12 * v.Z, M20 * v.X + M21 * v.Y + M22 * v.Z);
}

/// <summary>Game-independent geometry for fix asymmetry: counterpart orientation, pivots, chirality, names.</summary>
internal static class MirrorMath
{
    /// <summary>
    /// Orientation of the left/right counterpart placed in the mirror of a block with orientation
    /// <paramref name="o"/>: P·O·S, with P the plane reflection (grid axis) and S the reflection across the
    /// block's own chirality axis (the counterpart is this block mirrored across that local axis). Two
    /// reflections make a proper rotation.
    /// </summary>
    public static Orient CounterpartOrientation(Orient o, int planeAxis, int chiralAxis) =>
        Orient.Reflection(planeAxis) * o * Orient.Reflection(chiralAxis);

    /// <summary>The definition's local cell box rotated by <paramref name="o"/> (min and max, inclusive).</summary>
    public static ((int X, int Y, int Z) Min, (int X, int Y, int Z) Max) RotateBox((int X, int Y, int Z) min, (int X, int Y, int Z) max, Orient o)
    {
        var a = o.Apply(min);
        var b = o.Apply(max);
        return ((Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)), (Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)));
    }

    /// <summary>
    /// The pivot cell that puts a block (definition box <paramref name="min"/>..<paramref name="max"/>, orientation
    /// <paramref name="o"/>) exactly on <paramref name="expected"/>, matching SE2's ComputeBlockBoundsAndRotation
    /// (bounds = pivot + rotated box). Null when the rotated box has a different size than the expected box.
    /// </summary>
    public static (int X, int Y, int Z)? Pivot(CellBox expected, (int X, int Y, int Z) min, (int X, int Y, int Z) max, Orient o)
    {
        var (rmin, rmax) = RotateBox(min, max, o);
        if (rmax.X - rmin.X != expected.MaxX - expected.MinX || rmax.Y - rmin.Y != expected.MaxY - expected.MinY ||
            rmax.Z - rmin.Z != expected.MaxZ - expected.MinZ) return null;
        return (expected.MinX - rmin.X, expected.MinY - rmin.Y, expected.MinZ - rmin.Z);
    }

    /// <summary>
    /// The local axis across which <paramref name="left"/>'s occupied cells mirror onto <paramref name="right"/>'s
    /// (both as local cell boxes, normalised to their own definition box). Prefers X (left/right) when several fit;
    /// null when none does.
    /// </summary>
    public static int? ChiralAxis(IReadOnlyList<CellBox> left, CellBox leftBox, IReadOnlyList<CellBox> right, CellBox rightBox)
    {
        var fits = ChiralAxes(left, leftBox, right, rightBox);
        if (fits.Count == 0) return null;
        return fits.Contains(0) ? 0 : fits[0];
    }

    /// <summary>Every local axis across which <paramref name="left"/>'s cells mirror onto <paramref name="right"/>'s.</summary>
    public static List<int> ChiralAxes(IReadOnlyList<CellBox> left, CellBox leftBox, IReadOnlyList<CellBox> right, CellBox rightBox)
    {
        var target = Cells(right, rightBox);
        var fits = new List<int>();
        for (var axis = 0; axis < 3; axis++)
        {
            var size = axis == 0 ? leftBox.MaxX - leftBox.MinX : axis == 1 ? leftBox.MaxY - leftBox.MinY : leftBox.MaxZ - leftBox.MinZ;
            var mirrored = Cells(left, leftBox).Select(c => axis switch
            {
                0 => (size - c.X, c.Y, c.Z),
                1 => (c.X, size - c.Y, c.Z),
                _ => (c.X, c.Y, size - c.Z),
            }).ToHashSet();
            if (mirrored.SetEquals(target)) fits.Add(axis);
        }
        return fits;
    }

    /// <summary>
    /// The occupied cells of a definition (local cell boxes) rotated by <paramref name="o"/>, shifted so their
    /// minimum is 0. Two orientations with equal sets give the block the same footprint (a half block turned 180°).
    /// </summary>
    public static HashSet<(int X, int Y, int Z)> RotatedCells(IReadOnlyList<CellBox> boxes, Orient o)
    {
        var cells = new List<(int X, int Y, int Z)>();
        foreach (var b in boxes)
            for (var x = b.MinX; x <= b.MaxX; x++)
            for (var y = b.MinY; y <= b.MaxY; y++)
            for (var z = b.MinZ; z <= b.MaxZ; z++)
                cells.Add(o.Apply((x, y, z)));
        if (cells.Count == 0) return new HashSet<(int, int, int)>();
        int mx = cells.Min(c => c.X), my = cells.Min(c => c.Y), mz = cells.Min(c => c.Z);
        return cells.Select(c => (c.X - mx, c.Y - my, c.Z - mz)).ToHashSet();
    }

    private static HashSet<(int X, int Y, int Z)> Cells(IReadOnlyList<CellBox> boxes, CellBox origin)
    {
        var cells = new HashSet<(int, int, int)>();
        foreach (var b in boxes)
            for (var x = b.MinX; x <= b.MaxX; x++)
            for (var y = b.MinY; y <= b.MaxY; y++)
            for (var z = b.MinZ; z <= b.MaxZ; z++)
                cells.Add((x - origin.MinX, y - origin.MinY, z - origin.MinZ));
        return cells;
    }

    /// <summary>
    /// The counterpart block name: every "Left"↔"Right" and whole-token "LH"↔"RH" swapped
    /// ("FNSHalfSlopedPanel2x1LeftHeavy250" → "...RightHeavy250"). Null when the name has no hand.
    /// Single letters (L/R) are not swapped: "OPC_Battery_L1" is a level, not a hand.
    /// </summary>
    public static string? CounterpartName(string name)
    {
        // The plugin's regex Left|Right|(?<![A-Z])LH(?![a-z])|(?<![A-Z])RH(?![a-z]), by hand.
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < name.Length;)
        {
            if (string.CompareOrdinal(name, i, "Left", 0, 4) == 0)
            {
                result.Append("Right");
                i += 4;
            }
            else if (string.CompareOrdinal(name, i, "Right", 0, 5) == 0)
            {
                result.Append("Left");
                i += 5;
            }
            else if (IsHandToken(name, i))
            {
                result.Append(name[i] == 'L' ? "RH" : "LH");
                i += 2;
            }
            else result.Append(name[i++]);
        }
        var swapped = result.ToString();
        return swapped == name ? null : swapped;
    }

    private static bool IsHandToken(string name, int i) =>
        i + 1 < name.Length && (name[i] == 'L' || name[i] == 'R') && name[i + 1] == 'H' &&
        !(i > 0 && name[i - 1] is >= 'A' and <= 'Z') && !(i + 2 < name.Length && name[i + 2] is >= 'a' and <= 'z');
}
