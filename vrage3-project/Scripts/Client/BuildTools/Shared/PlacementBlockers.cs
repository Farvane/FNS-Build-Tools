// Copied from the plugin's ClientPlugin/PlacementBlockers.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
#nullable enable
using System;
using System.Collections.Generic;

namespace Farvane.BuildTools.Mod;

/// <summary>One occupant in the way of a placement: the bounds of the placement's cells it takes, and how many.</summary>
public sealed record PlacementConflict<T>(T Occupant, CellBox Cells, long Count);

/// <summary>
/// Game-independent rules for the placement blocker marks: which occupants sit in a placement's cells, and the
/// words for the game's failure reasons.
/// </summary>
public static class PlacementBlockers
{
    // Keen.Game2.Simulation.GameSystems.BlockPlacement.BuildResultEnum, as ints so this file needs no game assembly.
    public const int OccupiedCells = 1;
    public const int Collision = 2;
    public const int Voxel = 4;
    public const int MountPoint = 8;
    public const int Distance = 0x10;
    public const int Ownership = 0x20;
    public const int Pcu = 0x40;
    public const int GameplayRules = 0x80;
    public const int Unsupported = 0x100;

    /// <summary>
    /// Walks every cell of <paramref name="footprint"/> (the placement's occupied cell groups, already in grid
    /// cells) and groups the cells by what <paramref name="occupant"/> finds there. Occupants are told apart by
    /// reference. Stops after <paramref name="maxCells"/> cells and says so in <paramref name="truncated"/>.
    /// </summary>
    public static List<PlacementConflict<T>> Find<T>(IReadOnlyList<CellBox> footprint, Func<int, int, int, T?> occupant,
        long maxCells, out bool truncated) where T : class
    {
        var found = new Dictionary<T, (CellBox Cells, long Count)>(ReferenceEqualityComparer.Instance);
        var order = new List<T>();
        long walked = 0;
        truncated = false;
        foreach (var box in footprint)
        {
            for (var x = box.MinX; x <= box.MaxX && !truncated; x++)
            for (var y = box.MinY; y <= box.MaxY && !truncated; y++)
            for (var z = box.MinZ; z <= box.MaxZ; z++)
            {
                if (walked++ >= maxCells)
                {
                    truncated = true;
                    break;
                }
                if (occupant(x, y, z) is not { } hit) continue;
                if (found.TryGetValue(hit, out var known))
                {
                    var c = known.Cells;
                    found[hit] = (new CellBox(Math.Min(c.MinX, x), Math.Min(c.MinY, y), Math.Min(c.MinZ, z),
                        Math.Max(c.MaxX, x), Math.Max(c.MaxY, y), Math.Max(c.MaxZ, z)), known.Count + 1);
                }
                else
                {
                    found[hit] = (new CellBox(x, y, z, x, y, z), 1);
                    order.Add(hit);
                }
            }
            if (truncated) break;
        }
        return order.Select(o => new PlacementConflict<T>(o, found[o].Cells, found[o].Count)).ToList();
    }

    /// <summary>
    /// The failure reasons that are not a block in the way, in plain words ("no mount point here", ...).
    /// The two flags say whether blocks were marked for the occupied-cells and the collision reason.
    /// </summary>
    public static List<string> OtherReasons(int flags, bool cellBlockersFound, bool collisionBlockersFound)
    {
        var reasons = new List<string>();
        if ((flags & OccupiedCells) != 0 && !cellBlockersFound) reasons.Add("the space is taken by a projection or a block still being added");
        if ((flags & Collision) != 0 && !collisionBlockersFound) reasons.Add("something that is not a block is in the way (you, terrain or a loose object)");
        if ((flags & Voxel) != 0) reasons.Add("terrain is in the way");
        if ((flags & MountPoint) != 0) reasons.Add("no mount point here");
        if ((flags & Distance) != 0) reasons.Add("too far away");
        if ((flags & Ownership) != 0) reasons.Add("not your grid");
        if ((flags & Pcu) != 0) reasons.Add("PCU limit reached");
        if ((flags & GameplayRules) != 0) reasons.Add("not allowed here");
        if ((flags & Unsupported) != 0) reasons.Add("needs supports");
        return reasons;
    }

    /// <summary>"2 blocks in the way: 1 CargoContainer150, 1 LightArmorBlock; no mount point here".</summary>
    public static string Summary(IReadOnlyList<string> blockerNames, IReadOnlyList<string> otherReasons, bool truncated = false)
    {
        var parts = new List<string>();
        if (blockerNames.Count > 0)
        {
            var groups = blockerNames.GroupBy(n => n).Select(g => (Name: g.Key, Count: g.Count()))
                .OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
            const int shown = 6;
            parts.Add(blockerNames.Count + (blockerNames.Count == 1 ? " block" : " blocks") + " in the way: " +
                string.Join(", ", groups.Take(shown).Select(g => g.Count + " " + g.Name)) +
                (groups.Count > shown ? ", " + (groups.Count - shown) + " more types" : ""));
        }
        parts.AddRange(otherReasons);
        if (truncated) parts.Add("the block is too large to check every cell");
        return parts.Count == 0 ? "nothing in the way: no grid or terrain to build on here" : string.Join("; ", parts);
    }
}
