using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Physics.Data;

namespace Farvane.BuildTools;

internal sealed partial class InspectTools
{
    /// <summary>Stats of the looked-at grid alone, or of its whole ship group (subgrids and docked ships).</summary>
    public string Stats(bool ship) => StatsFor(TargetGrid(), ship);

    internal string StatsFor(CubeGridComponent root, bool ship)
    {
        var grids = ship ? OverlayController.GroupOf(root) : new List<CubeGridComponent> { root };
        var types = new List<(string, double)>();
        var components = new List<(string, double)>();
        long pcu = 0;
        double definitionMass = 0, physicsMass = 0;
        var allPhysics = true;
        var blocks = 0;
        foreach (var grid in grids)
        {
            if (grid.Entity.Data.TryGet<RigidBodyMassProperties>(out var mass) && mass.Mass > 0) physicsMass += mass.Mass;
            else allPhysics = false;
            foreach (var block in BlockCatalog.AllBlocks(grid))
            {
                blocks++;
                var definition = block.Definition;
                types.Add((BlockCatalog.NameOf(block), 1));
                pcu += definition.PCU;
                definitionMass += definition.Mass;
                foreach (var item in definition.Items)
                    components.Add((ItemName(item.Item?.ToString()), Amount(item.Amount)));
            }
        }
        var spans = SymmetryController.Bounds(root);
        var c = GridMath.CellSize;
        var name = root.DisplayName.ToString();
        var data = new GridStatsData(string.IsNullOrWhiteSpace(name) ? "Grid" : name, grids.Count, blocks, pcu, allPhysics ? physicsMass : definitionMass,
            (spans.X.Count * c, spans.Y.Count * c, spans.Z.Count * c),
            GridStats.Totals(types).Select(t => (t.Key, (int)t.Amount)).ToList(), GridStats.Totals(components));
        var power = PowerBudget.Format(PowerBudget.Pools(PowerLines(grids, out var serverRead)));
        return GridStats.Format(data) + Environment.NewLine + power +
            (serverRead ? "" : Environment.NewLine + "  (joined game: generators and solar are server-side and not counted)");
    }

    /// <summary>"… : …\SteelPlate_ItemDefinition.def" → "SteelPlate".</summary>
    internal static string ItemName(string? text)
    {
        var s = text ?? "?";
        s = s.Substring(s.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        // Some items print as "<name> <source>" ("MetalGridItem Base_Client_FloatingObjectItem").
        if (s.IndexOf(' ') > 0) s = s.Substring(0, s.IndexOf(' '));
        if (s.EndsWith(".def", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
        var cut = s.LastIndexOf('_');
        if (cut > 0 && s.EndsWith("Definition", StringComparison.Ordinal)) s = s.Substring(0, cut);
        return s.Length == 0 ? "?" : s;
    }

    private static double Amount(object amount) =>
        double.TryParse(Convert.ToString(amount, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}
