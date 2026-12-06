using System.Collections.Generic;
using System.Globalization;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// Leak finder: from where you stood when you turned it on, floods the empty cells of the target grid. If the space
/// reaches the outside, the grid is ghosted, the shortest path out is drawn and the gap (the cell the path squeezes
/// through) is outlined red. Recomputes when blocks change, so closing the gap makes the line disappear.
/// </summary>
internal sealed class LeakOverlay : Overlay
{
    private const int MaxCells = 4_000_000; // same budget as Symmetry to CoR

    public LeakOverlay(CubeGridComponent root, Vector3I start) : base(root) => Start = start;

    public Vector3I Start { get; }
    public override string Name => "Leak finder";
    public override bool IncludeGroup => false;

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var spans = SymmetryController.Bounds(grid);
        var storage = grid.CubeBlockStorage;
        var result = RoomFill.FindLeak((Start.X, Start.Y, Start.Z), (spans.X.Min, spans.Y.Min, spans.Z.Min), (spans.X.Max, spans.Y.Max, spans.Z.Max),
            (x, y, z) => storage.IsPositionEmpty(new Vector3I(x, y, z)), MaxCells);
        if (result.Status != RoomStatus.Open)
        {
            return new OverlayFrame
            {
                Issues = result.Status == RoomStatus.Enclosed ? 0 : null,
                Summary = result.Status switch
                {
                    RoomStatus.Enclosed => string.Format(CultureInfo.InvariantCulture, "Sealed: no way out from here ({0:N0} cells, {1:0.#} m³)",
                        result.Cells, result.Cells * GridMath.CellSize * GridMath.CellSize * GridMath.CellSize),
                    RoomStatus.StartBlocked => "Stand in an empty space inside the room, then turn the leak finder on again",
                    _ => "The space is too large to check (over " + MaxCells.ToString("N0", CultureInfo.InvariantCulture) + " cells)",
                },
            };
        }
        var frame = new OverlayFrame { BlockLook = _ => Look.Ghost, SectorLook = (_, _) => Look.Ghost, Issues = 1 };
        var drawing = frame.DrawingFor(grid);
        var c = (float)GridMath.CellSize;
        Vector3 Centre((int X, int Y, int Z) cell) => new(cell.X * c, cell.Y * c, cell.Z * c);
        for (var i = 0; i + 1 < result.Path.Count; i++)
            drawing.Lines.Add((Centre(result.Path[i]), Centre(result.Path[i + 1]), Palette.Cyan));
        drawing.Boxes.Add((new BoundingBoxI(new Vector3I(Start.X, Start.Y, Start.Z), new Vector3I(Start.X, Start.Y, Start.Z)), Palette.Green, 2f));
        if (result.Gap >= 0)
        {
            var (gx, gy, gz) = result.Path[result.Gap];
            var gap = new Vector3I(gx, gy, gz);
            drawing.Boxes.Add((new BoundingBoxI(gap, gap), Palette.Red, 4f));
            drawing.Texts.Add((Centre((gx, gy + 2, gz)), "Leak", Palette.Red));
            frame.Summary = string.Format(CultureInfo.InvariantCulture, "Leak: the space reaches the outside; gap outlined red ({0} cells from you, cyan line)",
                result.Gap);
        }
        else
        {
            frame.Summary = "The space is open to the outside along the cyan line (no narrow gap: an open side)";
        }
        return frame;
    }
}

internal sealed partial class InspectTools
{
    /// <summary>Leak finder from your position on the looked-at grid.</summary>
    public string ToggleLeak()
    {
        if (_overlays.Current is LeakOverlay) return _overlays.Stop();
        _overlays.RequireAvailable();
        var target = _context.RequireTarget(out var grid);
        return _overlays.Start(new LeakOverlay(grid, _context.PlayerCell(target.WorldTransform)));
    }

    internal string LeakFor(CubeGridComponent grid, Vector3I start) => _overlays.Start(new LeakOverlay(grid, start));
}
