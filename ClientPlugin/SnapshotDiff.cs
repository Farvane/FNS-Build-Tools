using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Farvane.BuildTools;

/// <summary>One block in a grid snapshot: type, cells, orientation (Base6Directions) and paint (sRGB hex or null).</summary>
public sealed record SnapBlock(string Name, CellBox Box, int Forward, int Up, string? Paint);

public sealed record SnapshotFile(int Version, string Grid, DateTime TakenUtc, List<SnapBlock> Blocks);

public enum DiffKind
{
    Added,
    Removed,
    /// <summary>Same cells, other block type or orientation.</summary>
    Replaced,
    /// <summary>Same block, other paint.</summary>
    Repainted,
}

public sealed record DiffEntry(DiffKind Kind, SnapBlock Block, SnapBlock? Before);

/// <summary>Compares two snapshots of a grid by cell box (game-independent).</summary>
public static class SnapshotDiff
{
    public static List<DiffEntry> Compare(IReadOnlyList<SnapBlock> before, IReadOnlyList<SnapBlock> after)
    {
        var old = new Dictionary<CellBox, SnapBlock>();
        foreach (var b in before) old[b.Box] = b;
        var result = new List<DiffEntry>();
        var matched = new HashSet<CellBox>();
        foreach (var b in after)
        {
            if (!old.TryGetValue(b.Box, out var was))
            {
                result.Add(new DiffEntry(DiffKind.Added, b, null));
                continue;
            }
            matched.Add(b.Box);
            if (was.Name != b.Name || was.Forward != b.Forward || was.Up != b.Up) result.Add(new DiffEntry(DiffKind.Replaced, b, was));
            else if (!string.Equals(was.Paint, b.Paint, StringComparison.OrdinalIgnoreCase)) result.Add(new DiffEntry(DiffKind.Repainted, b, was));
        }
        foreach (var b in before)
            if (!matched.Contains(b.Box)) result.Add(new DiffEntry(DiffKind.Removed, b, null));
        return result;
    }

    public static string Describe(IReadOnlyList<DiffEntry> diff)
    {
        if (diff.Count == 0) return "No changes since the snapshot";
        int Count(DiffKind k) => diff.Count(d => d.Kind == k);
        var parts = new List<string>();
        if (Count(DiffKind.Added) > 0) parts.Add(Count(DiffKind.Added) + " added (green)");
        if (Count(DiffKind.Removed) > 0) parts.Add(Count(DiffKind.Removed) + " removed (red outlines)");
        if (Count(DiffKind.Replaced) > 0) parts.Add(Count(DiffKind.Replaced) + " replaced or turned (yellow)");
        if (Count(DiffKind.Repainted) > 0) parts.Add(Count(DiffKind.Repainted) + " repainted (cyan)");
        return string.Join(", ", parts);
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, IncludeFields = true };

    public static string Serialize(SnapshotFile file) => JsonSerializer.Serialize(file, Json);

    public static SnapshotFile? Deserialize(string text)
    {
        var file = JsonSerializer.Deserialize<SnapshotFile>(text, Json);
        return file is { Version: 1, Blocks: not null } ? file : null;
    }

    /// <summary>A file-system-safe name for a grid's snapshot file.</summary>
    public static string FileName(string grid)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var safe = new string(grid.Select(ch => invalid.Contains(ch) || ch == '.' ? '_' : ch).ToArray()).Trim();
        return (safe.Length == 0 ? "Grid" : safe.Length > 80 ? safe.Substring(0, 80) : safe) + ".json";
    }
}
