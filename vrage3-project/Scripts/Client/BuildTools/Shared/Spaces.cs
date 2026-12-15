// Copied from the plugin's ClientPlugin/Spaces.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;

namespace Farvane.BuildTools.Mod;

/// <summary>
/// Open/blocked map of a grid's cells: its bounds grown by a margin, sampled once through a callback (the grid's
/// block storage), so flood fills read bits instead of calling the game per step. Outside the sampled region
/// counts as blocked. Game-independent.
/// </summary>
public sealed class OpenGrid
{
    private readonly BitArray _open;

    private OpenGrid(int x0, int y0, int z0, int sx, int sy, int sz, BitArray open)
    {
        X0 = x0; Y0 = y0; Z0 = z0; SX = sx; SY = sy; SZ = sz;
        _open = open;
    }

    public int X0 { get; }
    public int Y0 { get; }
    public int Z0 { get; }
    public int SX { get; }
    public int SY { get; }
    public int SZ { get; }
    public long Volume => (long)SX * SY * SZ;

    /// <summary>Samples <paramref name="isOpen"/> over the bounds grown by <paramref name="margin"/>; null when over <paramref name="maxVolume"/>.</summary>
    public static OpenGrid? Sample((int X, int Y, int Z) min, (int X, int Y, int Z) max, int margin, Func<int, int, int, bool> isOpen, long maxVolume)
    {
        int x0 = min.X - margin, y0 = min.Y - margin, z0 = min.Z - margin;
        long sx = max.X - min.X + 1 + 2L * margin, sy = max.Y - min.Y + 1 + 2L * margin, sz = max.Z - min.Z + 1 + 2L * margin;
        if (sx <= 0 || sy <= 0 || sz <= 0) throw new ArgumentException("Bounds are inverted");
        var volume = sx * sy * sz;
        if (volume > maxVolume || volume > int.MaxValue) return null;
        var open = new BitArray((int)volume);
        var i = 0;
        for (var z = 0; z < sz; z++)
        for (var y = 0; y < sy; y++)
        for (var x = 0; x < sx; x++, i++)
        {
            // The margin lies outside the grid's bounds: always open.
            var inBounds = x >= margin && y >= margin && z >= margin && x < sx - margin && y < sy - margin && z < sz - margin;
            open[i] = !inBounds || isOpen(x0 + x, y0 + y, z0 + z);
        }
        return new OpenGrid(x0, y0, z0, (int)sx, (int)sy, (int)sz, open);
    }

    public bool Inside(int x, int y, int z) => x >= X0 && y >= Y0 && z >= Z0 && x < X0 + SX && y < Y0 + SY && z < Z0 + SZ;
    public bool OnEdge(int x, int y, int z) => x == X0 || y == Y0 || z == Z0 || x == X0 + SX - 1 || y == Y0 + SY - 1 || z == Z0 + SZ - 1;
    public int Index(int x, int y, int z) => (x - X0) + SX * ((y - Y0) + SY * (z - Z0));
    public bool Open(int x, int y, int z) => Inside(x, y, z) && _open[Index(x, y, z)];
}

/// <param name="Cells">Empty cells in the room.</param>
/// <param name="Seed">One cell of the room (for labels and tests).</param>
public sealed record Room(int Cells, CellBox Bounds, (int X, int Y, int Z) Seed);

public sealed record RoomsResult(IReadOnlyList<Room> Rooms, int Pockets, int OutsideCells);

/// <param name="Reached">Body positions reached (all orientations).</param>
/// <param name="OpenToOutside">The walk reached the edge of the sampled region (outside the grid).</param>
public sealed record AccessResult(bool StartFits, int Reached, bool OpenToOutside, bool Truncated, BitArray BodyCells, OpenGrid Grid)
{
    /// <summary>True when some reached body cell lies within <paramref name="reach"/> cells of <paramref name="box"/>.</summary>
    public bool Reaches(CellBox box, int reach)
    {
        for (var z = box.MinZ - reach; z <= box.MaxZ + reach; z++)
        for (var y = box.MinY - reach; y <= box.MaxY + reach; y++)
        for (var x = box.MinX - reach; x <= box.MaxX + reach; x++)
            if (Grid.Inside(x, y, z) && BodyCells[Grid.Index(x, y, z)]) return true;
        return false;
    }
}

public static class Spaces
{
    private static readonly (int, int, int)[] Steps = { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) };

    /// <summary>
    /// Enclosed rooms: open cells not connected (6-way) to the outside, grouped into connected rooms. Rooms under
    /// <paramref name="minCells"/> count as pockets (gaps inside blocks, slivers between them). Sample with margin 1.
    /// </summary>
    public static RoomsResult Rooms(OpenGrid g, int minCells)
    {
        // 0 = unvisited, 1 = outside, 2 = in a room.
        var state = new byte[g.Volume];
        var queue = new Queue<(int, int, int)>();
        // The outside: flood from the region's edge (the margin is open).
        var outside = 0;
        void Seed(int x, int y, int z)
        {
            var i = g.Index(x, y, z);
            if (state[i] != 0 || !g.Open(x, y, z)) return;
            state[i] = 1;
            queue.Enqueue((x, y, z));
        }
        for (var z = g.Z0; z < g.Z0 + g.SZ; z++)
        for (var y = g.Y0; y < g.Y0 + g.SY; y++)
        for (var x = g.X0; x < g.X0 + g.SX; x++)
            if (g.OnEdge(x, y, z)) Seed(x, y, z);
        while (queue.Count > 0)
        {
            var (x, y, z) = queue.Dequeue();
            outside++;
            foreach (var (dx, dy, dz) in Steps)
            {
                int nx = x + dx, ny = y + dy, nz = z + dz;
                if (!g.Inside(nx, ny, nz)) continue;
                Seed(nx, ny, nz);
            }
        }
        var rooms = new List<Room>();
        var pockets = 0;
        for (var z = g.Z0; z < g.Z0 + g.SZ; z++)
        for (var y = g.Y0; y < g.Y0 + g.SY; y++)
        for (var x = g.X0; x < g.X0 + g.SX; x++)
        {
            var start = g.Index(x, y, z);
            if (state[start] != 0 || !g.Open(x, y, z)) continue;
            state[start] = 2;
            queue.Enqueue((x, y, z));
            int count = 0, minX = x, minY = y, minZ = z, maxX = x, maxY = y, maxZ = z;
            while (queue.Count > 0)
            {
                var (cx, cy, cz) = queue.Dequeue();
                count++;
                minX = Math.Min(minX, cx); minY = Math.Min(minY, cy); minZ = Math.Min(minZ, cz);
                maxX = Math.Max(maxX, cx); maxY = Math.Max(maxY, cy); maxZ = Math.Max(maxZ, cz);
                foreach (var (dx, dy, dz) in Steps)
                {
                    int nx = cx + dx, ny = cy + dy, nz = cz + dz;
                    if (!g.Open(nx, ny, nz)) continue;
                    var ni = g.Index(nx, ny, nz);
                    if (state[ni] != 0) continue;
                    state[ni] = 2;
                    queue.Enqueue((nx, ny, nz));
                }
            }
            if (count < minCells) pockets++;
            else rooms.Add(new Room(count, new CellBox(minX, minY, minZ, maxX, maxY, maxZ), (x, y, z)));
        }
        rooms.Sort((a, b) => b.Cells.CompareTo(a.Cells));
        return new RoomsResult(rooms, pockets, outside);
    }

    /// <summary>
    /// Where an engineer can go from <paramref name="start"/>: a body <paramref name="width"/> cells square and
    /// <paramref name="height"/> tall, standing along any grid axis (zero-g), moving one cell at a time through open
    /// cells. Sample with a margin of at least <paramref name="height"/> so bodies fit outside the hull.
    /// </summary>
    public static AccessResult Reach(OpenGrid g, (int X, int Y, int Z) start, int width, int height, int maxPositions)
    {
        var visited = new BitArray[3];
        for (var a = 0; a < 3; a++) visited[a] = new BitArray((int)g.Volume);
        var body = new BitArray((int)g.Volume);
        var lo = (width - 1) / 2;
        var hi = width / 2;
        bool Fits(int x, int y, int z, int axis)
        {
            for (var t = 0; t < height; t++)
            for (var a = -lo; a <= hi; a++)
            for (var b = -lo; b <= hi; b++)
            {
                var (cx, cy, cz) = axis switch { 0 => (x + t, y + a, z + b), 1 => (x + a, y + t, z + b), _ => (x + a, y + b, z + t) };
                if (!g.Open(cx, cy, cz)) return false;
            }
            return true;
        }
        void Mark(int x, int y, int z, int axis)
        {
            for (var t = 0; t < height; t++)
            for (var a = -lo; a <= hi; a++)
            for (var b = -lo; b <= hi; b++)
            {
                var (cx, cy, cz) = axis switch { 0 => (x + t, y + a, z + b), 1 => (x + a, y + t, z + b), _ => (x + a, y + b, z + t) };
                body[g.Index(cx, cy, cz)] = true;
            }
        }
        var queue = new Queue<(int X, int Y, int Z, int A)>();
        // Seed: a fitting body near the start (the player's cell may be a floor or a wall cell).
        for (var r = 0; r <= 2 && queue.Count == 0; r++)
        for (var dz = -r; dz <= r; dz++)
        for (var dy = -r; dy <= r; dy++)
        for (var dx = -r; dx <= r; dx++)
        for (var axis = 0; axis < 3; axis++)
        {
            // Bodies grow from their low end along the tall axis: also try starting below the player.
            for (var down = 0; down < height; down++)
            {
                var (x, y, z) = axis switch
                {
                    0 => (start.X + dx - down, start.Y + dy, start.Z + dz),
                    1 => (start.X + dx, start.Y + dy - down, start.Z + dz),
                    _ => (start.X + dx, start.Y + dy, start.Z + dz - down),
                };
                if (!g.Inside(x, y, z) || visited[axis][g.Index(x, y, z)] || !Fits(x, y, z, axis)) continue;
                visited[axis][g.Index(x, y, z)] = true;
                queue.Enqueue((x, y, z, axis));
                break;
            }
        }
        if (queue.Count == 0) return new AccessResult(false, 0, false, false, body, g);
        int reached = 0;
        var outside = false;
        var truncated = false;
        while (queue.Count > 0)
        {
            var (x, y, z, axis) = queue.Dequeue();
            if (++reached > maxPositions)
            {
                truncated = true;
                break;
            }
            Mark(x, y, z, axis);
            if (g.OnEdge(x, y, z)) outside = true;
            foreach (var (dx, dy, dz) in Steps)
                TryVisit(x + dx, y + dy, z + dz, axis);
            for (var other = 0; other < 3; other++)
                if (other != axis) TryVisit(x, y, z, other);
        }
        return new AccessResult(true, reached, outside, truncated, body, g);

        void TryVisit(int x, int y, int z, int axis)
        {
            if (!g.Inside(x, y, z)) return;
            var i = g.Index(x, y, z);
            if (visited[axis][i] || !Fits(x, y, z, axis)) return;
            visited[axis][i] = true;
            queue.Enqueue((x, y, z, axis));
        }
    }
}
