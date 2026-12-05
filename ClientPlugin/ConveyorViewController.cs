using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Game.Client.Armor.Systems;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;

namespace Farvane.BuildTools;

/// <summary>
/// Conveyor view: on the target grid, every armour sector and every block without a conveyor component
/// is drawn as a ghost (live opacity), each conveyor network gets its own highlight colour, and port
/// problems are outlined. Client-side rendering only: nothing replicates, nothing is saved, collision is
/// unchanged. The conveyor groups come from the client's own ConveyorSystemComponent: in single-player on
/// SE2 4.0.0.3169 the client builds the same graph as the server. Multiplayer is not validated.
/// </summary>
internal sealed class ConveyorViewController : IDisposable
{
    private const string Label = "[FNS Build Tools] ";
    private const string HarmonyId = SymmetryController.OwnerId + ".conveyors";
    private const int MaxDrawn = 400;

    private static readonly AccessTools.FieldRef<BlockPlacerEntityComponent, UI3DSessionComponent> Ui3d =
        Reflect.FieldRef<BlockPlacerEntityComponent, UI3DSessionComponent>("_ui3D");
    private static readonly AccessTools.FieldRef<ConveyorSystemComponent, List<ConveyorGroup>> Groups =
        Reflect.FieldRef<ConveyorSystemComponent, List<ConveyorGroup>>("_groups");
    private static readonly FieldInfo? RendererField = AccessTools.Field(typeof(BlockRenderComponent), "_renderer");
    private static readonly FieldInfo? SectorRecordsField = AccessTools.Field(typeof(ArmorRenderComponent), "_sectorUpdateRecords");

    // Network colours, largest network first (FNS blue, OPC orange, then distinct hues).
    private static readonly ColorSRGB[] NetworkColors =
    {
        new(0x35, 0x84, 0xC4, 0xFF), new(0xE9, 0x65, 0x12, 0xFF), new(0xF2, 0xC9, 0x4C, 0xFF), new(0x42, 0xB7, 0x7B, 0xFF),
        new(0xC0, 0x40, 0xD0, 0xFF), new(0x3C, 0xD0, 0xD0, 0xFF), new(0x9A, 0xD0, 0x3C, 0xFF), new(0x80, 0x60, 0xE0, 0xFF),
    };
    private static readonly ColorSRGB IsolatedColor = new(0xE0, 0x3C, 0x31, 0xFF);
    private static readonly ColorSRGB ColorNotLinked = new(0xE0, 0x3C, 0x31, 0xFF);
    private static readonly ColorSRGB ColorBuilding = new(0xF2, 0xC9, 0x4C, 0xFF);
    private static readonly ColorSRGB ColorNearMiss = new(0xE9, 0x65, 0x12, 0xFF);
    private static readonly ColorSRGB ColorOpenEnd = new(0xC8, 0xC8, 0xC8, 0xFF);
    private static readonly ColorSRGB ColorBehind = new(0xF2, 0xF2, 0xF2, 0x50);

    private static ConveyorViewController? _instance;
    private readonly SymmetryController _context;
    private readonly Harmony? _harmony;
    private readonly string? _unavailable;
    private DispatcherTimer? _timer;
    private View? _view;
    private Snapshot? _snapshot;
    private int _drawFailed;
    private float _opacity;

    public ConveyorViewController(SymmetryController context, float opacity)
    {
        _context = context;
        _opacity = Math.Clamp(opacity, 0f, 1f);
        if (!context.IsSupported) return;
        try
        {
            if (RendererField is null) throw new InvalidOperationException("BlockRenderComponent._renderer not found");
            if (SectorRecordsField is null) throw new InvalidOperationException("ArmorRenderComponent._sectorUpdateRecords not found");
            var draw = AccessTools.Method(typeof(BlockPlacerEntityComponent), "DrawBlockPlacement", Type.EmptyTypes)
                ?? throw new InvalidOperationException("Block placer draw hook not found");
            _harmony = new Harmony(HarmonyId);
            _harmony.Patch(draw, postfix: new HarmonyMethod(typeof(ConveyorViewController), nameof(OnDraw)));
            _instance = this;
        }
        catch (Exception error)
        {
            _unavailable = "Conveyor view unavailable in this game build (" + error.Message + ")";
            Log.Default.WriteLine(Label + _unavailable);
            _harmony?.UnpatchAll(HarmonyId);
        }
    }

    public bool IsOn => _view is not null;

    /// <summary>Latest summary for the tools screen, or null when off.</summary>
    public string? Summary => Volatile.Read(ref _snapshot)?.Summary;

    /// <summary>Ghost opacity, 0 (invisible) to 1 (solid). Applies at once while the view is on.</summary>
    public float Opacity
    {
        get => _opacity;
        set
        {
            _opacity = Math.Clamp(value, 0f, 1f);
            _view?.SetOpacity(_opacity);
        }
    }

    /// <summary>Turns the conveyor view on for the looked-at grid, or off. Call on the UI thread.</summary>
    public string Toggle()
    {
        if (IsOn)
        {
            Stop();
            return "Conveyor view off";
        }
        if (_unavailable is not null) throw new InvalidOperationException(_unavailable);
        _context.RequireTarget(out var grid);
        return ToggleFor(grid);
    }

    /// <summary>Turns the view on for <paramref name="grid"/> (test seam: se-mcp cannot aim a block placer).</summary>
    internal string ToggleFor(CubeGridComponent grid)
    {
        if (IsOn) Stop();
        if (_unavailable is not null) throw new InvalidOperationException(_unavailable);
        var view = new View(grid, _opacity);
        var snapshot = view.Rescan();
        _view = view;
        Volatile.Write(ref _snapshot, snapshot);
        // UI thread, created lazily in-world (never from the plugin constructor).
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        return snapshot.Summary + ". Live until toggled off";
    }

    private void Tick()
    {
        var view = _view;
        if (view is null) return;
        try
        {
            if (!view.Alive)
            {
                Stop();
                return;
            }
            if (view.Changed) Volatile.Write(ref _snapshot, view.Rescan());
            // Re-meshed armour sectors and rebuilt block models come back solid: ghost them again.
            view.KeepGhosted();
        }
        catch (Exception error)
        {
            Log.Default.WriteLine(Label + "Conveyor view refresh failed: " + error);
            Stop();
        }
    }

    private void Stop()
    {
        _timer?.Stop();
        _timer = null;
        var view = _view;
        _view = null;
        Volatile.Write(ref _snapshot, null);
        try
        {
            view?.Restore();
        }
        catch (Exception error)
        {
            Log.Default.WriteLine(Label + "Conveyor view restore failed: " + error.GetType().Name + " " + error.Message);
        }
    }

    // ---- Drawing (block placer draw job; never throw, never mutate state) ----

    private static void OnDraw(BlockPlacerEntityComponent __instance)
    {
        var self = _instance;
        if (self is null || Volatile.Read(ref self._drawFailed) != 0) return;
        try
        {
            self.Draw(__instance);
        }
        catch (Exception error)
        {
            if (Interlocked.Exchange(ref self._drawFailed, 1) == 0)
                Log.Default.WriteLine(Label + "Conveyor markers disabled after an error: " + error);
        }
    }

    private void Draw(BlockPlacerEntityComponent placer)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        if (snapshot is null || snapshot.Marks.Length == 0 || !snapshot.Grid.TryGetTarget(out var grid)) return;
        var ui3d = Ui3d(placer);
        if (ui3d is null) return;
        var wt = EntityTransformFunctions.GetWorldTransform(grid.Entity.Data);
        var drawn = 0;
        foreach (var (cell, state) in snapshot.Marks)
        {
            if (drawn++ >= MaxDrawn) break;
            var color = state switch
            {
                PortState.NotLinked => ColorNotLinked,
                PortState.UnderConstruction => ColorBuilding,
                PortState.NearMiss => ColorNearMiss,
                _ => ColorOpenEnd,
            };
            UI3DDefaultRendering.DrawSelectionOutline(ui3d, CubeGridCoords.GridToWorldOriented(new BoundingBoxI(cell, cell), wt),
                color, 3f, ColorBehind, 1f, 0.2f);
        }
    }

    public void Dispose()
    {
        if (_view is not null) Dispatcher.UIThread.Post(Stop);
        _harmony?.UnpatchAll(HarmonyId);
        if (ReferenceEquals(_instance, this)) _instance = null;
    }

    private sealed record Snapshot(WeakReference<CubeGridComponent> Grid, (Vector3I Cell, PortState State)[] Marks, string Summary);

    /// <summary>The live state of one grid's conveyor view: what is ghosted and highlighted.</summary>
    private sealed class View
    {
        private readonly WeakReference<CubeGridComponent> _grid;
        private float _opacity;
        private int _version;
        // Ghosted block renderers with the render id they were ghosted at (a rebuilt model has a new id).
        private readonly Dictionary<BlockRenderComponent, RenderId> _blocks = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<ArmorRenderSector> _sectors = new(ReferenceEqualityComparer.Instance);
        private readonly List<IDisposable> _highlights = new();

        public View(CubeGridComponent grid, float opacity)
        {
            _grid = new WeakReference<CubeGridComponent>(grid);
            _opacity = opacity;
            _version = grid.CubeBlockStorage.Version - 1;
        }

        public bool Alive => _grid.TryGetTarget(out var g) && !g.GridClosing;

        public bool Changed => _grid.TryGetTarget(out var g) && g.CubeBlockStorage.Version != _version;

        public void SetOpacity(float opacity)
        {
            _opacity = opacity;
            foreach (var block in _blocks.Keys.ToList())
                if (Model(block) is { } model)
                {
                    model.SetOpacity(opacity);
                    _blocks[block] = model.Id;
                }
            foreach (var sector in _sectors) sector.SetOpacity(opacity);
        }

        /// <summary>Re-reads blocks, networks and ports; re-applies ghosts and highlights.</summary>
        public Snapshot Rescan()
        {
            if (!_grid.TryGetTarget(out var grid)) throw new InvalidOperationException("The grid is gone");
            _version = grid.CubeBlockStorage.Version;
            foreach (var h in _highlights) h.Dispose();
            _highlights.Clear();

            var system = grid.Entity.TryGet<ConveyorSystemComponent>(default)
                ?? throw new InvalidOperationException("This grid has no conveyor system");
            var networkOf = new Dictionary<object, int>();
            var id = 0;
            foreach (var group in Groups(system) ?? new List<ConveyorGroup>())
            {
                foreach (var member in group.Blocks) networkOf[member] = id;
                id++;
            }
            var pipeable = system.Configuration.PipeableDummies;

            var blocks = new List<ConveyorBlock>();
            var ports = new List<ConveyorPort>();
            var conveyorIndex = new Dictionary<CubeBlockComponent, int>(ReferenceEqualityComparer.Instance);
            var renders = new List<BlockRenderComponent>();
            var ghosts = new List<BlockRenderComponent>();
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block is null) continue;
                var entity = block.Entity;
                var render = entity.TryGet<BlockRenderComponent>(default);
                var conveyor = entity.TryGet<ConveyorComponent>(default);
                if (conveyor is null)
                {
                    if (render is not null) ghosts.Add(render);
                    continue;
                }
                var box = block.AABB;
                var network = networkOf.TryGetValue(entity.DEntity, out var n) ? n : -1 - blocks.Count; // ungrouped: own network
                var index = blocks.Count;
                var placement = entity.Data.Get<RelativeTransform>();
                var portCount = 0;
                foreach (var dummy in conveyor.Model.Definition.Dummies)
                {
                    if (!pipeable.Contains(dummy.Type)) continue;
                    var p = RelativeTransform.Transform(dummy.Transform.Transform.Position, placement);
                    ports.Add(new ConveyorPort(index, p.X, p.Y, p.Z));
                    portCount++;
                }
                blocks.Add(new ConveyorBlock(network, block.BuildProgress >= 1f,
                    entity.TryGet<MechanicalConveyorComponent>(default) is not null,
                    portCount == 2 && IsTransport(block),
                    box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z));
                conveyorIndex[block] = index;
                renders.Add(render!);
            }

            var storage = grid.CubeBlockStorage;
            var verdicts = ConveyorAnalysis.Classify(blocks, ports, (x, y, z) =>
            {
                var occupant = storage.TryGetCubeBlock(new Vector3I(x, y, z));
                if (occupant is null) return ConveyorAnalysis.Empty;
                return conveyorIndex.TryGetValue(occupant, out var i) ? i : ConveyorAnalysis.OtherBlock;
            });

            // Network colours: highlight each conveyor block; isolated blocks pulse red.
            var ranks = ConveyorAnalysis.RankNetworks(blocks);
            for (var i = 0; i < blocks.Count; i++)
            {
                if (renders[i] is not IHighlightable highlightable) continue;
                var rank = ranks[blocks[i].Network];
                var properties = rank < 0
                    ? new HighlightProperties(IsolatedColor, 1f)
                    : new HighlightProperties(NetworkColors[rank % NetworkColors.Length], 0f);
                if (highlightable.AddHighlight(properties, null) is { } handle) _highlights.Add(handle);
            }

            // Ghost everything that is not a conveyor block; un-ghost blocks that became conveyors.
            var keep = new HashSet<BlockRenderComponent>(ghosts, ReferenceEqualityComparer.Instance);
            foreach (var stale in _blocks.Keys.Where(b => !keep.Contains(b)).ToList())
            {
                Model(stale)?.SetOpacity(1f);
                _blocks.Remove(stale);
            }
            foreach (var ghost in ghosts)
                if (!_blocks.ContainsKey(ghost)) _blocks[ghost] = default;
            KeepGhosted();

            var marks = verdicts
                .Where(v => v.State is PortState.NotLinked or PortState.UnderConstruction or PortState.NearMiss or PortState.OpenEnd)
                .Select(v => (new Vector3I(v.CellX, v.CellY, v.CellZ), v.State))
                .Distinct()
                .ToArray();
            return new Snapshot(_grid, marks, ConveyorAnalysis.Summarize(blocks, verdicts));
        }

        /// <summary>Ghosts block models that were rebuilt and armour sectors that were re-meshed.</summary>
        public void KeepGhosted()
        {
            foreach (var (block, ghostedAt) in _blocks.ToList())
            {
                if (Model(block) is not { } model || model.Id.Equals(ghostedAt)) continue;
                model.SetOpacity(_opacity);
                _blocks[block] = model.Id;
            }
            if (!_grid.TryGetTarget(out var grid) || grid.Entity.TryGet<ArmorRenderComponent>(default) is not { } armour) return;
            var current = new HashSet<ArmorRenderSector>(ReferenceEqualityComparer.Instance);
            if (SectorRecordsField!.GetValue(armour) is IDictionary records)
            {
                foreach (DictionaryEntry entry in records)
                {
                    if (entry.Value is null || SectorOf(entry.Value) is not { } sector) continue;
                    current.Add(sector);
                    if (_sectors.Add(sector)) sector.SetOpacity(_opacity);
                }
            }
            _sectors.IntersectWith(current);
        }

        /// <summary>Gives everything back its normal look. One failure (a sector disposed by a re-mesh, a block
        /// gone with its grid) must not leave the rest ghosted, so each item is reset on its own.</summary>
        public void Restore()
        {
            var failures = 0;
            Exception? first = null;
            void Try(Action reset)
            {
                try
                {
                    reset();
                }
                catch (Exception error)
                {
                    failures++;
                    first ??= error;
                }
            }
            foreach (var h in _highlights) Try(h.Dispose);
            foreach (var block in _blocks.Keys) Try(() => Model(block)?.SetOpacity(1f));
            foreach (var sector in _sectors) Try(() => sector.SetOpacity(1f));
            _highlights.Clear();
            _blocks.Clear();
            _sectors.Clear();
            if (failures > 0)
                Log.Default.WriteLine(Label + "Conveyor view: " + failures + " item(s) could not be reset (" +
                    first!.GetType().Name + " " + first.Message + "); they were likely already gone");
        }

        /// <summary>
        /// Pure transport (tube, junction, sorter): no inventory, and either a stock "Conveyor*" block or not a
        /// functional block. Tanks, thrusters and generators have conveyor ports but are endpoints, so their
        /// spare ports are not dead ends. Only two-port transport blocks (tubes) report open ends: a junction's
        /// or adaptor's spare ports are normal (Quick Start Survival: 46 → 20 on a damaged ship, 0-4 elsewhere).
        /// </summary>
        private static bool IsTransport(CubeBlockComponent block)
        {
            var entity = block.Entity;
            if (entity.TryGet<InventoryComponent>(default) is not null) return false;
            return block is not FunctionalBlockComponent ||
                (entity.DebugName?.StartsWith("Conveyor", StringComparison.OrdinalIgnoreCase) ?? false);
        }

        private static ModelEntity? Model(BlockRenderComponent block)
        {
            if (RendererField!.GetValue(block) is not BlockModelRenderer renderer) return null;
            var model = renderer.FullRenderModel;
            return model.IsValid ? model : null;
        }

        private static FieldInfo? _sectorField;

        private static ArmorRenderSector? SectorOf(object record)
        {
            _sectorField ??= record.GetType().GetField("RenderSector", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return _sectorField?.GetValue(record) as ArmorRenderSector;
        }
    }
}
