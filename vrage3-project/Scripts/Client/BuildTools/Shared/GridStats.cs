// Copied from the plugin's ClientPlugin/GridStats.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Farvane.BuildTools.Mod;

/// <summary>Totals for one grid or ship, ready to format.</summary>
internal sealed record GridStatsData(string Name, int Grids, int Blocks, long Pcu, double MassKg, (double X, double Y, double Z) SizeM,
    IReadOnlyList<(string Type, int Count)> BlockTypes, IReadOnlyList<(string Item, double Amount)> Components);

/// <summary>Game-independent text report for grid stats (plain text, pasteable into a Workshop description).</summary>
internal static class GridStats
{
    public static string Format(GridStatsData data, int maxRows = 25)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(data.Name).Append(" — ")
          .Append(data.Blocks.ToString("N0", inv)).Append(" blocks, PCU ").Append(data.Pcu.ToString("N0", inv)).Append(", ")
          .Append(Mass(data.MassKg)).Append(", ")
          .Append(string.Format(inv, "{0:0.##} × {1:0.##} × {2:0.##} m", data.SizeM.X, data.SizeM.Y, data.SizeM.Z));
        if (data.Grids > 1) sb.Append(" (").Append(data.Grids).Append(" grids)");
        sb.Append('\n');
        Table(sb, "Blocks", data.BlockTypes.Select(b => (b.Type, (double)b.Count)), maxRows);
        Table(sb, "Components", data.Components, maxRows);
        return sb.ToString().TrimEnd();
    }

    public static string Mass(double kg) => kg >= 1000
        ? (kg / 1000).ToString(kg >= 100_000 ? "N0" : "0.#", CultureInfo.InvariantCulture) + " t"
        : kg.ToString("N0", CultureInfo.InvariantCulture) + " kg";

    /// <summary>Adds up rows with the same key, largest first.</summary>
    public static List<(string Key, double Amount)> Totals(IEnumerable<(string Key, double Amount)> rows) =>
        rows.GroupBy(r => r.Key).Select(g => (g.Key, g.Sum(r => r.Amount)))
            .OrderByDescending(r => r.Item2).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();

    private static void Table(StringBuilder sb, string title, IEnumerable<(string Name, double Amount)> rows, int maxRows)
    {
        var list = rows.ToList();
        if (list.Count == 0) return;
        sb.Append(title).Append(":\n");
        var width = list.Take(maxRows).Max(r => Number(r.Amount).Length);
        foreach (var (name, amount) in list.Take(maxRows)) sb.Append("  ").Append(Number(amount).PadLeft(width)).Append("  ").Append(name).Append('\n');
        if (list.Count > maxRows)
            sb.Append("  ").Append("…".PadLeft(width)).Append("  ").Append(list.Count - maxRows).Append(" more (").Append(Number(list.Skip(maxRows).Sum(r => r.Amount))).Append(")\n");
    }

    private static string Number(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.005 ? Math.Round(value).ToString("N0", CultureInfo.InvariantCulture) : value.ToString("N1", CultureInfo.InvariantCulture);
}
