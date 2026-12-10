using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.UI.Shared.Extensions;

namespace Farvane.BuildTools;

/// <summary>Runs on the in-process server: sets each block's paint, as the paint tool does (CubeBlockComponent.Color).</summary>
internal sealed class PaintJob
{
    private readonly IReadOnlyList<(Entity Server, ColorHSV? Color)> _paints;
    public PaintJob(IReadOnlyList<(Entity Server, ColorHSV? Color)> paints) => _paints = paints;

    public int Painted { get; private set; }
    public string? Error { get; private set; }
    /// <summary>Why the game's rules refused the repaint (owner, safe zone); no block was painted.</summary>
    public string? Refused { get; private set; }
    public volatile bool Done;

    public void Run<TContext>(TContext context)
    {
        // All or nothing, as the paint gun checks each grid: every grid touched must pass before any block changes.
        // Blocks ground away since (an undo after grinding) are skipped here as in the paint loop below.
        try
        {
            var grids = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
            foreach (var (server, _) in _paints)
            {
                if (!ServerRules.Exists(server) || server.TryGet<CubeBlockComponent>(default) is not { IsDestroyed: false }) continue;
                var grid = ServerRules.Root(server);
                if (!grids.Add(grid)) continue;
                if (ServerRules.Check(grid, ServerRules.Need.Owner | ServerRules.Need.Customize) is { } refused)
                {
                    Refused = refused;
                    Done = true;
                    return;
                }
            }
        }
        catch (Exception error)
        {
            Diag.Failed("Repaint permission check", error);
            Refused = "the game's permission check failed (" + error.GetType().Name + "), so nothing was changed";
            Done = true;
            return;
        }
        try
        {
            foreach (var (server, color) in _paints)
            {
                if (!ServerRules.Exists(server) || server.TryGet<CubeBlockComponent>(default) is not { IsDestroyed: false } block) continue;
                block.Color = color;
                Painted++;
            }
        }
        catch (Exception error)
        {
            Error = error.GetType().Name + ": " + error.Message;
            Diag.Failed("Repaint", error);
        }
        Done = true;
    }
}

internal sealed partial class InspectTools
{
    private const int MaxRepaint = 5000;
    private List<(WeakReference<Entity> Server, ColorHSV? Color)>? _lastRepaint;
    private Entity? _lastRepaintGrid;

    /// <summary>Paint as the game stores it, converted the way FNS Paint Color Picker does (Avalonia Color.ToHSV).</summary>
    internal static ColorHSV ToHsv((byte R, byte G, byte B) c) => new Avalonia.Media.Color(255, c.R, c.G, c.B).ToHSV();

    /// <summary>Repaints every block Find blocks matched with <paramref name="hex"/> (single-player or host).</summary>
    public void RepaintFound(string hex, Action<string> report)
    {
        var find = _overlays.CurrentAs<FindOverlay>() ?? throw new InvalidOperationException("Find the blocks to repaint first");
        if (!BlockFilter.TryParseHex(hex, out var rgb)) throw new InvalidOperationException("Type the new colour as #RRGGBB");
        var color = ToHsv(rgb);
        if (!find.Root.TryGetTarget(out var grid)) throw new InvalidOperationException("The grid is gone");
        Repaint(grid, find.Matched.Select(b => (b, (ColorHSV?)color)).ToList(), "Repainted {0} block(s) " + BlockFilter.Hex(rgb), report);
    }

    /// <summary>
    /// Snaps every off-palette block of the looked-at ship to its nearest palette colour (a Paint Color Picker preset
    /// name or #RRGGBB list; empty uses the last off-palette find).
    /// </summary>
    public void SnapToPalette(string query, Action<string> report) => SnapToPaletteFor(TargetGrid(), query, report);

    internal void SnapToPaletteFor(CubeGridComponent root, string query, Action<string> report)
    {
        query = string.IsNullOrWhiteSpace(query) ? LastPalette ?? "" : query.Trim();
        if (query.Length == 0) throw new InvalidOperationException("Type a Paint Color Picker preset name or #RRGGBB colours");
        var palette = ResolvePalette(query);
        var paints = new List<(CubeBlockComponent, ColorHSV?)>();
        foreach (var grid in OverlayController.GroupOf(root))
        foreach (var block in BlockCatalog.AllBlocks(grid))
        {
            if (FindOverlay.Paint(block) is not { } paint || BlockFilter.NearAny(paint, palette)) continue;
            paints.Add((block, ToHsv(BlockFilter.Nearest(paint, palette))));
        }
        if (paints.Count == 0) throw new InvalidOperationException("Every painted block is already on the palette");
        LastPalette = query;
        Repaint(root, paints, "Snapped {0} block(s) to the palette", report, () =>
        {
            // Self-check: the paint the game now reports must be on the palette.
            var still = OverlayController.GroupOf(root).SelectMany(BlockCatalog.AllBlocks)
                .Count(b => FindOverlay.Paint(b) is { } p && !BlockFilter.NearAny(p, palette));
            return still == 0 ? "; check: no block left off the palette" : "; check: " + still + " still off the palette (see the SE2 log)";
        });
    }

    /// <summary>Puts back the paint the last repaint changed.</summary>
    public void UndoRepaint(Action<string> report)
    {
        if (_lastRepaint is not { } last || _lastRepaintGrid is not { } grid) throw new InvalidOperationException("No repaint to undo");
        var paints = new List<(Entity, ColorHSV?)>();
        foreach (var (server, color) in last)
            if (server.TryGetTarget(out var entity)) paints.Add((entity, color));
        var (replication, _) = ServerRename.ClientReplication(grid.GetSession(), "Undo repaint");
        var job = new PaintJob(paints);
        ServerRename.Post(replication, job);
        Await(() => job.Done, () =>
        {
            if (job.Refused is not null) return "Undo refused: " + job.Refused + ". No paint changed";
            _lastRepaint = null;
            return job.Error is not null ? "Undo failed: " + job.Error : "Put back the paint of " + job.Painted + " block(s)";
        }, report);
    }

    private void Repaint(CubeGridComponent grid, IReadOnlyList<(CubeBlockComponent Block, ColorHSV? Color)> paints, string done, Action<string> report,
        Func<string>? check = null)
    {
        if (paints.Count == 0) throw new InvalidOperationException("Nothing to repaint");
        if (paints.Count > MaxRepaint) throw new InvalidOperationException(paints.Count + " blocks is more than one repaint changes (" + MaxRepaint + ")");
        var (replication, replay) = ServerRename.ClientReplication(grid.Entity.GetSession(), "Repaint");
        var jobs = new List<(Entity, ColorHSV?)>();
        var undo = new List<(WeakReference<Entity>, ColorHSV?)>();
        foreach (var (block, color) in paints)
        {
            var server = ServerRename.ServerEntityOf(replay, block.Entity);
            jobs.Add((server, color));
            undo.Add((new WeakReference<Entity>(server), block.Color));
        }
        var job = new PaintJob(jobs);
        ServerRename.Post(replication, job);
        Await(() => job.Done, () =>
        {
            if (job.Refused is not null) return "Repaint refused: " + job.Refused + ". No paint changed";
            if (job.Error is not null) return "Repaint failed: " + job.Error + ". Some blocks may have changed; Undo repaint puts them back";
            _lastRepaint = undo;
            _lastRepaintGrid = grid.Entity;
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, done, job.Painted) + ". Undo repaint is available";
        }, message =>
        {
            // The client sees the new paint once it replicates: wait a moment before refreshing and checking.
            var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    if (_overlays.Current is FindOverlay) _overlays.Refresh();
                    report(message + (check?.Invoke() ?? ""));
                }
                catch (Exception error)
                {
                    report(message + "; check failed (" + error.GetType().Name + ")");
                }
            };
            timer.Start();
        });
    }
}
