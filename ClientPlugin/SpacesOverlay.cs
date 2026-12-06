using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools;

/// <summary>
/// Rooms: every enclosed space of the target grid (open cells not connected to the outside), outlined with its
/// volume and size. Closed doors count as walls. Heavy (samples every cell), so it refreshes on request only.
/// </summary>
internal sealed class RoomsOverlay : Overlay
{
    internal const long MaxVolume = 32_000_000;
    private const int MinRoomCells = 64; // 1 m³
    private const int MaxLabelled = 40;

    public RoomsOverlay(CubeGridComponent root) : base(root) { }

    public override string Name => "Rooms";
    public override bool IncludeGroup => false;
    public override bool RecomputeOnChange => false;

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var spans = SymmetryController.Bounds(grid);
        var storage = grid.CubeBlockStorage;
        var open = OpenGrid.Sample((spans.X.Min, spans.Y.Min, spans.Z.Min), (spans.X.Max, spans.Y.Max, spans.Z.Max), 1,
            (x, y, z) => storage.IsPositionEmpty(new Vector3I(x, y, z)), MaxVolume);
        if (open is null) return new OverlayFrame { Summary = "The grid is too large to map rooms (over " + MaxVolume.ToString("N0", CultureInfo.InvariantCulture) + " cells in its bounds)" };
        var result = Spaces.Rooms(open, MinRoomCells);
        var frame = new OverlayFrame { BlockLook = _ => Look.Ghost, SectorLook = (_, _) => Look.Ghost };
        var drawing = frame.DrawingFor(grid);
        var c = GridMath.CellSize;
        var cubic = c * c * c;
        for (var i = 0; i < result.Rooms.Count && i < MaxLabelled; i++)
        {
            var room = result.Rooms[i];
            var b = room.Bounds;
            var color = Palette.Networks[i % Palette.Networks.Length];
            drawing.Boxes.Add((new BoundingBoxI(new Vector3I(b.MinX, b.MinY, b.MinZ), new Vector3I(b.MaxX, b.MaxY, b.MaxZ)), color, 2f));
            var (sx, sy, sz) = ((b.MaxX - b.MinX + 1) * c, (b.MaxY - b.MinY + 1) * c, (b.MaxZ - b.MinZ + 1) * c);
            drawing.Texts.Add((new Vector3((float)((room.Seed.X + 0.5) * c), (float)((room.Seed.Y + 0.5) * c), (float)((room.Seed.Z + 0.5) * c)),
                string.Format(CultureInfo.InvariantCulture, "Room {0}: {1:0.#} m³ ({2:0.##} × {3:0.##} × {4:0.##} m)", i + 1, room.Cells * cubic, sx, sy, sz), color));
        }
        var total = result.Rooms.Sum(r => (double)r.Cells) * cubic;
        frame.Summary = result.Rooms.Count == 0
            ? "No enclosed rooms: every space connects to the outside (doors closed count as walls)"
            : string.Format(CultureInfo.InvariantCulture, "{0} enclosed room{1}, {2:0.#} m³ in all; largest {3:0.#} m³{4}{5}",
                result.Rooms.Count, result.Rooms.Count == 1 ? "" : "s", total, result.Rooms[0].Cells * cubic,
                result.Rooms.Count > MaxLabelled ? "; " + MaxLabelled + " largest labelled" : "",
                result.Pockets > 0 ? "; " + result.Pockets + " pockets under 1 m³ ignored" : "");
        return frame;
    }
}

/// <summary>
/// Engineer access: from where you stand, where an engineer fits (a body 0.75 × 0.75 × 1.75 m along any grid axis,
/// through open cells and doors) and which functional blocks are then within tool reach. Blocks out of reach pulse
/// red. Heavy, so it refreshes on request only.
/// </summary>
internal sealed class AccessOverlay : Overlay
{
    internal const int BodyWidth = 3;
    internal const int BodyHeight = 7;
    private const int MaxPositions = 6_000_000;

    public AccessOverlay(CubeGridComponent root, Vector3I start) : base(root) => Start = start;

    public Vector3I Start { get; }
    public override string Name => "Engineer access";
    public override bool IncludeGroup => false;
    public override bool RecomputeOnChange => false;

    /// <summary>Tool reach in cells: the longest MaxInteractionDistance of the hand tools (welder, grinder), 2 m if none.</summary>
    internal static int ReachCells()
    {
        var reach = 2f;
        try
        {
            var tools = Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<IntegrityToolDefinition>()
                .Where(t => !t.IsAreaTool && t.MaxInteractionDistance > 0).Select(t => t.MaxInteractionDistance).ToList();
            if (tools.Count > 0) reach = tools.Max();
        }
        catch (Exception error)
        {
            Diag.Failed("Tool reach", error);
        }
        return Math.Max(1, (int)Math.Floor(reach / GridMath.CellSize));
    }

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var spans = SymmetryController.Bounds(grid);
        var storage = grid.CubeBlockStorage;
        var blocks = BlockCatalog.AllBlocks(grid);
        // Doors (and hatches) are walked through: their cells count as open.
        var doorCells = new HashSet<(int, int, int)>();
        foreach (var block in blocks)
        {
            if (!BlockParts.Components(block.Entity).Any(c => c.GetType().Name.Contains("Door", StringComparison.Ordinal))) continue;
            var b = block.AABB;
            for (var x = b.Min.X; x <= b.Max.X; x++)
            for (var y = b.Min.Y; y <= b.Max.Y; y++)
            for (var z = b.Min.Z; z <= b.Max.Z; z++)
                doorCells.Add((x, y, z));
        }
        var open = OpenGrid.Sample((spans.X.Min, spans.Y.Min, spans.Z.Min), (spans.X.Max, spans.Y.Max, spans.Z.Max), BodyHeight + 1,
            (x, y, z) => storage.IsPositionEmpty(new Vector3I(x, y, z)) || doorCells.Contains((x, y, z)), RoomsOverlay.MaxVolume);
        if (open is null) return new OverlayFrame { Summary = "The grid is too large to check access (over " + RoomsOverlay.MaxVolume.ToString("N0", CultureInfo.InvariantCulture) + " cells)" };
        var result = Spaces.Reach(open, (Start.X, Start.Y, Start.Z), BodyWidth, BodyHeight, MaxPositions);
        if (!result.StartFits) return new OverlayFrame { Summary = "No room for an engineer where you stand; step into open space and refresh" };
        var reach = ReachCells();
        var unreachable = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
        var functional = 0;
        foreach (var block in blocks)
        {
            if (block is not FunctionalBlockComponent) continue;
            functional++;
            if (!result.Reaches(BlockCatalog.Box(block.AABB), reach)) unreachable.Add(block);
        }
        var frame = new OverlayFrame
        {
            BlockLook = block => unreachable.Contains(block) ? Look.Normal : block is FunctionalBlockComponent ? Look.Normal : Look.Ghost,
            SectorLook = (_, _) => Look.Ghost,
            Issues = unreachable.Count,
        };
        var drawing = frame.DrawingFor(grid);
        drawing.Boxes.Add((new BoundingBoxI(Start, Start), Palette.Green, 2f));
        foreach (var block in unreachable)
        {
            if (block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable target) frame.Highlights.Add((target, Palette.Pulse(Palette.Red)));
            else drawing.Boxes.Add((block.AABB, Palette.Red, 3f));
        }
        frame.Summary = string.Format(CultureInfo.InvariantCulture, "From here an engineer reaches {0} of {1} functional blocks (tool reach {2:0.##} m){3}{4}{5}",
            functional - unreachable.Count, functional, reach * GridMath.CellSize,
            unreachable.Count > 0 ? "; " + unreachable.Count + " out of reach (red): " + BlockFilter.Summarize(unreachable.Select(BlockCatalog.NameOf).ToList()).Split(": ", 2).Last() : "",
            result.OpenToOutside ? ". Your space opens to the outside, so outside the hull counts" : "",
            result.Truncated ? ". Search stopped early (very large space)" : "");
        return frame;
    }
}

internal sealed partial class InspectTools
{
    public string ToggleRooms() => Toggle(grid => new RoomsOverlay(grid));

    internal string RoomsFor(CubeGridComponent grid) => _overlays.Start(new RoomsOverlay(grid));

    /// <summary>Engineer access from your position on the looked-at grid.</summary>
    public string ToggleAccess()
    {
        if (_overlays.Current is AccessOverlay) return _overlays.Stop();
        _overlays.RequireAvailable();
        var target = _context.RequireTarget(out var grid);
        return _overlays.Start(new AccessOverlay(grid, _context.PlayerCell(target.WorldTransform)));
    }

    internal string AccessFor(CubeGridComponent grid, Vector3I start) => _overlays.Start(new AccessOverlay(grid, start));

    /// <summary>Recomputes the running overlay (Rooms and Access refresh only on request).</summary>
    public string RefreshOverlay() => _overlays.Refresh();
}
