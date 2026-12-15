// FNS Build Tools (vanilla mod): the overlay runner. Port of the plugin's OverlayController.cs: runs one overlay at a time,
// applies its looks through RenderLooks, draws its outlines and labels through Ui3dDraw (every frame, also with empty
// hands; the plugin drew only while a block was equipped) and recomputes it when a grid changes (four times a second at
// most). The overlays themselves are in OverlaysView.cs, OverlaysConveyor.cs, OverlaysStructure.cs, OverlaysChecks.cs,
// OverlaysFind.cs and FixTool.cs.
#nullable enable
using System;
using System.Collections.Generic;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Colours shared by the overlays (FNS blue and OPC orange lead the network colours).</summary>
internal static class Palette
{
    public static readonly ColorSRGB Red = new ColorSRGB(0xE0, 0x3C, 0x31, 0xFF);
    public static readonly ColorSRGB Yellow = new ColorSRGB(0xF2, 0xC9, 0x4C, 0xFF);
    public static readonly ColorSRGB Orange = new ColorSRGB(0xE9, 0x65, 0x12, 0xFF);
    public static readonly ColorSRGB Grey = new ColorSRGB(0xC8, 0xC8, 0xC8, 0xFF);
    public static readonly ColorSRGB Cyan = new ColorSRGB(0x23, 0xD2, 0xFF, 0xFF);
    public static readonly ColorSRGB Magenta = new ColorSRGB(0xE0, 0x40, 0xE0, 0xFF);
    public static readonly ColorSRGB Green = new ColorSRGB(0x42, 0xB7, 0x7B, 0xFF);

    /// <summary>The fainter part of an outline behind geometry.</summary>
    public static readonly ColorSRGB Behind = new ColorSRGB(0xF2, 0xF2, 0xF2, 0x50);

    private static readonly List<ColorSRGB> Networks = new List<ColorSRGB>
    {
        new ColorSRGB(0x35, 0x84, 0xC4, 0xFF), new ColorSRGB(0xE9, 0x65, 0x12, 0xFF), new ColorSRGB(0xF2, 0xC9, 0x4C, 0xFF),
        new ColorSRGB(0x42, 0xB7, 0x7B, 0xFF), new ColorSRGB(0xC0, 0x40, 0xD0, 0xFF), new ColorSRGB(0x3C, 0xD0, 0xD0, 0xFF),
        new ColorSRGB(0x9A, 0xD0, 0x3C, 0xFF), new ColorSRGB(0x80, 0x60, 0xE0, 0xFF),
    };

    /// <summary>The colour of network (or room) number <paramref name="rank"/>, largest first.</summary>
    public static ColorSRGB Network(int rank) => Networks[rank % Networks.Count];
}

/// <summary>One computation of an overlay: looks, highlights, outlines and a summary. Positions are in grid cells.</summary>
internal sealed class OverlayFrame
{
    /// <summary>Look per block (and its subparts). Null: every block normal.</summary>
    public Func<object, Look>? BlockLook { get; set; }

    /// <summary>Look per armour sector from its cell range. Null: every sector normal.</summary>
    public Func<BoundingBoxI, Look>? SectorLook { get; set; }

    public List<(object Block, ColorSRGB Color, bool Pulse)> Highlights { get; } = new List<(object, ColorSRGB, bool)>();

    public List<(GridRef Grid, CellBox Box, ColorSRGB Color, float Thickness)> Boxes { get; } = new List<(GridRef, CellBox, ColorSRGB, float)>();

    public List<(GridRef Grid, Vector3D A, Vector3D B, ColorSRGB Color)> Lines { get; } = new List<(GridRef, Vector3D, Vector3D, ColorSRGB)>();

    public List<(GridRef Grid, Vector3D At, string Text, ColorSRGB Color)> Texts { get; } = new List<(GridRef, Vector3D, string, ColorSRGB)>();

    public string Summary { get; set; } = string.Empty;

    /// <summary>Problems found, for the preflight check (null: the overlay only shows, it does not judge).</summary>
    public int? Issues { get; set; }

    /// <summary>A frame that ghosts everything but the blocks <paramref name="keep"/> names.</summary>
    public static OverlayFrame Ghosting(Func<object, bool> keep) => new OverlayFrame
    {
        BlockLook = block => keep(block) ? Look.Normal : Look.Ghost,
        SectorLook = _ => Look.Ghost,
    };

    /// <summary>Highlights a block that has a model of its own; outlines one that has none (armour).</summary>
    public void Mark(GridRef grid, object block, ColorSRGB color, bool pulse = false, float thickness = 2f)
    {
        if (BlockInfo.HasModel(block))
            Highlights.Add((block, color, pulse));
        else
            Boxes.Add((grid, BlockInfo.Box(block), color, thickness));
    }

    /// <summary>A label above a cell box.</summary>
    public void Label(GridRef grid, CellBox box, string text, ColorSRGB color) =>
        Texts.Add((grid, new Vector3D((box.MinX + box.MaxX) / 2.0, box.MaxY + 1.5, (box.MinZ + box.MaxZ) / 2.0), text, color));
}

/// <summary>A view over a grid (and usually its ship group) that ghosts, hides, highlights and outlines.</summary>
internal abstract class Overlay
{
    protected Overlay(GridRef root) => Root = root;

    public GridRef Root { get; }

    public abstract string Name { get; }

    /// <summary>Cover the root's ship group (rotors, pistons, hinges, connectors) or the root grid only.</summary>
    public virtual bool IncludeGroup => true;

    /// <summary>Set to force a recompute on the next tick (settings changed, aim moved).</summary>
    public bool Dirty { get; set; }

    /// <summary>
    /// Recompute when a grid of the group changes. Heavy overlays (whole-grid flood fills) say false: a change only marks
    /// them out of date, and Refresh recomputes, so building does not stutter.
    /// </summary>
    public virtual bool RecomputeOnChange => true;

    /// <summary>What the colors mean, shown on screen while the view is on.</summary>
    public abstract List<(ColorSRGB Color, string Text)> Legend { get; }

    /// <summary>Called four times a second before change detection; may set <see cref="Dirty"/>.</summary>
    public virtual void Poll()
    {
    }

    public abstract OverlayFrame Compute(List<GridRef> grids);
}

/// <summary>Runs one overlay at a time (UI thread).</summary>
internal sealed class Overlays
{
    private const int MaxDrawnBoxes = 500;
    private static readonly TimeSpan RecheckEvery = TimeSpan.FromMilliseconds(250);

    private readonly RenderLooks _looks = new RenderLooks();
    private readonly List<(GridRef Grid, int Version)> _grids = new List<(GridRef, int)>();
    private OverlayFrame? _frame;
    private DateTime _nextCheck;

    public Overlays()
    {
        Ui3dDraw.Session.Add(Draw);
    }

    public Overlay? Current { get; private set; }

    /// <summary>The running overlay no longer matches the grid (it does not recompute on change).</summary>
    public bool Stale { get; private set; }

    /// <summary>"Conveyor view (live): ..." for the screens, or "" when no overlay runs.</summary>
    public string Summary => Current is { } overlay && _frame != null
        ? overlay.Name + (Stale ? " (out of date: blocks changed; press Refresh)" : overlay.RecomputeOnChange ? " (live)" : string.Empty) + ": " + _frame.Summary
        : string.Empty;

    /// <summary>What the running view found, as a sentence.</summary>
    public string Finding => _frame == null || _frame.Summary.Length == 0 ? string.Empty
        : char.ToUpperInvariant(_frame.Summary[0]) + _frame.Summary.Substring(1) + (Stale ? ". Blocks changed since: press Refresh in the Inspect window" : string.Empty);

    /// <summary>Outlines, lines and labels in the running frame (self-test).</summary>
    public int Drawings => _frame == null ? 0 : _frame.Boxes.Count + _frame.Lines.Count + _frame.Texts.Count;

    /// <summary>Ghost opacity, 0 (invisible) to 1 (solid); applies at once.</summary>
    public float Opacity
    {
        get => _looks.Opacity;
        set => _looks.SetOpacity(Math.Clamp(value, 0f, 1f));
    }

    /// <summary>Block models, armour sectors and highlights currently changed (self-test).</summary>
    public (int Models, int Sectors, int Highlights) Applied => _looks.Counts;

    public bool Is<T>() where T : Overlay => Current is T;

    /// <summary>Turns <typeparamref name="T"/> off when it runs, otherwise starts <paramref name="create"/>'s.</summary>
    public string Toggle<T>(Func<T> create) where T : Overlay => Current is T ? Stop() : Start(create());

    /// <summary>Starts <paramref name="overlay"/>, replacing any running one.</summary>
    public string Start(Overlay overlay)
    {
        Stop();
        Current = overlay;
        try
        {
            return overlay.Name + ": " + Recompute().Summary;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    /// <summary>Stops the running overlay and gives every block its normal look.</summary>
    public string Stop()
    {
        string? name = Current?.Name;
        Current = null;
        Stale = false;
        _frame = null;
        _grids.Clear();
        _looks.Restore();
        return name == null ? "No overlay is running" : name + " off";
    }

    /// <summary>Recomputes the running overlay now (after a setting changed, or for the overlays that refresh on request).</summary>
    public string Refresh()
    {
        if (Current == null)
            throw new InvalidOperationException("No overlay is running");

        return Current.Name + ": " + Recompute().Summary;
    }

    /// <summary>Computes <paramref name="overlay"/> once without showing it (the preflight check).</summary>
    public static OverlayFrame Evaluate(Overlay overlay) => overlay.Compute(GroupOf(overlay));

    /// <summary>Four times a second: recompute when a grid changed; keep looks on rebuilt models.</summary>
    public void Tick()
    {
        if (Current is not { } overlay || DateTime.UtcNow < _nextCheck)
            return;

        _nextCheck = DateTime.UtcNow + RecheckEvery;
        try
        {
            if (overlay.Root.Closing)
            {
                Stop();
                return;
            }

            overlay.Poll();
            if (overlay.Dirty || (!Stale && overlay.RecomputeOnChange && Changed(overlay)))
                Recompute();
            else
            {
                Stale |= !overlay.RecomputeOnChange && Changed(overlay);
                _looks.KeepApplied(false);
            }
        }
        catch (Exception error)
        {
            BtLog.Info("Overlay stopped: " + error);
            Stop();
            Fns.ModUi.FnsUi.Session.Toast(overlay.Name + " stopped: " + BtLog.Describe(error));
        }
    }

    private static List<GridRef> GroupOf(Overlay overlay)
    {
        if (overlay.Root.Closing)
            throw new InvalidOperationException("The grid is gone");

        return overlay.IncludeGroup ? overlay.Root.Ship() : new List<GridRef> { overlay.Root };
    }

    private OverlayFrame Recompute()
    {
        Overlay overlay = Current ?? throw new InvalidOperationException("No overlay is running");
        List<GridRef> grids = GroupOf(overlay);
        _grids.Clear();
        foreach (GridRef g in grids)
            _grids.Add((g, g.Version));

        overlay.Dirty = false;
        Stale = false;
        DateTime started = DateTime.UtcNow;
        OverlayFrame frame = overlay.Compute(grids);
        double compute = (DateTime.UtcNow - started).TotalMilliseconds;
        _looks.Apply(grids, frame.BlockLook, frame.SectorLook, frame.Highlights);
        _frame = frame;
        double total = (DateTime.UtcNow - started).TotalMilliseconds;
        if (total > 50)
            BtLog.Debug(overlay.Name + ": compute " + Math.Round(compute) + " ms, apply " + Math.Round(total - compute) + " ms (" + grids.Count + " grid(s))");

        return frame;
    }

    private bool Changed(Overlay overlay)
    {
        foreach ((GridRef grid, int version) in _grids)
            if (grid.Closing || grid.Version != version)
                return true;

        if (!overlay.IncludeGroup)
            return false;

        List<GridRef> now = overlay.Root.Ship();
        if (now.Count != _grids.Count)
            return true;

        foreach (GridRef grid in now)
            if (!_grids.Any(known => known.Grid.Equals(grid)))
                return true;

        return false;
    }

    private void Draw(Ui3dDraw draw)
    {
        if (_frame is not { } frame)
            return;

        int drawn = 0;
        foreach ((GridRef grid, CellBox box, ColorSRGB color, float thickness) in frame.Boxes)
        {
            if (grid.Closing)
                continue;

            if (drawn++ >= MaxDrawnBoxes)
                break;

            draw.Box(BtGame.CellBoxWorld(box, grid.Transform), color, thickness, Palette.Behind);
        }

        foreach ((GridRef grid, Vector3D a, Vector3D b, ColorSRGB color) in frame.Lines)
        {
            if (grid.Closing)
                continue;

            var wt = grid.Transform;
            draw.Line(BtGame.CellToWorld(a.X, a.Y, a.Z, wt), BtGame.CellToWorld(b.X, b.Y, b.Z, wt), color, 3f);
        }

        foreach ((GridRef grid, Vector3D at, string text, ColorSRGB color) in frame.Texts)
        {
            if (!grid.Closing)
                draw.Text(BtGame.CellToWorld(at.X, at.Y, at.Z, grid.Transform), text, color, 1.2f);
        }
    }
}
