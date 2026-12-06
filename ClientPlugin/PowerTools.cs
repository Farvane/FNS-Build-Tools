using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;

namespace Farvane.BuildTools;

internal sealed partial class InspectTools
{
    private static readonly Dictionary<Guid, string> ResourceNames = new()
    {
        [Guid.Parse("bcded093-f5c0-4997-af3a-a6fbd853ad66")] = "Electricity",
        [Guid.Parse("a0e12811-7f81-4735-aef4-b74ef0c2d395")] = "Hydrogen",
        [Guid.Parse("d129d38e-116d-4424-a1a8-bbb298ac9dba")] = "Oxygen",
        [Guid.Parse("aae86c3c-0405-47c7-acf2-b4d9baf9a182")] = "Water",
    };

    /// <summary>
    /// Every block's rated supply and draw per resource, from its component definitions (client entity plus the
    /// in-process server entity, where generators and solar live). <paramref name="serverRead"/> is false in a
    /// joined game: server-only parts are then missing.
    /// </summary>
    internal static List<PowerLine> PowerLines(IReadOnlyList<CubeGridComponent> grids, out bool serverRead)
    {
        var lines = new List<PowerLine>();
        var twins = grids.Count > 0 ? BlockParts.ServerTwins(grids[0], "The resource budget") : null;
        serverRead = twins is not null;
        foreach (var grid in grids)
        foreach (var block in BlockCatalog.AllBlocks(grid))
        {
            var name = BlockCatalog.NameOf(block);
            var definitions = BlockParts.Definitions(block.Entity, twins?.Invoke(block.Entity)).ToList();
            var powerable = definitions.OfType<PowerableBlockDefinition>().FirstOrDefault();
            var consumed = powerable?.ConsumedResource;
            foreach (var d in definitions)
            {
                switch (d)
                {
                    case ThrusterDefinition thruster when thruster.ResourcesRequiredToThrust is { } need:
                        lines.Add(new PowerLine(Resource(consumed?.Type), PowerRole.Thrust, name, (double)need));
                        break;
                    case ItemToResourceConverterDefinition converter:
                        if (!converter.ResourcesProduced.IsDefaultOrEmpty)
                        {
                            foreach (var c in converter.ResourcesProduced)
                                lines.Add(new PowerLine(Resource(c.Resource), PowerRole.Generator, name, (double)converter.MaxItemsPerSecondConsumed * (double)c.ConversionRate));
                        }
                        else lines.Add(new PowerLine(Resource(converter.ResourceProduced), PowerRole.Generator, name, (double)converter.MaxResourceProduction));
                        break;
                    case SolarGeneratorDefinition solar:
                        lines.Add(new PowerLine(Resource(solar.ResourceType), PowerRole.Peak, name, (double)solar.MaxOutput));
                        break;
                    case ResourceContainerDefinition container:
                        lines.Add(new PowerLine(Resource(container.ResourceType), PowerRole.Storage, name, (double)container.MaxDischargeRate));
                        break;
                }
            }
            // A thruster's ConsumedResource amount is 0: its draw is ResourcesRequiredToThrust (above).
            if (consumed is { } use && (double)use.Amount > 0 && !definitions.OfType<ThrusterDefinition>().Any())
                lines.Add(new PowerLine(Resource(use.Type), PowerRole.Use, name, (double)use.Amount));
        }
        return lines;
    }

    private static string Resource(ResourceTypeDefinition? type)
    {
        if (type is null) return "Electricity"; // a null type is the engine default (no ResourceType set in the definition)
        return ResourceNames.TryGetValue(type.Guid, out var name) ? name : type.DebugNameShort ?? "?";
    }

    /// <summary>Resource budget of the looked-at ship (with subgrids and docked ships).</summary>
    public string Power() => PowerFor(TargetGrid());

    internal string PowerFor(CubeGridComponent root)
    {
        var pools = PowerBudget.Pools(PowerLines(OverlayController.GroupOf(root), out var serverRead));
        return PowerBudget.Format(pools) + (serverRead ? "" : Environment.NewLine + "  (joined game: generators and solar are server-side and not counted)");
    }
}
