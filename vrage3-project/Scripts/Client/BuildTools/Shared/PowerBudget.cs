// Copied from the plugin's ClientPlugin/PowerBudget.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Farvane.BuildTools.Mod;

/// <summary>How a block takes part in a resource budget.</summary>
public enum PowerRole
{
    /// <summary>Steady output while fuelled (reactor, hydrogen engine, O2/H2 generator).</summary>
    Generator,
    /// <summary>Output that depends on conditions; its peak is listed (solar).</summary>
    Peak,
    /// <summary>Stored resource released at a maximum rate (battery discharge, tank output).</summary>
    Storage,
    /// <summary>Thrusters at full thrust.</summary>
    Thrust,
    /// <summary>Other blocks' rated use while on.</summary>
    Use,
}

/// <param name="Resource">Resource name ("Electricity", "Hydrogen") or "?" when the definition does not say.</param>
/// <param name="Amount">Flow per second (kW for electricity, L/s for gases).</param>
public sealed record PowerLine(string Resource, PowerRole Role, string Block, double Amount);

/// <summary>
/// Per-resource budget of a ship from its block definitions: what it can supply against what it draws when every
/// thruster fires and every block runs. Electricity flows through the whole grid, so this is one pool per resource.
/// Game-independent.
/// </summary>
public static class PowerBudget
{
    public static string Unit(string resource) => resource switch
    {
        "Electricity" => "kW",
        "Hydrogen" or "Oxygen" or "Water" => "L/s",
        _ => "/s",
    };

    public sealed record Pool(string Resource, double Generators, double Peak, double Storage, double Thrust, double Use,
        IReadOnlyList<(string Block, double Amount)> TopDraw)
    {
        public double Supply => Generators + Peak + Storage;
        public double Draw => Thrust + Use;
        /// <summary>Supply minus full draw, without peak-only sources (the sun may not shine).</summary>
        public double SteadyMargin => Generators + Storage - Draw;
    }

    public static List<Pool> Pools(IEnumerable<PowerLine> lines)
    {
        var pools = new List<Pool>();
        foreach (var group in lines.Where(l => l.Amount > 0).GroupBy(l => l.Resource).OrderBy(g => Order(g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            double Sum(PowerRole role) => group.Where(l => l.Role == role).Sum(l => l.Amount);
            var top = group.Where(l => l.Role is PowerRole.Thrust or PowerRole.Use)
                .GroupBy(l => l.Block).Select(g => (g.Key, g.Sum(l => l.Amount)))
                .OrderByDescending(t => t.Item2).ThenBy(t => t.Key, StringComparer.Ordinal).Take(3).ToList();
            pools.Add(new Pool(group.Key, Sum(PowerRole.Generator), Sum(PowerRole.Peak), Sum(PowerRole.Storage), Sum(PowerRole.Thrust), Sum(PowerRole.Use), top));
        }
        return pools;
    }

    private static int Order(string resource) => resource switch { "Electricity" => 0, "Hydrogen" => 1, "Oxygen" => 2, _ => 3 };

    public static string Format(IReadOnlyList<Pool> pools)
    {
        if (pools.Count == 0) return "Resources: no producers or consumers found";
        var lines = new List<string> { "Resources (rated; full draw = every thruster at full thrust and every block on):" };
        foreach (var p in pools)
        {
            var u = Unit(p.Resource);
            var supply = new List<string>();
            if (p.Generators > 0) supply.Add("generators " + N(p.Generators));
            if (p.Storage > 0) supply.Add("storage " + N(p.Storage));
            if (p.Peak > 0) supply.Add("solar peak " + N(p.Peak));
            var draw = new List<string>();
            if (p.Thrust > 0) draw.Add("thrusters " + N(p.Thrust));
            if (p.Use > 0) draw.Add("blocks " + N(p.Use));
            lines.Add("  " + p.Resource + " (" + u + "): supply " + (supply.Count == 0 ? "none" : string.Join(" + ", supply)) +
                "; full draw " + (draw.Count == 0 ? "none" : string.Join(" + ", draw)));
            if (p.Draw > 0)
            {
                var margin = p.SteadyMargin;
                lines.Add("    " + (margin >= 0 ? "Covers full draw with " + N(margin) + " " + u + " to spare" :
                    "Short by " + N(-margin) + " " + u + " at full draw (" + Percent(p.Generators + p.Storage, p.Draw) + " covered)") +
                    (p.Peak > 0 ? "; solar not counted" : "") +
                    (p.TopDraw.Count > 0 ? ". Biggest: " + string.Join(", ", p.TopDraw.Select(t => t.Block + " " + N(t.Amount))) : ""));
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Issues for the preflight check: resources whose steady supply does not cover full draw.</summary>
    public static int Shortfalls(IReadOnlyList<Pool> pools) => pools.Count(p => p.Draw > 0 && p.SteadyMargin < 0);

    private static string N(double v) => v.ToString(v >= 100 ? "N0" : "0.##", CultureInfo.InvariantCulture);
    private static string Percent(double have, double need) => need <= 0 ? "100%" : Math.Floor(100 * have / need).ToString("0", CultureInfo.InvariantCulture) + "%";
}
