using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <param name="Issues">Problems found; 0 = fine; null = informational or not checked (the detail says why).</param>
/// <param name="Show">Starts the matching overlay; null when there is nothing to show.</param>
internal sealed record PreflightRow(string Check, int? Issues, string Detail, Func<string>? Show);

internal sealed partial class InspectTools
{
    private const long MaxPreflightVolume = 4_000_000;

    /// <summary>Rows of the last preflight check, for the Inspect window.</summary>
    public IReadOnlyList<PreflightRow> LastPreflight { get; private set; } = Array.Empty<PreflightRow>();

    /// <summary>Runs every check on the looked-at ship and returns a one-line verdict (details in the Inspect window).</summary>
    public string Preflight()
    {
        _overlays.RequireAvailable();
        var target = _context.RequireTarget(out var grid);
        return PreflightFor(grid, _context.PlayerCell(target.WorldTransform));
    }

    internal string PreflightFor(CubeGridComponent grid, Vector3I? player)
    {
        var watch = Stopwatch.StartNew();
        var rows = new List<PreflightRow>();
        // Rooms, access and turret rays scale with the grid's bounding volume (Aquila, 0.4M cells: access 0.7 s).
        // Above the limit preflight leaves them out so it never stalls the game; run them alone instead.
        var spans = SymmetryController.Bounds(grid);
        var volume = (long)spans.X.Count * spans.Y.Count * spans.Z.Count;
        var heavy = volume <= MaxPreflightVolume;
        void Heavy(string check, Func<Overlay> create, Func<string> show)
        {
            if (heavy) Overlay(check, create, show);
            else rows.Add(new PreflightRow(check, null, "Not checked: the grid is too large for preflight (" + volume.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) +
                " cells in its bounds); run it on its own from the Checks section", show));
        }
        void Overlay(string check, Func<Overlay> create, Func<string> show)
        {
            try
            {
                var frame = _overlays.Evaluate(create());
                rows.Add(new PreflightRow(check, frame.Issues, frame.Summary, show));
            }
            catch (InvalidOperationException error)
            {
                rows.Add(new PreflightRow(check, null, error.Message, null));
            }
            catch (Exception error)
            {
                Diag.Failed("Preflight " + check, error);
                rows.Add(new PreflightRow(check, null, "Check failed (" + error.GetType().Name + "); see the SE2 log", null));
            }
        }
        Overlay("Conveyors", () => new ConveyorOverlay(grid), () => ConveyorFor(grid));
        try
        {
            var (summary, issues) = AsymmetryController.Check(grid);
            rows.Add(new PreflightRow("Symmetry", issues, summary, () => PlanFixFor(grid)));
        }
        catch (InvalidOperationException error)
        {
            rows.Add(new PreflightRow("Symmetry", null, error.Message, null));
        }
        Overlay("Weak points", () => new WeakPointsOverlay(grid), () => WeakPointsFor(grid));
        Overlay("Construction", () => new ConstructionOverlay(grid), () => ConstructionFor(grid));
        Overlay("Exhaust", () => new ExhaustOverlay(grid), () => ExhaustFor(grid));
        Heavy("Turrets", () => new TurretOverlay(grid), () => TurretsFor(grid));
        try
        {
            var pools = PowerBudget.Pools(PowerLines(OverlayController.GroupOf(grid), out var serverRead));
            var text = System.Text.RegularExpressions.Regex.Replace(PowerBudget.Format(pools), @"\s+", " ");
            rows.Add(new PreflightRow("Resources", serverRead ? PowerBudget.Shortfalls(pools) : null,
                serverRead ? text : text + " (joined game: generators not counted)", null));
        }
        catch (Exception error)
        {
            Diag.Failed("Preflight resources", error);
            rows.Add(new PreflightRow("Resources", null, "Check failed (" + error.GetType().Name + ")", null));
        }
        if (player is { } start)
        {
            Overlay("Air leaks (from you)", () => new LeakOverlay(grid, start), () => LeakFor(grid, start));
            Heavy("Engineer access (from you)", () => new AccessOverlay(grid, start), () => AccessFor(grid, start));
        }
        if (LastPalette is { } palette)
            Overlay("Paint palette", () => new FindOverlay(grid, FindMode.OffPalette, palette, ResolvePalette(palette)),
                () => FindFor(grid, FindMode.OffPalette, palette));
        else rows.Add(new PreflightRow("Paint palette", null, "Not checked: run an Off-palette find once to choose the palette", null));
        Heavy("Rooms", () => new RoomsOverlay(grid), () => RoomsFor(grid));
        LastPreflight = rows;
        var flagged = rows.Where(r => r.Issues > 0).ToList();
        Diag.Info("Preflight: " + rows.Count + " checks in " + watch.ElapsedMilliseconds + " ms");
        return flagged.Count == 0
            ? "Preflight: all " + rows.Count(r => r.Issues is not null) + " checks pass" + Skipped(rows)
            : "Preflight: " + flagged.Count + " check" + (flagged.Count == 1 ? "" : "s") + " flag issues: " +
              string.Join(", ", flagged.Select(r => r.Check + " " + r.Issues)) + Skipped(rows) + ". Details in the Inspect window";
    }

    private static string Skipped(List<PreflightRow> rows)
    {
        var skipped = rows.Count(r => r.Issues is null && r.Check != "Rooms");
        return skipped > 0 ? " (" + skipped + " not checked)" : "";
    }
}
