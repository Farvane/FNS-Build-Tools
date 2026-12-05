using System;
using System.Collections.Generic;
using System.Globalization;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// Section view: hides whole blocks past a plane (or outside a slab) on the target grid. Armour is drawn in
/// 32-cell (8 m) sectors, so armour sectors wholly cut are hidden and those the plane crosses are ghosted; a
/// per-block armour cut needs re-meshing (not done). Hidden blocks still collide. Root grid only: subgrids have
/// their own axes.
/// </summary>
internal sealed class SectionOverlay : Overlay
{
    public SectionOverlay(CubeGridComponent root, SectionCut cut) : base(root) => Cut = cut;

    public SectionCut Cut { get; private set; }
    public override string Name => "Section view";
    public override bool IncludeGroup => false;

    public void Set(SectionCut cut)
    {
        Cut = cut;
        Dirty = true;
    }

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var cut = Cut;
        var frame = new OverlayFrame
        {
            BlockLook = block =>
            {
                var b = block.AABB;
                return cut.BlockLook(b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z);
            },
            SectorLook = (_, r) => cut.SectorLook(r.Min.X, r.Min.Y, r.Min.Z, r.Max.X, r.Max.Y, r.Max.Z),
        };
        var spans = SymmetryController.Bounds(grid);
        var drawing = frame.DrawingFor(grid);
        DrawPlane(drawing, spans, cut.Axis, cut.Boundary);
        if (cut.Slab is { } slab) DrawPlane(drawing, spans, cut.Axis, cut.Boundary + slab);
        drawing.Texts.Add((PlaneCorner(spans, cut.Axis, cut.Boundary, top: true), cut.Describe(), Palette.Cyan));
        frame.Summary = cut.Describe() + ". Armour in 8 m sectors: wholly cut sectors hidden, crossed ones ghosted";
        return frame;
    }

    private static float Edge(int cell) => (float)((cell - 0.5) * GridMath.CellSize);

    private static void DrawPlane(GridDrawing drawing, SymmetryController.GridSpans spans, int axis, int boundary)
    {
        var (u, v) = Others(axis);
        var su = spans.Get(u);
        var sv = spans.Get(v);
        var corners = new[] { (su.Min, sv.Min), (su.Max + 1, sv.Min), (su.Max + 1, sv.Max + 1), (su.Min, sv.Max + 1) };
        for (var i = 0; i < 4; i++)
        {
            var (a1, b1) = corners[i];
            var (a2, b2) = corners[(i + 1) % 4];
            drawing.Lines.Add((Point(axis, Edge(boundary), u, Edge(a1), v, Edge(b1)), Point(axis, Edge(boundary), u, Edge(a2), v, Edge(b2)), Palette.Cyan));
        }
    }

    private static Vector3 PlaneCorner(SymmetryController.GridSpans spans, int axis, int boundary, bool top)
    {
        var (u, v) = Others(axis);
        var su = spans.Get(u);
        var sv = spans.Get(v);
        var mu = (su.Min + su.Max + 1) / 2;
        return Point(axis, Edge(boundary), u, Edge(mu), v, Edge(top ? sv.Max + 2 : sv.Min - 1));
    }

    private static (int U, int V) Others(int axis) => axis switch { 0 => (2, 1), 1 => (0, 2), _ => (0, 1) };

    private static Vector3 Point(int axisA, float a, int axisB, float b, int axisC, float c)
    {
        var p = new float[3];
        p[axisA] = a;
        p[axisB] = b;
        p[axisC] = c;
        return new Vector3(p[0], p[1], p[2]);
    }
}

internal sealed partial class InspectTools
{
    private const int SectionStepLarge = 4; // 1 m

    /// <summary>
    /// Section view on the looked-at grid along the axis you face: the plane goes through your position (or the
    /// grid's middle when you are outside it) and the half between you and the plane is hidden.
    /// </summary>
    public string ToggleSection()
    {
        if (_overlays.Current is SectionOverlay) return _overlays.Stop();
        _overlays.RequireAvailable();
        var target = _context.RequireTarget(out var grid);
        var cut = CutFromCamera(grid, target.WorldTransform, slab: null);
        return _overlays.Start(new SectionOverlay(grid, cut)) + ". Ctrl+Alt+= / - move it while it is on";
    }

    internal string SectionFor(CubeGridComponent grid, int axis, int boundary, int side, int? slab) =>
        _overlays.Start(new SectionOverlay(grid, new SectionCut(axis, boundary, side, slab)));

    private SectionCut CutFromCamera(CubeGridComponent grid, WorldTransform gridTransform, int? slab)
    {
        var forward = _context.CameraForward() ?? throw new InvalidOperationException("Camera direction is unavailable");
        var local = WorldTransform.TransformDirectionInv(new Vector3D(forward), gridTransform);
        var (axis, sign) = Nudge.FacingAxis(local.X, local.Y, local.Z);
        var span = SymmetryController.Bounds(grid).Get(axis);
        int boundary;
        try
        {
            var cell = _context.PlayerCell(gridTransform);
            var at = axis == 0 ? cell.X : axis == 1 ? cell.Y : cell.Z;
            boundary = at >= span.Min && at <= span.Max ? at : (span.Min + span.Max + 1) / 2;
        }
        catch (InvalidOperationException)
        {
            boundary = (span.Min + span.Max + 1) / 2;
        }
        // Looking along +axis puts you on the - side: hide the - side (between you and the plane).
        return new SectionCut(axis, boundary, sign > 0 ? -1 : +1, slab);
    }

    private SectionOverlay RequireSection() =>
        _overlays.CurrentAs<SectionOverlay>() ?? throw new InvalidOperationException("Section view is off. Turn it on first");

    /// <summary>Moves the cut by <paramref name="cells"/> (0.25 m each; positive is +axis).</summary>
    public string MoveSection(int cells)
    {
        var section = RequireSection();
        section.Set(section.Cut.Moved(cells));
        return _overlays.Refresh();
    }

    /// <summary>For the nudge hotkeys: moves the cut while section view is on, else null.</summary>
    public string? TryNudgeSection(int halfCellsAway)
    {
        if (_overlays.Current is not SectionOverlay section || !section.Root.TryGetTarget(out var grid)) return null;
        // "Away" is the way you face along the cut's axis. Nudge steps are ½ or 1 cell; the cut moves 1 cell or 1 m.
        var away = 1;
        if (_context.CameraForward() is { } forward)
        {
            var local = WorldTransform.TransformDirectionInv(new Vector3D(forward),
                Keen.VRage.Core.Game.Data.EntityTransformFunctions.GetWorldTransform(grid.Entity.Data));
            var along = section.Cut.Axis == 0 ? local.X : section.Cut.Axis == 1 ? local.Y : local.Z;
            away = along < 0 ? -1 : 1;
        }
        var cells = Math.Abs(halfCellsAway) >= 2 ? SectionStepLarge : 1;
        return MoveSection(Math.Sign(halfCellsAway) * away * cells);
    }

    public string FlipSection()
    {
        var section = RequireSection();
        section.Set(section.Cut.Flipped());
        return _overlays.Refresh();
    }

    /// <summary>Switches between a cut and a one-deck slab (2.5 m, starting at the cut).</summary>
    public string ToggleSlab()
    {
        var section = RequireSection();
        section.Set(section.Cut.WithSlab(section.Cut.Slab is null ? SectionCut.DefaultSlab : null));
        return _overlays.Refresh();
    }

    /// <summary>Re-aims the cut along the axis you now face, through your position.</summary>
    public string SectionFromCamera()
    {
        var section = RequireSection();
        var target = _context.RequireTarget(out var grid);
        if (!section.Root.TryGetTarget(out var root) || !ReferenceEquals(root, grid))
            throw new InvalidOperationException("Look at the grid the section view is on");
        section.Set(CutFromCamera(grid, target.WorldTransform, section.Cut.Slab));
        return _overlays.Refresh();
    }

    public string DescribeSection() => _overlays.CurrentAs<SectionOverlay>()?.Cut.Describe() ?? "Section view is off";
}
