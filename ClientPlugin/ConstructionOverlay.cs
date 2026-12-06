using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Memory;

namespace Farvane.BuildTools;

/// <summary>
/// Construction view: finished, undamaged blocks are ghosts; unfinished blocks are highlighted yellow and damaged
/// ones red (armour, which has no model of its own, is outlined). The summary lists the components still needed to
/// finish and repair everything: the same per-progress item list the welder and grinder use.
/// </summary>
internal sealed class ConstructionOverlay : Overlay
{
    private const float Done = 0.999f;
    private const int MaxOutlines = 400;

    public ConstructionOverlay(CubeGridComponent root) : base(root) { }

    public override string Name => "Construction view";

    /// <summary>Unfinished (build progress below full) or damaged (integrity below full).</summary>
    public static (bool Unfinished, bool Damaged) StateOf(CubeBlockComponent block)
    {
        var unfinished = block.BuildProgress < Done;
        return (unfinished, !unfinished && block.EffectiveIntegrity < Done);
    }

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var flagged = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
        var frame = new OverlayFrame
        {
            BlockLook = block => flagged.Contains(block) ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
        };
        var missing = new List<(string, double)>();
        int unfinished = 0, damaged = 0, outlines = 0;
        foreach (var grid in grids)
        foreach (var block in BlockCatalog.AllBlocks(grid))
        {
            var (isUnfinished, isDamaged) = StateOf(block);
            if (!isUnfinished && !isDamaged) continue;
            flagged.Add(block);
            if (isUnfinished) unfinished++;
            else damaged++;
            var color = isUnfinished ? Palette.Yellow : Palette.Red;
            if (block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable target) frame.Highlights.Add((target, Palette.Steady(color)));
            else if (outlines++ < MaxOutlines) frame.DrawingFor(grid).Boxes.Add((block.AABB, color, 2f));
            Missing(block, missing);
        }
        frame.Issues = unfinished + damaged;
        if (unfinished + damaged == 0)
        {
            frame.Summary = "Every block is finished and undamaged";
            return frame;
        }
        var totals = GridStats.Totals(missing);
        frame.Summary = string.Format(CultureInfo.InvariantCulture, "{0} unfinished (yellow), {1} damaged (red). Still needed: {2}",
            unfinished, damaged, totals.Count == 0 ? "nothing (components are in place)" :
            string.Join(", ", totals.Take(8).Select(t => t.Key + " ×" + Math.Ceiling(t.Amount).ToString("0", CultureInfo.InvariantCulture))) +
            (totals.Count > 8 ? " and " + (totals.Count - 8) + " more" : ""));
        return frame;
    }

    /// <summary>Items still missing between the block's effective progress and full (CubeBlockDefinition.GetItemsForProgress).</summary>
    private static void Missing(CubeBlockComponent block, List<(string, double)> into)
    {
        try
        {
            using var buffer = Keen.VRage.Library.Memory.Buffer.Inline16<ItemAmount>("FNS construction view");
            block.Definition.GetItemsForProgress(buffer, block.EffectiveBuildProgress, 1f, false, block.EphemeralFirstItem);
            foreach (var item in buffer)
                into.Add((InspectTools.ItemName(item.Item?.ToString()), Math.Abs((double)item.Amount)));
        }
        catch (Exception error)
        {
            Diag.Failed("Construction view items", error);
        }
    }
}

internal sealed partial class InspectTools
{
    public string ToggleConstruction() => Toggle(grid => new ConstructionOverlay(grid));

    internal string ConstructionFor(CubeGridComponent grid) => _overlays.Start(new ConstructionOverlay(grid));
}
