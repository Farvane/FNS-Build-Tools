using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools;

/// <summary>
/// Block contact graph of one grid, read from the grid's block storage (collider-based cell occupancy): two
/// blocks touch where a cell one block occupies faces a cell the other occupies. With mount checking, both
/// faces must also have a mount point there (CubeBlockDefinition.IsMountPointAvailable). If mount checking
/// proves unusable in this game build (contacts but never a mount), it falls back to plain face contact.
/// </summary>
internal sealed class BlockContacts
{
    private const string Label = "[FNS Build Tools] ";
    private static bool _mountsUnusable;
    private static readonly (Vector3I Step, Base6Directions.Direction Dir, Base6Directions.Direction Back)[] Faces =
    {
        (new Vector3I(1, 0, 0), Base6Directions.Direction.Right, Base6Directions.Direction.Left),
        (new Vector3I(-1, 0, 0), Base6Directions.Direction.Left, Base6Directions.Direction.Right),
        (new Vector3I(0, 1, 0), Base6Directions.Direction.Up, Base6Directions.Direction.Down),
        (new Vector3I(0, -1, 0), Base6Directions.Direction.Down, Base6Directions.Direction.Up),
        (new Vector3I(0, 0, 1), Base6Directions.Direction.Backward, Base6Directions.Direction.Forward),
        (new Vector3I(0, 0, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Backward),
    };

    private readonly CubeGridComponent _grid;
    private readonly Dictionary<CubeBlockComponent, int> _index = new(ReferenceEqualityComparer.Instance);
    private readonly List<CubeBlockComponent> _blocks = new();
    private readonly Dictionary<int, int[]> _neighbours = new();
    private int _contacts;
    private int _mounted;

    public BlockContacts(CubeGridComponent grid)
    {
        _grid = grid;
        Version = grid.CubeBlockStorage.Version;
    }

    public int Version { get; }
    public bool MountsChecked => !_mountsUnusable;
    public string Rule => MountsChecked ? "mount points checked" : "face contact (mount points not checked)";
    public IReadOnlyList<CubeBlockComponent> Blocks => _blocks;

    public int IndexOf(CubeBlockComponent block)
    {
        if (_index.TryGetValue(block, out var i)) return i;
        i = _blocks.Count;
        _blocks.Add(block);
        _index[block] = i;
        return i;
    }

    /// <summary>Indexes every block of the grid (for whole-grid checks such as weak points).</summary>
    public int IndexAll()
    {
        foreach (var block in _grid.CubeBlockStorage.GetAllCubeBlocks())
            if (block is not null) IndexOf(block);
        return _blocks.Count;
    }

    public IEnumerable<int> Neighbours(int i)
    {
        if (_neighbours.TryGetValue(i, out var cached)) return cached;
        var block = _blocks[i];
        var storage = _grid.CubeBlockStorage;
        var box = block.AABB;
        var own = block.Entity.Data.Get<RelativeTransform>();
        var found = new HashSet<int>();
        foreach (var (step, dir, back) in Faces)
        {
            foreach (var inside in FaceCells(box, step))
            {
                if (!ReferenceEquals(storage.TryGetCubeBlock(inside), block)) continue; // the block does not fill this face cell
                var outside = inside + step;
                if (storage.TryGetCubeBlock(outside) is not { } other || ReferenceEquals(other, block)) continue;
                var j = IndexOf(other);
                if (found.Contains(j)) continue;
                if (!_mountsUnusable)
                {
                    _contacts++;
                    if (!Mounted(block, inside, dir, own) || !Mounted(other, outside, back, other.Entity.Data.Get<RelativeTransform>())) continue;
                    _mounted++;
                }
                found.Add(j);
            }
        }
        if (!_mountsUnusable && _contacts >= 40 && _mounted == 0)
        {
            // 40 face contacts and not one mount: the API is not doing what we assume. Use contact alone.
            _mountsUnusable = true;
            _neighbours.Clear();
            Log.Default.WriteLine(Label + "Split preview: mount point check unusable in this build; using face contact");
            return Neighbours(i);
        }
        var result = found.ToArray();
        _neighbours[i] = result;
        return result;
    }

    private static bool Mounted(CubeBlockComponent block, Vector3I cell, Base6Directions.Direction direction, RelativeTransform transform)
    {
        try
        {
            return block.Definition.IsMountPointAvailable(cell, direction, transform) is not null;
        }
        catch (Exception error)
        {
            if (!_mountsUnusable) Log.Default.WriteLine(Label + "Split preview: mount point check failed (" + error.GetType().Name + "); using face contact");
            _mountsUnusable = true;
            return true;
        }
    }

    /// <summary>The cells of the box's face that points along <paramref name="step"/> (inside the box).</summary>
    private static IEnumerable<Vector3I> FaceCells(BoundingBoxI box, Vector3I step)
    {
        int x0 = box.Min.X, x1 = box.Max.X, y0 = box.Min.Y, y1 = box.Max.Y, z0 = box.Min.Z, z1 = box.Max.Z;
        if (step.X != 0) x0 = x1 = step.X > 0 ? box.Max.X : box.Min.X;
        if (step.Y != 0) y0 = y1 = step.Y > 0 ? box.Max.Y : box.Min.Y;
        if (step.Z != 0) z0 = z1 = step.Z > 0 ? box.Max.Z : box.Min.Z;
        for (var x = x0; x <= x1; x++)
        for (var y = y0; y <= y1; y++)
        for (var z = z0; z <= z1; z++)
            yield return new Vector3I(x, y, z);
    }
}

/// <summary>
/// Split preview: aim at a block to see what would come loose if it went. Loose pieces are outlined red (functional
/// blocks also pulse red); the aimed block is outlined yellow. Live: follows the aim on the grid it started on.
/// </summary>
internal sealed class SplitOverlay : Overlay
{
    private const int Budget = 250_000;
    private const int MaxOutlinedBlocks = 400;
    private readonly Func<(CubeGridComponent Grid, CubeBlockComponent Block)?>? _aim;
    private CubeBlockComponent? _block;
    private BlockContacts? _contacts;

    /// <param name="aim">Live aim source, or null to keep <paramref name="block"/> fixed.</param>
    public SplitOverlay(CubeGridComponent root, CubeBlockComponent? block, Func<(CubeGridComponent, CubeBlockComponent)?>? aim) : base(root)
    {
        _block = block;
        _aim = aim;
    }

    public override string Name => "Split preview";
    public override bool IncludeGroup => false;

    public override void Poll()
    {
        if (_aim?.Invoke() is not { } aimed || !Root.TryGetTarget(out var root) || !ReferenceEquals(aimed.Grid, root)) return;
        if (!ReferenceEquals(aimed.Block, _block))
        {
            _block = aimed.Block;
            Dirty = true;
        }
    }

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var frame = new OverlayFrame();
        if (_block is null || _block.Grid != grid)
        {
            frame.Summary = "Aim at a block of this grid";
            return frame;
        }
        if (_contacts is null || _contacts.Version != grid.CubeBlockStorage.Version) _contacts = new BlockContacts(grid);
        var contacts = _contacts;
        var removed = contacts.IndexOf(_block);
        var result = SplitAnalysis.Detached(removed, contacts.Neighbours(removed), contacts.Neighbours, Budget);
        var drawing = frame.DrawingFor(grid);
        drawing.Boxes.Add((_block.AABB, Palette.Yellow, 3f));
        var name = BlockCatalog.NameOf(_block);
        switch (result.Status)
        {
            case SplitStatus.Holds:
                frame.Summary = "Removing " + name + " leaves the grid whole (" + contacts.Rule + ")";
                break;
            case SplitStatus.TooLarge:
                frame.Summary = "Removing " + name + " would cut the grid into large parts; too big to outline (" + contacts.Rule + ")";
                break;
            default:
                var loose = result.Pieces.Sum(p => p.Count);
                var outlined = 0;
                foreach (var piece in result.Pieces)
                {
                    var bounds = BoundingBoxI.CreateInvalid();
                    foreach (var i in piece)
                    {
                        var block = contacts.Blocks[i];
                        var aabb = block.AABB;
                        bounds.Include(in aabb);
                        if (outlined++ < MaxOutlinedBlocks) drawing.Boxes.Add((aabb, Palette.Red, 2f));
                        if (block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable target) frame.Highlights.Add((target, Palette.Pulse(Palette.Red)));
                    }
                    if (piece.Count > 1) drawing.Boxes.Add((bounds, Palette.Orange, 1.5f));
                }
                frame.Summary = "Removing " + name + " would drop " + loose + " block" + (loose == 1 ? "" : "s") + " in " + result.Pieces.Count +
                    " piece" + (result.Pieces.Count == 1 ? "" : "s") + " (" + contacts.Rule + ")";
                break;
        }
        return frame;
    }
}

/// <summary>
/// Weak points: blocks that alone hold a section of the grid on (articulation points of the contact graph),
/// outlined orange with how many blocks they hold. Grids up to <see cref="MaxBlocks"/> blocks.
/// </summary>
internal sealed class WeakPointsOverlay : Overlay
{
    public const int MaxBlocks = 25_000;
    private const int MinHolds = 4;
    private const int MaxShown = 60;

    public WeakPointsOverlay(CubeGridComponent root) : base(root) { }

    public override string Name => "Weak points";
    public override bool IncludeGroup => false;

    public override OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids)
    {
        var grid = grids[0];
        var frame = new OverlayFrame();
        var count = grid.CubeBlockStorage.CubeBlockCount;
        if (count > MaxBlocks)
        {
            frame.Summary = "Too many blocks to check (" + count + "; up to " + MaxBlocks + "). Use the split preview on suspect blocks";
            return frame;
        }
        var contacts = new BlockContacts(grid);
        var n = contacts.IndexAll();
        var weak = SplitAnalysis.WeakPoints(n, contacts.Neighbours).Where(w => w.Holds >= MinHolds).ToList();
        var drawing = frame.DrawingFor(grid);
        var c = GridMath.CellSize;
        foreach (var (i, holds) in weak.Take(MaxShown))
        {
            var block = contacts.Blocks[i];
            var b = block.AABB;
            drawing.Boxes.Add((b, Palette.Orange, 3f));
            drawing.Texts.Add((new Vector3((float)((b.Min.X + b.Max.X) / 2.0 * c), (float)((b.Max.Y + 1.5) * c), (float)((b.Min.Z + b.Max.Z) / 2.0 * c)),
                "holds " + holds, Palette.Orange));
            if (block.Entity.TryGet<BlockRenderComponent>(default) is IHighlightable target) frame.Highlights.Add((target, Palette.Steady(Palette.Orange)));
        }
        frame.Issues = weak.Count;
        frame.Summary = weak.Count == 0
            ? "No weak points: no single block holds " + MinHolds + "+ blocks on (" + contacts.Rule + ")"
            : weak.Count + " weak point" + (weak.Count == 1 ? "" : "s") + " holding " + MinHolds + "+ blocks; worst holds " + weak[0].Holds +
              (weak.Count > MaxShown ? "; " + MaxShown + " largest outlined" : "") + " (" + contacts.Rule + ")";
        return frame;
    }
}

internal sealed partial class InspectTools
{
    /// <summary>Live split preview on the looked-at grid: follows your aim.</summary>
    public string ToggleSplit()
    {
        if (_overlays.Current is SplitOverlay) return _overlays.Stop();
        var (grid, block) = AimedBlock();
        return _overlays.Start(new SplitOverlay(grid, block, TryAimed)) + ". Live: follows your aim until toggled off";
    }

    internal string SplitFor(CubeGridComponent grid, CubeBlockComponent block) => _overlays.Start(new SplitOverlay(grid, block, null));

    public string ToggleWeakPoints() => Toggle(grid => new WeakPointsOverlay(grid));

    internal string WeakPointsFor(CubeGridComponent grid) => _overlays.Start(new WeakPointsOverlay(grid));

    private (CubeGridComponent, CubeBlockComponent)? TryAimed()
    {
        try
        {
            return AimedBlock();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
