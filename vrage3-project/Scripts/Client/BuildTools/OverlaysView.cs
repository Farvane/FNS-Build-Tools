// FNS Build Tools (vanilla mod): section view and asymmetry finder. Ports of the plugin's SectionOverlay.cs and
// AsymmetryController.cs.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Section view: hides whole blocks past a plane; the slab keeps one 2.5 m deck.</summary>
internal sealed class SectionOverlay : Overlay
{
    private SectionCut _cut;

    /// <summary>
    /// Cuts along the axis you face: the plane goes through your position (or the grid's middle when you are outside it)
    /// and the half between you and the plane is hidden.
    /// </summary>
    public SectionOverlay(GridRef root)
        : base(root)
    {
        _cut = CutFromCamera(root, null);
    }

    public override string Name => "Section view";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Cyan, "Where the ship is cut. Adjust it: radial, Inspect, Section view"),
    };

    public override bool IncludeGroup => false;

    public void Flip() => _cut = _cut.Flipped();

    public void ToggleSlab() => _cut = _cut.WithSlab(_cut.Slab == null ? SectionCut.DefaultSlab : null);

    /// <summary>Takes the axis and position you face now, keeping the slab.</summary>
    public void Reaim() => _cut = CutFromCamera(Root, _cut.Slab);

    /// <summary>Moves the cut the way you face (or against it).</summary>
    public void Move(int cells)
    {
        int away = 1;
        if (BtGame.Camera() is { } camera)
        {
            Vector3D local = LookDirection(camera, Root);
            double along = _cut.Axis == 0 ? local.X : _cut.Axis == 1 ? local.Y : local.Z;
            away = along < 0 ? -1 : 1;
        }

        _cut = _cut.Moved(cells * away);
    }

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        SectionCut cut = _cut;
        GridRef grid = grids[0];
        var frame = new OverlayFrame
        {
            BlockLook = block =>
            {
                CellBox b = BlockInfo.Box(block);
                return cut.BlockLook(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ);
            },
            SectorLook = r => cut.SectorLook(r.Min.X, r.Min.Y, r.Min.Z, r.Max.X, r.Max.Y, r.Max.Z),
            Summary = cut.Describe() + ". Armor is cut in 8 m pieces, so some shows as see-through",
        };
        GridSpans spans = grid.Bounds();
        DrawPlane(frame, grid, spans, cut.Axis, cut.Boundary);
        if (cut.Slab is { } slab)
            DrawPlane(frame, grid, spans, cut.Axis, cut.Boundary + slab);

        (int u, int v) = Others(cut.Axis);
        CellSpan su = spans.Get(u), sv = spans.Get(v);
        frame.Texts.Add((grid, Point(cut.Axis, cut.Boundary - 0.5, u, (su.Min + su.Max) / 2.0, v, sv.Max + 1.5), cut.Describe(), Palette.Cyan));
        return frame;
    }

    private static Vector3D LookDirection(WorldTransform camera, GridRef grid) =>
        WorldTransform.TransformDirectionInv(new Vector3D(Vector3.Transform(new Vector3(0, 0, -1), camera.Orientation)), grid.Transform);

    private static SectionCut CutFromCamera(GridRef grid, int? slab)
    {
        WorldTransform camera = BtGame.Camera() ?? throw new InvalidOperationException("Camera direction is unavailable");
        Vector3D local = LookDirection(camera, grid);
        (int axis, int sign) = Nudge.FacingAxis(local.X, local.Y, local.Z);
        CellSpan span = grid.Bounds().Get(axis);
        int boundary = (span.Min + span.Max + 1) / 2;
        try
        {
            Vector3I cell = BtGame.PlayerCell(grid);
            int at = axis == 0 ? cell.X : axis == 1 ? cell.Y : cell.Z;
            if (at >= span.Min && at <= span.Max)
                boundary = at;
        }
        catch (InvalidOperationException)
        {
            // No character (spectator): the grid's middle.
        }

        // Looking along +axis puts you on the - side: hide the - side (between you and the plane).
        return new SectionCut(axis, boundary, sign > 0 ? -1 : +1, slab);
    }

    private static void DrawPlane(OverlayFrame frame, GridRef grid, GridSpans spans, int axis, int boundary)
    {
        (int u, int v) = Others(axis);
        CellSpan su = spans.Get(u), sv = spans.Get(v);
        double[] us = { su.Min - 0.5, su.Max + 0.5, su.Max + 0.5, su.Min - 0.5 };
        double[] vs = { sv.Min - 0.5, sv.Min - 0.5, sv.Max + 0.5, sv.Max + 0.5 };
        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) % 4;
            frame.Lines.Add((grid, Point(axis, boundary - 0.5, u, us[i], v, vs[i]), Point(axis, boundary - 0.5, u, us[j], v, vs[j]), Palette.Cyan));
        }
    }

    // A grid-local point in cells from three (axis, value) pairs.
    private static Vector3D Point(int axisA, double a, int axisB, double b, int axisC, double c)
    {
        double x = 0, y = 0, z = 0;
        Set(axisA, a);
        Set(axisB, b);
        Set(axisC, c);
        return new Vector3D(x, y, z);

        void Set(int axis, double value)
        {
            if (axis == 0)
                x = value;
            else if (axis == 1)
                y = value;
            else
                z = value;
        }
    }

    private static (int U, int V) Others(int axis) => axis == 0 ? (2, 1) : axis == 1 ? (0, 2) : (0, 1);
}

/// <summary>Asymmetry finder: blocks without a mirror across the grid's symmetry planes. A left/right block's counterpart counts as its mirror.</summary>
internal sealed class AsymmetryOverlay : Overlay
{
    private int?[] _planes = new int?[3];
    private DateTime _scanned;

    public AsymmetryOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Asymmetry finder";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Red, "No mirror block"),
        (Palette.Yellow, "Mirror is a different block"),
        (Palette.Magenta, "Mirror has different paint"),
        (Palette.Behind, "Where the mirror block should be"),
    };

    public override bool IncludeGroup => false;

    /// <summary>Also follows the planes and repaints (paint does not bump the grid version).</summary>
    public override void Poll()
    {
        int?[] now = Root.Planes();
        Dirty |= now[0] != _planes[0] || now[1] != _planes[1] || now[2] != _planes[2] || DateTime.UtcNow - _scanned > TimeSpan.FromSeconds(3);
    }

    /// <summary>Every issue on a grid, with the block list the issues index.</summary>
    public static (List<object> Blocks, List<AsymmetryIssue> Issues) Find(GridRef grid, int?[] planes)
    {
        if (planes[0] == null && planes[1] == null && planes[2] == null)
            throw new InvalidOperationException("No symmetry planes on this grid. Set some first (Symmetry ring)");

        List<object> blocks = grid.Blocks();
        var boxes = new List<CellBox>(blocks.Count);
        var types = new List<object?>(blocks.Count);
        var paints = new List<object?>(blocks.Count);
        foreach (object block in blocks)
        {
            boxes.Add(BlockInfo.Box(block));
            types.Add(Rf.Get(block, "Definition"));
            paints.Add(Rf.Get(block, "Color"));
        }

        return (blocks, Asymmetry.Find(boxes, types, paints, planes, i => BlockCatalog.Session.MirrorDefinition(blocks[i])));
    }

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        _planes = grid.Planes();
        _scanned = DateTime.UtcNow;
        (List<object> blocks, List<AsymmetryIssue> issues) = Find(grid, _planes);
        var flagged = new Dictionary<int, AsymmetryKind>();
        var ghosts = new HashSet<CellBox>();
        foreach (AsymmetryIssue issue in issues)
        {
            flagged.TryAdd(issue.Block, issue.Kind);
            if (issue.Kind == AsymmetryKind.Missing)
                ghosts.Add(issue.Expected);
        }

        var frame = new OverlayFrame { Issues = flagged.Count };
        int missing = 0, different = 0, paint = 0;
        foreach (KeyValuePair<int, AsymmetryKind> f in flagged)
        {
            ColorSRGB color = f.Value == AsymmetryKind.Missing ? Palette.Red : f.Value == AsymmetryKind.DifferentBlock ? Palette.Yellow : Palette.Magenta;
            if (f.Value == AsymmetryKind.Missing)
                missing++;
            else if (f.Value == AsymmetryKind.DifferentBlock)
                different++;
            else
                paint++;

            frame.Boxes.Add((grid, BlockInfo.Box(blocks[f.Key]), color, 3f));
        }

        foreach (CellBox ghost in ghosts)
            frame.Boxes.Add((grid, ghost, Palette.Behind, 1.5f));

        var active = new List<string>();
        for (int a = 0; a < 3; a++)
            if (_planes[a] != null)
                active.Add("XYZ"[a].ToString());

        string across = string.Join("/", active);
        frame.Summary = flagged.Count == 0
            ? "symmetric across " + across + ", every block has its mirror"
            : string.Format(CultureInfo.InvariantCulture, "across {0}: {1} without a mirror (red), {2} different block (yellow), {3} different paint (magenta)",
                across, missing, different, paint);
        return frame;
    }
}
