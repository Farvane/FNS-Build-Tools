// FNS Build Tools (vanilla mod): the jobs that change a grid on the in-process server: repaint, rename, place and remove
// blocks. Ports of the plugin's PaintJob (RepaintTools.cs), ServerRename.cs and MirrorPlanner's jobs (FixAsymmetry.cs).
// Every job runs on the server thread (ServerGate.Post), checks the game's rules first (ServerGate.Check, which fails
// closed) and changes nothing when any target is refused. Results are read after Done.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools.Mod;

/// <summary>A server job: rules first, then the change.</summary>
internal abstract class ServerJob
{
    private volatile bool _done;

    public bool Done => _done;

    /// <summary>Why the game's rules refused; nothing was changed.</summary>
    public string? Refused { get; private set; }

    public string? Error { get; private set; }

    /// <summary>How many blocks changed.</summary>
    public int Changed { get; protected set; }

    /// <summary>
    /// Posts <paramref name="job"/> and reports <paramref name="result"/> once the server has run it (or a refusal, an
    /// error, or a timeout after 10 s). <paramref name="what"/> starts the refusal ("Repaint").
    /// </summary>
    public static void Post(object replication, ServerJob job, string what, Func<string> result, Action<string> report)
    {
        ServerGate.Post(replication, job);
        DateTime started = DateTime.UtcNow;
        BtTasks.Session.Every(TimeSpan.FromMilliseconds(100), () =>
        {
            if (!job.Done)
            {
                if (DateTime.UtcNow - started < TimeSpan.FromSeconds(10))
                    return false;

                report("No reply from the server after 10 s; check the grid and the SE2 log");
                return true;
            }

            report(job.Refused != null ? what + " refused: " + job.Refused + ". Nothing was changed"
                : job.Error != null ? what + " failed: " + job.Error + (job.Changed > 0 ? ". " + BtUi.Blocks(job.Changed) + " may have changed" : string.Empty)
                : result());
            return true;
        });
    }

    /// <summary>Called on the server thread through ServerGate.Post.</summary>
    public void Run<TContext>(TContext context)
    {
        try
        {
            Refused = Check();
            if (Refused == null)
                Apply();
        }
        catch (Exception error)
        {
            Error = error.GetType().Name + ": " + error.Message;
            BtLog.Info(GetType().Name + " failed: " + error);
        }
        finally
        {
            _done = true;
        }
    }

    /// <summary>Null when every target passes the game's rules, else the reason.</summary>
    protected abstract string? Check();

    protected abstract void Apply();

    /// <summary>The live block component of a server entity, or null once the block is gone.</summary>
    protected static object? LiveBlock(Entity server) =>
        ServerGate.Exists(server) && BtGame.BlockOf(server) is { } block && Rf.Get(block, "IsDestroyed") is not true ? block : null;

    protected static object GridOf(Entity server) =>
        Rf.Component(server, BtGame.TypeGrid) ?? throw new InvalidOperationException("server grid missing");

    /// <summary>The same rule on each distinct grid the blocks sit on; blocks gone since are skipped.</summary>
    protected static string? CheckGrids(IEnumerable<Entity> blocks, Need need)
    {
        var grids = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
        foreach (Entity block in blocks)
        {
            if (LiveBlock(block) == null)
                continue;

            Entity grid = ServerGate.Root(block);
            if (grids.Add(grid) && ServerGate.Check(grid, need) is { } refused)
                return refused;
        }

        return null;
    }
}

/// <summary>Sets each block's paint, as the paint tool does (CubeBlockComponent.Color).</summary>
internal sealed class PaintJob : ServerJob
{
    private readonly List<(Entity Server, ColorHSV? Color)> _paints;

    public PaintJob(List<(Entity Server, ColorHSV? Color)> paints) => _paints = paints;

    protected override string? Check() => CheckGrids(_paints.Select(p => p.Server), Need.Owner | Need.Customize);

    protected override void Apply()
    {
        foreach ((Entity server, ColorHSV? color) in _paints)
        {
            if (LiveBlock(server) is not { } block)
                continue;

            Rf.Set(block, "Color", color);
            Changed++;
        }
    }
}

/// <summary>Writes block names (FunctionalBlockComponent.DisplayName, escaped as the vanilla Control Panel does).</summary>
internal sealed class RenameJob : ServerJob
{
    private readonly List<(Entity Server, string Name)> _names;

    public RenameJob(List<(Entity Server, string Name)> names) => _names = names;

    protected override string? Check() => CheckGrids(_names.Select(n => n.Server), Need.Owner);

    protected override void Apply()
    {
        foreach ((Entity server, string name) in _names)
        {
            if (LiveBlock(server) is not { } block || !BlockInfo.IsFunctional(block))
                continue;

            LocalizableText text = TextManager.EscapeInputString(name);
            Rf.Set(block, "DisplayName", text);
            Changed++;
        }
    }
}

/// <summary>One block fix asymmetry would place.</summary>
internal sealed class MirrorPlacement
{
    public MirrorPlacement(string name, PrefabDefinition prefab, CellBox box, Vector3I pivot, IntegerOrientation orientation, object source, string sourceName)
    {
        Name = name;
        Prefab = prefab;
        Box = box;
        Pivot = pivot;
        Orientation = orientation;
        Source = source;
        SourceName = sourceName;
        Color = Rf.Get(source, "Color") is ColorHSV color ? color : null;
    }

    public string Name { get; }

    public PrefabDefinition Prefab { get; }

    public CellBox Box { get; }

    public Vector3I Pivot { get; }

    public IntegerOrientation Orientation { get; }

    public ColorHSV? Color { get; }

    /// <summary>The block it mirrors (client component).</summary>
    public object Source { get; }

    public string SourceName { get; }

    /// <summary>A left/right counterpart: its mirror axis, and whether that was guessed.</summary>
    public (int Axis, bool Guessed)? Counterpart { get; set; }
}

/// <summary>Places the planned blocks in one commit; spaces taken on the server are skipped.</summary>
internal sealed class PlaceJob : ServerJob
{
    private static readonly Guid GridPrefab = Guid.Parse("672d6382-207a-498f-a51c-58b370aa96cb");

    private readonly Entity _grid;
    private readonly List<MirrorPlacement> _placements;

    public PlaceJob(Entity serverGrid, List<MirrorPlacement> placements)
    {
        _grid = serverGrid;
        _placements = placements;
    }

    public List<CellBox> Placed { get; } = new List<CellBox>();

    public int Blocked { get; private set; }

    /// <summary>Placed blocks whose cell box differs from the plan (pivot convention wrong).</summary>
    public int Misplaced { get; private set; }

    protected override string? Check() => ServerGate.Check(_grid, Need.Creative | Need.Owner | Need.PlaceBlocks,
        _placements.Select(p => BlockInfo.ToBox(p.Box)).ToList());

    protected override void Apply()
    {
        object grid = GridOf(_grid);
        if (!Singleton<DefinitionManager>.Instance.TryGetDefinition(GridPrefab, out Definition? definition) || definition is not PrefabDefinition gridPrefab)
            throw new InvalidOperationException("grid prefab not loaded");

        Type builderType = Rf.TypeOf("Keen.Game2.Simulation.Utils.GridBuilder", BtGame.Sim);
        object builder = Activator.CreateInstance(builderType, _grid.GetSession(), gridPrefab.Get()) ?? throw new MissingMemberException(builderType.Name, ".ctor");
        System.Reflection.MethodInfo addToGrid = builderType.GetMethod("AddBlockToGrid", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            ?? throw new MissingMemberException(builderType.Name, "AddBlockToGrid");
        try
        {
            foreach (MirrorPlacement p in _placements)
            {
                if (Rf.Call(grid, "IsAreaEmpty", BlockInfo.ToBox(p.Box)) is not true)
                {
                    Blocked++;
                    continue;
                }

                int index = (int)Rf.Call(builder, "AddBlock", p.Pivot, p.Orientation, p.Prefab)!;
                Rf.Call(builder, "SetBlockColor", index, p.Color);
                addToGrid.Invoke(null, new[] { _grid, p.Pivot, p.Orientation, BuiltBlock(builder, index) });
                Placed.Add(p.Box);
                Changed++;
            }
        }
        finally
        {
            // Commit even after an error: otherwise the grid registers what was placed only when something else changes.
            Rf.Call(grid, "CommitBlockChanges");
        }

        Func<Vector3I, object?> at = new GridRef(grid).BlockAtTest();
        foreach (CellBox box in Placed)
            if (BlockFilling(at, box) is not { } placed || BlockInfo.Box(placed) != box)
                Misplaced++;

        if (Misplaced > 0)
            BtLog.Info("Fix asymmetry: " + Misplaced + " placed block(s) are not where the plan put them");
    }

    /// <summary>The block in the first occupied cell of a box (occupancy comes from colliders: its corner can be empty).</summary>
    public static object? BlockFilling(Func<Vector3I, object?> at, CellBox box)
    {
        for (int x = box.MinX; x <= box.MaxX; x++)
            for (int y = box.MinY; y <= box.MaxY; y++)
                for (int z = box.MinZ; z <= box.MaxZ; z++)
                    if (at(new Vector3I(x, y, z)) is { } block)
                        return block;

        return null;
    }

    private static object BuiltBlock(object builder, int index)
    {
        int i = 0;
        foreach (object? built in (IEnumerable)Rf.Call(builder, "IterateBlocks")!)
            if (i++ == index && built != null)
                return built;

        throw new InvalidOperationException("the grid builder lost a block");
    }
}

/// <summary>Removes exactly the blocks a fix placed (same cell box).</summary>
internal sealed class RemoveJob : ServerJob
{
    private readonly Entity _grid;
    private readonly List<CellBox> _boxes;

    public RemoveJob(Entity serverGrid, List<CellBox> boxes)
    {
        _grid = serverGrid;
        _boxes = boxes;
    }

    protected override string? Check() => ServerGate.Exists(_grid)
        ? ServerGate.Check(_grid, Need.Creative | Need.Owner | Need.RemoveBlocks, _boxes.Select(BlockInfo.ToBox).ToList())
        : "the grid is gone";

    protected override void Apply()
    {
        object grid = GridOf(_grid);
        Func<Vector3I, object?> at = new GridRef(grid).BlockAtTest();
        try
        {
            foreach (CellBox box in _boxes)
            {
                if (PlaceJob.BlockFilling(at, box) is not { } block || BlockInfo.Box(block) != box)
                    continue;

                Rf.Call(grid, "RemoveBlock", block);
                Changed++;
            }
        }
        finally
        {
            Rf.Call(grid, "CommitBlockChanges");
        }
    }
}
