// Copied from the plugin's ClientPlugin/BlockFilter.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
// Differs: Types() is mod only.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Farvane.BuildTools.Mod;

internal enum FindMode
{
    /// <summary>Block type: prefab or display name contains every word of the query.</summary>
    Type,
    /// <summary>A functional block's name contains every word of the query.</summary>
    Name,
    /// <summary>Paint within <see cref="BlockFilter.ColorTolerance"/> of a #RRGGBB colour.</summary>
    Colour,
    /// <summary>Paint not within tolerance of any palette colour (a Paint Color Picker preset or a typed list).</summary>
    OffPalette,
}

/// <summary>Game-independent matching for find blocks.</summary>
internal static class BlockFilter
{
    /// <summary>Largest per-channel difference (0-255) that still counts as the same paint.</summary>
    public const int ColorTolerance = 6;

    /// <summary>Every whitespace-separated word of <paramref name="query"/> appears in one of the texts (case ignored).</summary>
    public static bool MatchesWords(string query, params string?[] texts)
    {
        var words = Words(query);
        if (words.Length == 0) return false;
        return words.All(w => texts.Any(t => t is not null && t.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    public static string[] Words(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static bool TryParseHex(string? text, out (byte R, byte G, byte B) rgb)
    {
        rgb = default;
        var s = (text ?? "").Trim().TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return false;
        rgb = ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>All #RRGGBB colours in <paramref name="text"/> (separated by spaces, commas or semicolons).</summary>
    public static List<(byte R, byte G, byte B)> ParseHexList(string? text)
    {
        var colors = new List<(byte, byte, byte)>();
        foreach (var part in (text ?? "").Split(new[] { ' ', ',', ';', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            if (TryParseHex(part, out var c)) colors.Add(c);
        return colors;
    }

    public static bool Near((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, int tolerance = ColorTolerance) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    public static bool NearAny((byte R, byte G, byte B) color, IEnumerable<(byte R, byte G, byte B)> palette, int tolerance = ColorTolerance) =>
        palette.Any(p => Near(color, p, tolerance));

    /// <summary>The palette colour closest to <paramref name="color"/> (squared sRGB distance; first wins a tie).</summary>
    public static (byte R, byte G, byte B) Nearest((byte R, byte G, byte B) color, IReadOnlyList<(byte R, byte G, byte B)> palette)
    {
        if (palette.Count == 0) throw new ArgumentException("The palette is empty", nameof(palette));
        var best = palette[0];
        var bestDistance = int.MaxValue;
        foreach (var p in palette)
        {
            int dr = color.R - p.R, dg = color.G - p.G, db = color.B - p.B;
            var d = dr * dr + dg * dg + db * db;
            if (d >= bestDistance) continue;
            bestDistance = d;
            best = p;
        }
        return best;
    }

    public static string Hex((byte R, byte G, byte B) c) =>
        "#" + c.R.ToString("X2", CultureInfo.InvariantCulture) + c.G.ToString("X2", CultureInfo.InvariantCulture) + c.B.ToString("X2", CultureInfo.InvariantCulture);

    /// <summary>"37 matches: 20 InteriorLight, 17 CargoContainer150" (largest groups first, at most <paramref name="groups"/>).</summary>
    public static string Summarize(IEnumerable<string> matchedTypes, int groups = 6)
    {
        var counts = matchedTypes.GroupBy(t => t).Select(g => (Type: g.Key, Count: g.Count()))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Type, StringComparer.Ordinal).ToList();
        var total = counts.Sum(c => c.Count);
        if (total == 0) return "No matches";
        var shown = string.Join(", ", counts.Take(groups).Select(c => c.Count + " " + c.Type));
        var more = counts.Count > groups ? ", " + (counts.Count - groups) + " more types" : "";
        return total + " match" + (total == 1 ? "" : "es") + ": " + shown + more;
    }

    /// <summary>Mod only: <see cref="Summarize"/> without its "N matches: " lead.</summary>
    public static string Types(IEnumerable<string> matchedTypes)
    {
        var text = Summarize(matchedTypes);
        var cut = text.IndexOf(": ", StringComparison.Ordinal);
        return cut < 0 ? text : text.Substring(cut + 2);
    }

    /// <summary>"FNSHalfSlopedPanel2x1LeftHeavy250_ServerComposition" → "FNSHalfSlopedPanel2x1LeftHeavy250".</summary>
    public static string BlockName(string? debugName)
    {
        var name = debugName ?? "";
        const string suffix = "_ServerComposition";
        if (name.EndsWith(suffix, StringComparison.Ordinal)) name = name.Substring(0, name.Length - suffix.Length);
        return name.Trim();
    }
}
