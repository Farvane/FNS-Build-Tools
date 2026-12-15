// Copied from the plugin's ClientPlugin/SnapshotDiff.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
// Differs: JSON through MiniJson (System.Text.Json is banned in mod scripts).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Farvane.BuildTools.Mod;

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

    /// <summary>The same JSON shape as the plugin's snapshot files.</summary>
    public static string Serialize(SnapshotFile file)
    {
        var text = new System.Text.StringBuilder();
        text.Append("{\"Version\":").Append(file.Version).Append(",\"Grid\":").Append(MiniJson.Quote(file.Grid))
            .Append(",\"TakenUtc\":\"").Append(file.TakenUtc.ToString("o", CultureInfo.InvariantCulture)).Append("\",\"Blocks\":[");
        for (var i = 0; i < file.Blocks.Count; i++)
        {
            var b = file.Blocks[i];
            text.Append(i == 0 ? "" : ",").Append("{\"Name\":").Append(MiniJson.Quote(b.Name))
                .Append(",\"Box\":{\"MinX\":").Append(b.Box.MinX).Append(",\"MinY\":").Append(b.Box.MinY).Append(",\"MinZ\":").Append(b.Box.MinZ)
                .Append(",\"MaxX\":").Append(b.Box.MaxX).Append(",\"MaxY\":").Append(b.Box.MaxY).Append(",\"MaxZ\":").Append(b.Box.MaxZ)
                .Append("},\"Forward\":").Append(b.Forward).Append(",\"Up\":").Append(b.Up)
                .Append(",\"Paint\":").Append(b.Paint is null ? "null" : MiniJson.Quote(b.Paint)).Append('}');
        }
        return text.Append("]}").ToString();
    }

    public static SnapshotFile? Deserialize(string text)
    {
        if (MiniJson.Parse(text) is not Dictionary<string, object?> root || Int(root, "Version") != 1 || MiniJson.Member(root, "Blocks") is not List<object?> rows)
            return null;
        var blocks = new List<SnapBlock>(rows.Count);
        foreach (var row in rows)
        {
            if (row is not Dictionary<string, object?> b || MiniJson.Member(b, "Box") is not Dictionary<string, object?> box) return null;
            blocks.Add(new SnapBlock(MiniJson.Member(b, "Name") as string ?? "",
                new CellBox(Int(box, "MinX"), Int(box, "MinY"), Int(box, "MinZ"), Int(box, "MaxX"), Int(box, "MaxY"), Int(box, "MaxZ")),
                Int(b, "Forward"), Int(b, "Up"), MiniJson.Member(b, "Paint") as string));
        }
        DateTime.TryParse(MiniJson.Member(root, "TakenUtc") as string, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var taken);
        return new SnapshotFile(1, MiniJson.Member(root, "Grid") as string ?? "", taken, blocks);
    }

    private static int Int(Dictionary<string, object?> obj, string name) => MiniJson.Member(obj, name) is double d ? (int)d : 0;

    /// <summary>A file-system-safe name for a grid's snapshot file.</summary>
    public static string FileName(string grid)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var safe = new string(grid.Select(ch => Array.IndexOf(invalid, ch) >= 0 || ch == '.' ? '_' : ch).ToArray()).Trim();
        return (safe.Length == 0 ? "Grid" : safe.Length > 80 ? safe.Substring(0, 80) : safe) + ".json";
    }
}
