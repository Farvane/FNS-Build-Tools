// FNS Build Tools (vanilla mod): split preview, weak points, leak finder, rooms and engineer access. Ports of the plugin's
// SplitOverlay.cs, LeakOverlay.cs and SpacesOverlay.cs; the searches are Shared/SplitAnalysis.cs, RoomFill.cs and Spaces.cs.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools.Mod;

/// <summary>
/// Block contact graph of one grid: two blocks touch where a cell one occupies faces a cell the other occupies, and both
/// faces have a mount point there (CubeBlockDefinition.IsMountPointAvailable). If mount checking proves unusable in this
/// game build (40 contacts but never a mount, or an error), it falls back to plain face contact and says so.
/// </summary>
internal sealed class BlockContacts
{
    private static readonly List<(Vector3I Step, Base6Directions.Direction Dir, Base6Directions.Direction Back)> Faces =
        new List<(Vector3I, Base6Directions.Direction, Base6Directions.Direction)>
        {
            (new Vector3I(1, 0, 0), Base6Directions.Direction.Right, Base6Directions.Direction.Left),
            (new Vector3I(-1, 0, 0), Base6Directions.Direction.Left, Base6Directions.Direction.Right),
            (new Vector3I(0, 1, 0), Base6Directions.Direction.Up, Base6Directions.Direction.Down),
            (new Vector3I(0, -1, 0), Base6Directions.Direction.Down, Base6Directions.Direction.Up),
            (new Vector3I(0, 0, 1), Base6Directions.Direction.Backward, Base6Directions.Direction.Forward),
            (new Vector3I(0, 0, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Backward),
        };

    private readonly Dictionary<object, int> _index = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
    private readonly List<object> _blocks = new List<object>();
    private readonly List<object> _definitions = new List<object>();
    private readonly List<RelativeTransform> _transforms = new List<RelativeTransform>();
    private readonly Dictionary<int, int[]> _neighbours = new Dictionary<int, int[]>();
    private readonly Func<Vector3I, object?> _at;
    private Func<object, Vector3I, Base6Directions.Direction, RelativeTransform, bool>? _mount;
    private int _contacts;
    private int _mounted;

    public BlockContacts(GridRef grid)
    {
        Version = grid.Version;
        _at = grid.BlockAtTest();
        try
        {
            Type definition = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinition", BtGame.Sim);
            MethodInfo method = BtGame.Method(definition, "IsMountPointAvailable", typeof(Vector3I), typeof(Base6Directions.Direction), typeof(RelativeTransform));
            Type group = Nullable.GetUnderlyingType(method.ReturnType) ?? throw new MissingMemberException(definition.Name, "IsMountPointAvailable");
            _mount = (Func<object, Vector3I, Base6Directions.Direction, RelativeTransform, bool>)typeof(BlockContacts)
                .GetMethod(nameof(Bind), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(definition, group).Invoke(null, new object[] { method })!;
        }
        catch (Exception error)
        {
            GiveUpOnMounts(error.GetType().Name + ": " + error.Message);
        }
    }

    public int Version { get; }

    public string Rule => _mount != null ? "mount points checked" : "face contact (mount points not checked)";

    public List<object> Blocks => _blocks;

    public int IndexOf(object block)
    {
        if (_index.TryGetValue(block, out int i))
            return i;

        i = _blocks.Count;
        _blocks.Add(block);
        _definitions.Add(BlockInfo.DefinitionOf(block));
        _transforms.Add(BlockInfo.EntityOf(block).Data.Get<RelativeTransform>());
        _index[block] = i;
        return i;
    }

    public int[] Neighbours(int i)
    {
        if (_neighbours.TryGetValue(i, out int[]? cached))
            return cached;

        object block = _blocks[i];
        CellBox box = BlockInfo.Box(block);
        var found = new HashSet<int>();
        foreach ((Vector3I step, Base6Directions.Direction dir, Base6Directions.Direction back) in Faces)
        {
            int x0 = step.X > 0 ? box.MaxX : box.MinX, x1 = step.X < 0 ? box.MinX : box.MaxX;
            int y0 = step.Y > 0 ? box.MaxY : box.MinY, y1 = step.Y < 0 ? box.MinY : box.MaxY;
            int z0 = step.Z > 0 ? box.MaxZ : box.MinZ, z1 = step.Z < 0 ? box.MinZ : box.MaxZ;
            for (int x = x0; x <= x1; x++)
            {
                for (int y = y0; y <= y1; y++)
                {
                    for (int z = z0; z <= z1; z++)
                    {
                        var inside = new Vector3I(x, y, z);
                        if (!ReferenceEquals(_at(inside), block))
                            continue; // the block does not fill this face cell

                        Vector3I outside = inside + step;
                        object? other = _at(outside);
                        if (other == null || ReferenceEquals(other, block))
                            continue;

                        int j = IndexOf(other);
                        if (found.Contains(j))
                            continue;

                        if (_mount != null)
                        {
                            _contacts++;
                            if (!Mounted(i, inside, dir) || !Mounted(j, outside, back))
                                continue;

                            _mounted++;
                        }

                        found.Add(j);
                    }
                }
            }
        }

        if (_mount != null && _contacts >= 40 && _mounted == 0)
        {
            GiveUpOnMounts("no mount in " + _contacts + " contacts");
            _neighbours.Clear();
            return Neighbours(i);
        }

        int[] result = found.ToArray();
        _neighbours[i] = result;
        return result;
    }

    private bool Mounted(int block, Vector3I cell, Base6Directions.Direction direction)
    {
        try
        {
            return _mount == null || _mount(_definitions[block], cell, direction, _transforms[block]);
        }
        catch (Exception error)
        {
            GiveUpOnMounts(error.GetType().Name + ": " + error.Message);
            return true;
        }
    }

    private void GiveUpOnMounts(string why)
    {
        _mount = null;
        Fns.ModUi.FnsUi.Session.LogOnce("mounts", "Split preview: mount point check unusable (" + why + "); using face contact");
    }

    // A typed call without boxing: the game's method returns a nullable Game2 struct, which only a generic can name here.
    private static Func<object, Vector3I, Base6Directions.Direction, RelativeTransform, bool> Bind<TDefinition, TGroup>(MethodInfo method)
        where TDefinition : class
        where TGroup : struct
    {
        var call = (Func<TDefinition, Vector3I, Base6Directions.Direction, RelativeTransform, TGroup?>)Delegate.CreateDelegate(
            typeof(Func<TDefinition, Vector3I, Base6Directions.Direction, RelativeTransform, TGroup?>), method);
        return (definition, cell, direction, transform) => call((TDefinition)definition, cell, direction, transform).HasValue;
    }
}

/// <summary>
/// Split preview: aim at a block to see what would come loose if it went. Loose pieces are red, the aimed block yellow.
/// Live: follows the aim on the grid it started on.
/// </summary>
internal sealed class SplitOverlay : Overlay
{
    private const int Budget = 250_000;
    private const int MaxOutlinedBlocks = 400;

    private readonly bool _follow;
    private object _block;
    private BlockContacts? _contacts;

    /// <param name="follow">Follow the aim, or keep <paramref name="block"/> fixed (self-test).</param>
    public SplitOverlay(GridRef root, object block, bool follow)
        : base(root)
    {
        _block = block;
        _follow = follow;
    }

    public override string Name => "Split preview";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Yellow, "The block you aim at"),
        (Palette.Red, "Falls off if that block goes"),
        (Palette.Orange, "Outline of a whole loose piece"),
    };

    public override bool IncludeGroup => false;

    public override void Poll()
    {
        // Only this grid is tested: scanning every grid four times a second is not worth it.
        if (!_follow || BtGame.Camera() is not { } camera)
            return;

        Vector3D from = camera.Position;
        Vector3D to = from + new Vector3D(Vector3.Transform(new Vector3(0, 0, -1), camera.Orientation)) * 60;
        if (Root.Raycast(from, to) is { } hit && Root.BlockAtTest()(hit.Cell) is { } aimed && !ReferenceEquals(aimed, _block))
        {
            _block = aimed;
            Dirty = true;
        }
    }

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        var frame = new OverlayFrame();
        if (Rf.TryGetValue(_block, "IsDestroyed") is true || !ReferenceEquals(Rf.TryGetValue(_block, "Grid"), grid.Grid))
        {
            frame.Summary = "aim at a block of this grid";
            return frame;
        }

        if (_contacts == null || _contacts.Version != grid.Version)
            _contacts = new BlockContacts(grid);

        BlockContacts contacts = _contacts;
        int removed = contacts.IndexOf(_block);
        SplitResult result = SplitAnalysis.Detached(removed, contacts.Neighbours(removed), contacts.Neighbours, Budget);
        frame.Boxes.Add((grid, BlockInfo.Box(_block), Palette.Yellow, 3f));
        string name = BlockInfo.TypeName(_block);
        string rule = " (" + contacts.Rule + ")";
        if (result.Status == SplitStatus.Holds)
        {
            frame.Summary = "removing " + name + " leaves the grid whole" + rule;
            return frame;
        }

        if (result.Status == SplitStatus.TooLarge)
        {
            frame.Summary = "removing " + name + " would cut the grid into large parts; too big to outline" + rule;
            return frame;
        }

        int loose = 0;
        foreach (IReadOnlyList<int> piece in result.Pieces)
        {
            BoundingBoxI bounds = BoundingBoxI.CreateInvalid();
            foreach (int i in piece)
            {
                object block = contacts.Blocks[i];
                BoundingBoxI aabb = BtGame.Aabb(block);
                bounds.Include(in aabb);
                if (loose++ < MaxOutlinedBlocks)
                    frame.Boxes.Add((grid, BtGame.ToCellBox(aabb), Palette.Red, 2f));

                if (BlockInfo.HasModel(block))
                    frame.Highlights.Add((block, Palette.Red, true));
            }

            if (piece.Count > 1)
                frame.Boxes.Add((grid, BtGame.ToCellBox(bounds), Palette.Orange, 1.5f));
        }

        frame.Summary = "removing " + name + " would drop " + loose + " block" + (loose == 1 ? string.Empty : "s") + " in " + result.Pieces.Count +
            " piece" + (result.Pieces.Count == 1 ? string.Empty : "s") + rule;
        return frame;
    }
}

/// <summary>Weak points: blocks that alone hold a section of the grid on, outlined orange with how many blocks they hold.</summary>
internal sealed class WeakPointsOverlay : Overlay
{
    private const int MaxBlocks = 25_000;
    private const int MinHolds = 4;
    private const int MaxShown = 60;

    public WeakPointsOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Weak points";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Orange, "Holds this many other blocks on by itself"),
    };

    public override bool IncludeGroup => false;

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        var frame = new OverlayFrame();
        int count = grid.BlockCount;
        if (count > MaxBlocks)
        {
            frame.Summary = "too many blocks to check (" + count + "; up to " + MaxBlocks + "). Use the split preview on suspect blocks";
            return frame;
        }

        var contacts = new BlockContacts(grid);
        foreach (object block in grid.Blocks())
            contacts.IndexOf(block);

        var weak = new List<(int Block, int Holds)>();
        foreach ((int Block, int Holds) w in SplitAnalysis.WeakPoints(contacts.Blocks.Count, contacts.Neighbours))
            if (w.Holds >= MinHolds)
                weak.Add(w);

        foreach ((int i, int holds) in weak.Take(MaxShown))
        {
            object block = contacts.Blocks[i];
            CellBox box = BlockInfo.Box(block);
            frame.Boxes.Add((grid, box, Palette.Orange, 3f));
            frame.Label(grid, box, "holds " + holds, Palette.Orange);
            if (BlockInfo.HasModel(block))
                frame.Highlights.Add((block, Palette.Orange, false));
        }

        frame.Issues = weak.Count;
        frame.Summary = weak.Count == 0
            ? "no single block holds " + MinHolds + "+ blocks on (" + contacts.Rule + ")"
            : weak.Count + " weak point" + (weak.Count == 1 ? string.Empty : "s") + " holding " + MinHolds + "+ blocks; worst holds " + weak[0].Holds +
              (weak.Count > MaxShown ? "; " + MaxShown + " largest outlined" : string.Empty) + " (" + contacts.Rule + ")";
        return frame;
    }
}

/// <summary>
/// Leak finder: from where you stood when you turned it on, floods the empty cells of the grid. If the space reaches the
/// outside, the shortest path out is drawn and the gap it squeezes through is outlined red.
/// </summary>
internal sealed class LeakOverlay : Overlay
{
    private const int MaxCells = 4_000_000; // same budget as Symmetry to CoR

    private readonly Vector3I _start;

    public LeakOverlay(GridRef root, Vector3I start)
        : base(root) => _start = start;

    public override string Name => "Leak finder";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Green, "Where you stood"),
        (Palette.Cyan, "The way out"),
        (Palette.Red, "The gap"),
    };

    public override bool IncludeGroup => false;

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        GridSpans spans = grid.Bounds();
        LeakResult result = RoomFill.FindLeak((_start.X, _start.Y, _start.Z), (spans.X.Min, spans.Y.Min, spans.Z.Min),
            (spans.X.Max, spans.Y.Max, spans.Z.Max), grid.EmptyTest(), MaxCells);
        if (result.Status != RoomStatus.Open)
        {
            return new OverlayFrame
            {
                Issues = result.Status == RoomStatus.Enclosed ? 0 : null,
                Summary = result.Status == RoomStatus.Enclosed
                    ? string.Format(CultureInfo.InvariantCulture, "sealed, no way out from here ({0:N0} cells, {1:0.#} m³)", result.Cells, result.Cells * Math.Pow(GridMath.CellSize, 3))
                    : result.Status == RoomStatus.StartBlocked
                        ? "stand in an empty space inside the room, then turn the leak finder on again"
                        : "the space is too large to check (over " + MaxCells.ToString("N0", CultureInfo.InvariantCulture) + " cells)",
            };
        }

        OverlayFrame frame = OverlayFrame.Ghosting(_ => false);
        frame.Issues = 1;
        for (int i = 0; i + 1 < result.Path.Count; i++)
            frame.Lines.Add((grid, Centre(result.Path[i]), Centre(result.Path[i + 1]), Palette.Cyan));

        frame.Boxes.Add((grid, new CellBox(_start.X, _start.Y, _start.Z, _start.X, _start.Y, _start.Z), Palette.Green, 2f));
        if (result.Gap < 0)
        {
            frame.Summary = "the space is open to the outside along the cyan line (no narrow gap: an open side)";
            return frame;
        }

        (int x, int y, int z) = result.Path[result.Gap];
        var gap = new CellBox(x, y, z, x, y, z);
        frame.Boxes.Add((grid, gap, Palette.Red, 4f));
        frame.Label(grid, gap, "Leak", Palette.Red);
        frame.Summary = "the space reaches the outside; gap outlined red (" + result.Gap + " cells from you, cyan line)";
        return frame;
    }

    private static Vector3D Centre((int X, int Y, int Z) cell) => new Vector3D(cell.X, cell.Y, cell.Z);
}

/// <summary>Rooms: every enclosed space of the grid, outlined with its volume and size. Closed doors count as walls. Refreshes on request.</summary>
internal sealed class RoomsOverlay : Overlay
{
    public const long MaxVolume = 32_000_000;
    private const int MinRoomCells = 64; // 1 m³
    private const int MaxLabelled = 40;

    public RoomsOverlay(GridRef root)
        : base(root)
    {
    }

    public override string Name => "Rooms";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Network(0), "Each color is one sealed room"),
    };

    public override bool IncludeGroup => false;

    public override bool RecomputeOnChange => false;

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        GridSpans spans = grid.Bounds();
        OpenGrid? open = OpenGrid.Sample((spans.X.Min, spans.Y.Min, spans.Z.Min), (spans.X.Max, spans.Y.Max, spans.Z.Max), 1, grid.EmptyTest(), MaxVolume);
        if (open == null)
            return new OverlayFrame { Summary = "the grid is too large to map (over " + MaxVolume.ToString("N0", CultureInfo.InvariantCulture) + " cells in its bounds)" };

        RoomsResult result = Spaces.Rooms(open, MinRoomCells);
        OverlayFrame frame = OverlayFrame.Ghosting(_ => false);
        double c = GridMath.CellSize, cubic = c * c * c, total = 0;
        for (int i = 0; i < result.Rooms.Count; i++)
        {
            Room room = result.Rooms[i];
            total += room.Cells * cubic;
            if (i >= MaxLabelled)
                continue;

            CellBox b = room.Bounds;
            ColorSRGB color = Palette.Network(i);
            frame.Boxes.Add((grid, b, color, 2f));
            frame.Texts.Add((grid, new Vector3D(room.Seed.X + 0.5, room.Seed.Y + 0.5, room.Seed.Z + 0.5), string.Format(CultureInfo.InvariantCulture,
                "Room {0}: {1:0.#} m³ ({2:0.##} × {3:0.##} × {4:0.##} m)", i + 1, room.Cells * cubic,
                (b.MaxX - b.MinX + 1) * c, (b.MaxY - b.MinY + 1) * c, (b.MaxZ - b.MinZ + 1) * c), color));
        }

        frame.Summary = result.Rooms.Count == 0
            ? "no enclosed rooms, every space connects to the outside (closed doors count as walls)"
            : string.Format(CultureInfo.InvariantCulture, "{0} enclosed room{1}, {2:0.#} m³ in all; largest {3:0.#} m³{4}{5}",
                result.Rooms.Count, result.Rooms.Count == 1 ? string.Empty : "s", total, result.Rooms[0].Cells * cubic,
                result.Rooms.Count > MaxLabelled ? "; " + MaxLabelled + " largest labelled" : string.Empty,
                result.Pockets > 0 ? "; " + result.Pockets + " pockets under 1 m³ ignored" : string.Empty);
        return frame;
    }
}

/// <summary>
/// Engineer access: from where you stand, where an engineer fits (0.75 × 0.75 × 1.75 m along any grid axis, through open
/// cells and doors) and which functional blocks are then within tool reach. The rest pulse red. Refreshes on request.
/// </summary>
internal sealed class AccessOverlay : Overlay
{
    private const int BodyWidth = 3;
    private const int BodyHeight = 7;
    private const int MaxPositions = 6_000_000;

    private readonly Vector3I _start;

    public AccessOverlay(GridRef root, Vector3I start)
        : base(root) => _start = start;

    public override string Name => "Engineer access";

    public override List<(ColorSRGB Color, string Text)> Legend => new List<(ColorSRGB, string)>
    {
        (Palette.Green, "Where you stood"),
        (Palette.Red, "Out of reach from there"),
    };

    public override bool IncludeGroup => false;

    public override bool RecomputeOnChange => false;

    public override OverlayFrame Compute(List<GridRef> grids)
    {
        GridRef grid = grids[0];
        List<object> blocks = grid.Blocks();
        var doors = new HashSet<(int, int, int)>(); // doors (and hatches) are walked through: their cells count as open
        foreach (object block in blocks)
        {
            if (!BlockInfo.Components(BlockInfo.EntityOf(block)).Any(c => c.GetType().Name.IndexOf("Door", StringComparison.Ordinal) >= 0))
                continue;

            CellBox b = BlockInfo.Box(block);
            for (int x = b.MinX; x <= b.MaxX; x++)
                for (int y = b.MinY; y <= b.MaxY; y++)
                    for (int z = b.MinZ; z <= b.MaxZ; z++)
                        doors.Add((x, y, z));
        }

        GridSpans spans = grid.Bounds();
        Func<int, int, int, bool> empty = grid.EmptyTest();
        OpenGrid? open = OpenGrid.Sample((spans.X.Min, spans.Y.Min, spans.Z.Min), (spans.X.Max, spans.Y.Max, spans.Z.Max), BodyHeight + 1,
            (x, y, z) => empty(x, y, z) || doors.Contains((x, y, z)), RoomsOverlay.MaxVolume);
        if (open == null)
            return new OverlayFrame { Summary = "the grid is too large to check (over " + RoomsOverlay.MaxVolume.ToString("N0", CultureInfo.InvariantCulture) + " cells)" };

        AccessResult result = Spaces.Reach(open, (_start.X, _start.Y, _start.Z), BodyWidth, BodyHeight, MaxPositions);
        if (!result.StartFits)
            return new OverlayFrame { Summary = "no room for an engineer where you stand; step into open space and start again" };

        int reach = ReachCells();
        var unreachable = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var names = new List<string>();
        int functional = 0;
        foreach (object block in blocks)
        {
            if (!BlockInfo.IsFunctional(block))
                continue;

            functional++;
            if (result.Reaches(BlockInfo.Box(block), reach))
                continue;

            unreachable.Add(block);
            names.Add(BlockInfo.TypeName(block));
        }

        OverlayFrame frame = OverlayFrame.Ghosting(BlockInfo.IsFunctional);
        frame.Issues = unreachable.Count;
        frame.Boxes.Add((grid, new CellBox(_start.X, _start.Y, _start.Z, _start.X, _start.Y, _start.Z), Palette.Green, 2f));
        foreach (object block in unreachable)
            frame.Mark(grid, block, Palette.Red, pulse: true, thickness: 3f);

        frame.Summary = string.Format(CultureInfo.InvariantCulture, "from here an engineer reaches {0} of {1} functional blocks (tool reach {2:0.##} m){3}{4}{5}",
            functional - unreachable.Count, functional, reach * GridMath.CellSize,
            unreachable.Count > 0 ? "; " + unreachable.Count + " out of reach (red): " + BlockFilter.Types(names) : string.Empty,
            result.OpenToOutside ? ". Your space opens to the outside, so outside the hull counts" : string.Empty,
            result.Truncated ? ". Search stopped early (very large space)" : string.Empty);
        return frame;
    }

    /// <summary>Tool reach in cells: the longest MaxInteractionDistance of the hand tools (welder, grinder), 2 m if none.</summary>
    private static int ReachCells()
    {
        double reach = 0;
        Type? tool = Rf.TypeOrNull("Keen.Game2.Simulation.WorldObjects.Tools.IntegrityToolDefinition", BtGame.Sim);
        if (tool != null)
            foreach (Definition definition in Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<Definition>())
                if (tool.IsInstanceOfType(definition) && Rf.TryGetValue(definition, "IsAreaTool") is not true)
                    reach = Math.Max(reach, Rf.Num(Rf.TryGetValue(definition, "MaxInteractionDistance")));

        return Math.Max(1, (int)Math.Floor((reach > 0 ? reach : 2) / GridMath.CellSize));
    }
}
