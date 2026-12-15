// Copied from the plugin's ClientPlugin/TurretOverlay.cs (class TurretMath, the master; game-free).
#nullable enable
using System;
using System.Collections.Generic;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Turret ray maths (game-independent).</summary>
public static class TurretMath
{
    /// <summary>
    /// Marches a ray from <paramref name="from"/> (grid-local metres; cell i spans (i ± 0.5) × cell size) along the
    /// unit direction in half-cell steps until it leaves <paramref name="bounds"/>. Returns the distance (m) to the
    /// first solid cell, or null when it gets out clear.
    /// </summary>
    public static float? March(Vector3 from, Vector3 direction, float cellSize, CellBox bounds, Func<(int X, int Y, int Z), bool> solid)
    {
        var step = cellSize * 0.5f;
        var last = (int.MinValue, int.MinValue, int.MinValue);
        for (var s = step; s < 100_000; s += step)
        {
            var p = from + direction * s;
            var cell = ((int)Math.Round(p.X / cellSize), (int)Math.Round(p.Y / cellSize), (int)Math.Round(p.Z / cellSize));
            if (cell.Item1 < bounds.MinX || cell.Item2 < bounds.MinY || cell.Item3 < bounds.MinZ ||
                cell.Item1 > bounds.MaxX || cell.Item2 > bounds.MaxY || cell.Item3 > bounds.MaxZ) return null;
            if (cell == last) continue;
            last = cell;
            if (solid(cell)) return s;
        }
        return null;
    }

    /// <summary>Evenly spread unit directions (Fibonacci sphere).</summary>
    public static IEnumerable<(double X, double Y, double Z)> SphereDirections(int count)
    {
        var golden = Math.PI * (3 - Math.Sqrt(5));
        for (var i = 0; i < count; i++)
        {
            var y = 1 - 2 * (i + 0.5) / count;
            var r = Math.Sqrt(1 - y * y);
            var theta = golden * i;
            yield return (Math.Cos(theta) * r, y, Math.Sin(theta) * r);
        }
    }
}
