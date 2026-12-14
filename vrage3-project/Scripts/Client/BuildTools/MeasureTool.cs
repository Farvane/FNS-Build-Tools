// FNS Build Tools (vanilla mod): measuring. Port of the plugin's ClientPlugin/MeasureController.cs: Tape (mark blocks A
// and B), Midpoint to symmetry, Clear width at your position, and a live readout of the aimed block's offset from the
// symmetry planes. The plugin drew from a Harmony postfix on the block placer's draw job (outlines only while a block is
// equipped); the mod draws through Ui3dDraw every frame, so marks also show with empty hands. Marks use the block under
// the crosshair, with or without an equipped block.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Measure actions and their overlay (UI thread).</summary>
internal sealed class MeasureTool
{
    private const int MaxClearCells = 400; // 100 m each way
    private static readonly TimeSpan ClearProbeLifetime = TimeSpan.FromSeconds(10);

    // FNS palette: green A, blue B, OPC orange for clearance, near-white text.
    private static readonly ColorSRGB ColorA = new ColorSRGB(0x42, 0xB7, 0x7B, 0xFF);
    private static readonly ColorSRGB ColorB = new ColorSRGB(0x35, 0x84, 0xC4, 0xFF);
    private static readonly ColorSRGB ColorClear = new ColorSRGB(0xE9, 0x65, 0x12, 0xFF);
    private static readonly ColorSRGB ColorText = new ColorSRGB(0xF2, 0xF2, 0xF2, 0xFF);
    private static readonly ColorSRGB ColorBehind = new ColorSRGB(0xF2, 0xF2, 0xF2, 0x70);

    private Mark? _a, _b;
    private ClearProbe? _clear;
    private GridRef? _readoutGrid;
    private DateTime _readoutGridAt;
    private string? _readoutText;
    private Vector3D _readoutAt;

    public MeasureTool()
    {
        Ui3dDraw.Session.Add(Draw);
    }

    public bool ReadoutOn { get; private set; }

    public bool HasMarks => _a != null;

    /// <summary>Marks the aimed block as A, then B; a third mark starts a new measurement.</summary>
    public string MarkAimed()
    {
        Mark mark = AimedMark();
        if (_a == null || _b != null)
        {
            _a = mark;
            _b = null;
            return "A marked (" + Size(mark.Box) + "). Mark B next";
        }

        if (!_a.Grid.Equals(mark.Grid))
            throw new InvalidOperationException("Mark B on the same grid as A");

        _b = mark;
        return Measure.Describe(Measure.Tape(_a.Box, mark.Box));
    }

    /// <summary>Self-test: marks a known block box as A, then B (as MarkAimed does).</summary>
    internal string MarkBox(GridRef grid, CellBox box)
    {
        var mark = new Mark(grid, box);
        if (_a == null || _b != null)
        {
            _a = mark;
            _b = null;
            return "A marked (" + Size(box) + ")";
        }

        _b = mark;
        return Measure.Describe(Measure.Tape(_a.Box, box));
    }

    public string ClearMarks()
    {
        _a = null;
        _b = null;
        _clear = null;
        return "Measurements cleared";
    }

    /// <summary>Sets symmetry planes halfway between A and B on every axis where they are apart.</summary>
    public string MidpointToSymmetry()
    {
        if (_a == null || _b == null)
            throw new InvalidOperationException("Mark A and B first");

        if (_a.Grid.Closing)
            throw new InvalidOperationException("The marked grid no longer exists");

        TapeResult tape = Measure.Tape(_a.Box, _b.Box);
        if (tape.SeparatedAxes.Length == 0)
            throw new InvalidOperationException("A and B are the same position; nothing to center");

        foreach (int axis in tape.SeparatedAxes)
            _a.Grid.SetPlane(axis, tape.Midpoint(axis));

        return "Symmetry set to the A↔B midpoint on " + SymmetryTools.Names(tape.SeparatedAxes);
    }

    /// <summary>Free space along each grid axis through your position, shown for a few seconds.</summary>
    public string ClearWidthHere()
    {
        GridRef grid = BtGame.RequireTarget();
        Vector3I cell = BtGame.PlayerCell(grid);
        Func<int, int, int, bool> empty = grid.EmptyTest();
        var spans = new List<(CellSpan Span, bool OpenLow, bool OpenHigh)?>();
        for (int axis = 0; axis < 3; axis++)
            spans.Add(Measure.ClearSpan((cell.X, cell.Y, cell.Z), axis, (x, y, z) => empty(x, y, z), MaxClearCells));

        if (spans[0] == null)
            throw new InvalidOperationException("You appear to be inside blocks; step into open space");

        _clear = new ClearProbe(grid, (cell.X, cell.Y, cell.Z), spans, DateTime.UtcNow + ClearProbeLifetime);
        var parts = new string[3];
        for (int axis = 0; axis < 3; axis++)
            parts[axis] = "XYZ"[axis] + " " + Width(spans[axis]!.Value);

        return "Clear width here: " + string.Join(" · ", parts);
    }

    public string ToggleReadout()
    {
        ReadoutOn = !ReadoutOn;
        _readoutGrid = null;
        _readoutText = null;
        return ReadoutOn ? "Centerline readout on: offsets of the aimed block from the symmetry planes" : "Centerline readout off";
    }

    /// <summary>Per frame (kit tick): refreshes the readout text for the aimed block.</summary>
    public void Tick()
    {
        if (!ReadoutOn)
            return;

        try
        {
            if (_readoutGrid == null || _readoutGrid.Closing || DateTime.UtcNow > _readoutGridAt)
            {
                _readoutGridAt = DateTime.UtcNow + TimeSpan.FromSeconds(1);
                _readoutGrid = BtGame.PlacerGrid(out _) ?? BtGame.Aim()?.Grid;
            }

            _readoutText = null;
            if (_readoutGrid == null || BtGame.Camera() is not { } camera)
                return;

            Vector3D from = camera.Position;
            Vector3D to = from + new Vector3D(Vector3.Transform(new Vector3(0, 0, -1), camera.Orientation)) * 60;
            if (_readoutGrid.Raycast(from, to) is not { } hit)
                return;

            CellBox cell = BoxOf(hit.Block, hit.Cell);
            int?[] planes = _readoutGrid.Planes();
            var parts = new string[3];
            for (int axis = 0; axis < 3; axis++)
            {
                parts[axis] = planes[axis] == null
                    ? "XYZ"[axis] + " —"
                    : string.Format(CultureInfo.InvariantCulture, "{0} {1:+0.00;-0.00;0.00} m", "XYZ"[axis],
                        Measure.OffsetFromPlane(cell.Center2(axis), planes[axis]!.Value));
            }

            _readoutText = string.Join(" · ", parts);
            WorldTransform wt = _readoutGrid.Transform;
            _readoutAt = BtGame.CellToWorld(cell.Center2(0) / 2.0, cell.MaxY + 1.2, cell.Center2(2) / 2.0, wt);
        }
        catch (Exception error)
        {
            ReadoutOn = false;
            Fns.ModUi.FnsUi.Session.LogOnce("readout", "centerline readout stopped: " + error);
        }
    }

    private Mark AimedMark()
    {
        (GridRef Grid, Vector3I Cell, Entity? Block) aim = BtGame.Aim() ?? throw new InvalidOperationException("Put the crosshair on a block of a grid");
        return new Mark(aim.Grid, BoxOf(aim.Block, aim.Cell));
    }

    private static CellBox BoxOf(Entity? blockEntity, Vector3I cell)
    {
        object? block = BtGame.BlockOf(blockEntity);
        return block != null ? BtGame.ToCellBox(BtGame.Aabb(block)) : new CellBox(cell.X, cell.Y, cell.Z, cell.X, cell.Y, cell.Z);
    }

    // ---- Drawing (Ui3dDraw, inside UI3D's draw window; never throws out) ----

    private void Draw(Ui3dDraw draw)
    {
        Vector3D? a = DrawMark(draw, _a, ColorA, "A");
        Vector3D? b = DrawMark(draw, _b, ColorB, "B");
        if (a is { } pa && b is { } pb && _a != null && _b != null)
        {
            draw.Line(pa, pb, ColorA, 2f);
            TapeResult tape = Measure.Tape(_a.Box, _b.Box);
            draw.Text((pa + pb) * 0.5, string.Format(CultureInfo.InvariantCulture, "{0:0.00} m  (X {1:0.##} · Y {2:0.##} · Z {3:0.##})",
                tape.CenterDistanceMeters, tape.Outer[0].Meters, tape.Outer[1].Meters, tape.Outer[2].Meters), ColorText);
        }

        if (_clear is { } clear)
        {
            if (DateTime.UtcNow > clear.Until || clear.Grid.Closing)
            {
                _clear = null;
            }
            else
            {
                WorldTransform wt = clear.Grid.Transform;
                for (int axis = 0; axis < 3; axis++)
                {
                    if (clear.Axes[axis] is not { } span)
                        continue;

                    Vector3D low = Point(clear.Start, axis, span.Span.Min - 0.5, wt);
                    Vector3D high = Point(clear.Start, axis, span.Span.Max + 0.5, wt);
                    draw.Line(low, high, ColorClear, 2f);
                    draw.Text(high, "XYZ"[axis] + " " + Width(span), ColorClear);
                }
            }
        }

        if (ReadoutOn && _readoutText != null)
            draw.Text(_readoutAt, _readoutText, ColorText);
    }

    private static Vector3D? DrawMark(Ui3dDraw draw, Mark? mark, ColorSRGB color, string name)
    {
        if (mark == null || mark.Grid.Closing)
            return null;

        WorldTransform wt = mark.Grid.Transform;
        draw.Box(BtGame.CellBoxWorld(mark.Box, wt), color, 3f, ColorBehind);
        Vector3D center = BtGame.CellToWorld(mark.Box.Center2(0) / 2.0, mark.Box.Center2(1) / 2.0, mark.Box.Center2(2) / 2.0, wt);
        draw.Text(center, name, color, 1.4f);
        return center;
    }

    private static Vector3D Point((int X, int Y, int Z) start, int axis, double along, WorldTransform wt)
    {
        double x = start.X, y = start.Y, z = start.Z;
        if (axis == 0)
            x = along;
        else if (axis == 1)
            y = along;
        else
            z = along;

        return BtGame.CellToWorld(x, y, z, wt);
    }

    private static string Size(CellBox box) => string.Format(CultureInfo.InvariantCulture, "{0:0.##} × {1:0.##} × {2:0.##} m",
        box.Axis(0).Meters, box.Axis(1).Meters, box.Axis(2).Meters);

    private static string Width((CellSpan Span, bool OpenLow, bool OpenHigh) clear) =>
        clear.OpenLow || clear.OpenHigh
            ? string.Format(CultureInfo.InvariantCulture, "≥{0:0.00} m (open)", clear.Span.Meters)
            : string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", clear.Span.Meters);

    private sealed class Mark
    {
        public Mark(GridRef grid, CellBox box)
        {
            Grid = grid;
            Box = box;
        }

        public GridRef Grid { get; }

        public CellBox Box { get; }
    }

    private sealed class ClearProbe
    {
        public ClearProbe(GridRef grid, (int X, int Y, int Z) start, List<(CellSpan Span, bool OpenLow, bool OpenHigh)?> axes, DateTime until)
        {
            Grid = grid;
            Start = start;
            Axes = axes;
            Until = until;
        }

        public GridRef Grid { get; }

        public (int X, int Y, int Z) Start { get; }

        public List<(CellSpan Span, bool OpenLow, bool OpenHigh)?> Axes { get; }

        public DateTime Until { get; }
    }
}
