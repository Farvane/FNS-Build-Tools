using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Armor.Systems;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;

namespace Farvane.BuildTools;

/// <summary>How an overlay wants a block model or armour sector drawn.</summary>
internal enum Look
{
    Normal,
    /// <summary>See-through at the overlay opacity.</summary>
    Ghost,
    /// <summary>Not drawn at all (section view).</summary>
    Hidden,
}

/// <summary>Outlines, lines and labels an overlay draws on one grid, in grid cells / grid-local metres.</summary>
internal sealed class GridDrawing
{
    public GridDrawing(CubeGridComponent grid) => Grid = new WeakReference<CubeGridComponent>(grid);
    public WeakReference<CubeGridComponent> Grid { get; }
    public List<(BoundingBoxI Cells, ColorSRGB Color, float Thickness)> Boxes { get; } = new();
    public List<(Vector3 A, Vector3 B, ColorSRGB Color)> Lines { get; } = new();
    public List<(Vector3 At, string Text, ColorSRGB Color)> Texts { get; } = new();
    public bool IsEmpty => Boxes.Count == 0 && Lines.Count == 0 && Texts.Count == 0;
}

/// <summary>One computation of an overlay: looks, highlights, drawings and a summary.</summary>
internal sealed class OverlayFrame
{
    /// <summary>Look per block (and its subparts). Null: every block normal.</summary>
    public Func<CubeBlockComponent, Look>? BlockLook { get; init; }
    /// <summary>Look per armour sector from its cell range. Null: every sector normal.</summary>
    public Func<CubeGridComponent, BoundingBoxI, Look>? SectorLook { get; init; }
    public List<(IHighlightable Target, HighlightProperties Properties)> Highlights { get; } = new();
    public List<GridDrawing> Drawings { get; } = new();
    public string Summary { get; set; } = "";

    public GridDrawing DrawingFor(CubeGridComponent grid)
    {
        foreach (var d in Drawings)
            if (d.Grid.TryGetTarget(out var g) && ReferenceEquals(g, grid)) return d;
        var drawing = new GridDrawing(grid);
        Drawings.Add(drawing);
        return drawing;
    }
}

/// <summary>
/// Applies an <see cref="OverlayFrame"/> to the renderer: ghosts or hides block models, their subparts and
/// armour sectors, and adds highlights. Client-side only. Keeps the looks applied when the game rebuilds a
/// model (new render id) or re-meshes an armour sector, and gives everything back on <see cref="Restore"/>.
/// Verified in SE2 4.0.0.3169: ModelEntity/ArmorRenderSector SetOpacity and SetRenderFlagsState(Visible).
/// </summary>
internal sealed class OverlayEngine
{
    private const string Label = "[FNS Build Tools] ";
    private static readonly FieldInfo? RendererField = AccessTools.Field(typeof(BlockRenderComponent), "_renderer");
    private static readonly FieldInfo? SubpartRendererField = AccessTools.Field(typeof(BlockSubpartRenderComponent), "_renderer");
    private static readonly FieldInfo? SectorRecordsField = AccessTools.Field(typeof(ArmorRenderComponent), "_sectorUpdateRecords");
    private static FieldInfo? _sectorField;

    /// <summary>Null when this game build moved a field the engine needs.</summary>
    public static string? Unavailable =>
        RendererField is null ? "BlockRenderComponent._renderer" :
        SubpartRendererField is null ? "BlockSubpartRenderComponent._renderer" :
        SectorRecordsField is null ? "ArmorRenderComponent._sectorUpdateRecords" : null;

    private sealed class Applied
    {
        public Look Look;
        public Look Desired;
        public RenderId Id;
    }

    private readonly Dictionary<object, Applied> _models = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ArmorRenderSector, Look> _sectors = new(ReferenceEqualityComparer.Instance);
    private readonly List<IDisposable> _highlights = new();
    private List<CubeGridComponent> _grids = new();
    private Func<CubeGridComponent, BoundingBoxI, Look>? _sectorLook;
    private float _opacity;

    public OverlayEngine(float opacity) => _opacity = opacity;

    public void SetOpacity(float opacity)
    {
        _opacity = opacity;
        foreach (var (owner, state) in _models)
            if (state.Look == Look.Ghost && Model(owner) is { } model) model.SetOpacity(opacity);
        foreach (var (sector, look) in _sectors)
            if (look == Look.Ghost) sector.SetOpacity(opacity);
    }

    /// <summary>Applies a new frame to <paramref name="grids"/>; anything no longer wanted goes back to normal.</summary>
    public void Apply(OverlayFrame frame, IReadOnlyList<CubeGridComponent> grids)
    {
        foreach (var h in _highlights) Try(h.Dispose);
        _highlights.Clear();
        _grids = grids.ToList();
        _sectorLook = frame.SectorLook;

        var wanted = new Dictionary<object, Look>(ReferenceEqualityComparer.Instance);
        if (frame.BlockLook is { } blockLook)
        {
            foreach (var grid in grids)
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block is null) continue;
                var look = blockLook(block);
                if (look == Look.Normal) continue;
                if (block.Entity.TryGet<BlockRenderComponent>(default) is { } render) wanted[render] = look;
                foreach (var subpart in Subparts(block.Entity)) wanted[subpart] = look;
            }
        }
        foreach (var (owner, state) in _models.ToList())
        {
            if (wanted.ContainsKey(owner)) continue;
            Try(() => Transition(owner, state, Look.Normal));
            _models.Remove(owner);
        }
        foreach (var (owner, look) in wanted)
        {
            if (!_models.TryGetValue(owner, out var state)) _models[owner] = state = new Applied { Look = Look.Normal, Id = default };
            state.Desired = look;
        }
        foreach (var (target, properties) in frame.Highlights)
            if (target.AddHighlight(properties, null) is { } handle) _highlights.Add(handle);
        KeepApplied(force: true);
    }

    /// <summary>Re-applies looks to rebuilt models and re-meshed sectors. Cheap enough to call every tick.</summary>
    public void KeepApplied(bool force = false)
    {
        foreach (var (owner, state) in _models)
        {
            if (Model(owner) is not { } model) continue;
            if (!model.Id.Equals(state.Id))
            {
                // A rebuilt model starts normal: visible and opaque.
                state.Id = model.Id;
                state.Look = Look.Normal;
            }
            if (state.Look != state.Desired || force) Try(() => Transition(owner, state, state.Desired));
        }
        var current = new HashSet<ArmorRenderSector>(ReferenceEqualityComparer.Instance);
        foreach (var grid in _grids)
        {
            if (grid.GridClosing || grid.Entity.TryGet<ArmorRenderComponent>(default) is not { } armour) continue;
            if (SectorRecordsField!.GetValue(armour) is not IDictionary records) continue;
            foreach (DictionaryEntry entry in records)
            {
                if (entry.Value is null || SectorOf(entry.Value) is not { } sector) continue;
                current.Add(sector);
                var desired = _sectorLook?.Invoke(grid, sector.RegionCellRange) ?? Look.Normal;
                var had = _sectors.TryGetValue(sector, out var look) ? look : Look.Normal;
                if (had != desired || (force && desired != Look.Normal))
                    Try(() => SetLook(sector.SetOpacity, sector.SetRenderFlagsState, had, desired));
                if (desired == Look.Normal) _sectors.Remove(sector);
                else _sectors[sector] = desired;
            }
        }
        foreach (var gone in _sectors.Keys.Where(s => !current.Contains(s)).ToList()) _sectors.Remove(gone);
    }

    /// <summary>Gives everything back its normal look; each item on its own so one failure cannot strand the rest.</summary>
    public void Restore()
    {
        foreach (var h in _highlights) Try(h.Dispose);
        foreach (var (owner, state) in _models) Try(() => Transition(owner, state, Look.Normal));
        foreach (var (sector, look) in _sectors) Try(() => SetLook(sector.SetOpacity, sector.SetRenderFlagsState, look, Look.Normal));
        _highlights.Clear();
        _models.Clear();
        _sectors.Clear();
        _grids.Clear();
        if (_failures > 0)
            Log.Default.WriteLine(Label + "Overlay: " + _failures + " item(s) could not be reset (" + _firstFailure?.GetType().Name +
                " " + _firstFailure?.Message + "); they were likely already gone");
        _failures = 0;
        _firstFailure = null;
    }

    private int _failures;
    private Exception? _firstFailure;

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            _failures++;
            _firstFailure ??= error;
        }
    }

    private void Transition(object owner, Applied state, Look to)
    {
        if (Model(owner) is not { } model) return;
        SetLook(model.SetOpacity, model.SetRenderFlagsState, state.Look, to);
        state.Look = to;
        state.Id = model.Id;
    }

    /// <summary>Changes only what differs: visibility for Hidden, opacity for Ghost.</summary>
    private void SetLook(Action<float> setOpacity, Action<RenderFlags, bool> setFlag, Look from, Look to)
    {
        if (to == Look.Hidden)
        {
            setFlag(RenderFlags.Visible, false);
            return;
        }
        if (from == Look.Hidden) setFlag(RenderFlags.Visible, true);
        setOpacity(to == Look.Ghost ? _opacity : 1f);
    }

    /// <summary>The render components of a block's subparts (doors, turret heads, wheels) and theirs.</summary>
    public static IEnumerable<BlockSubpartRenderComponent> Subparts(Entity entity)
    {
        if (entity.TryGet<HierarchyComponent>(default)?.Children is not { } children) yield break;
        foreach (var child in children.ToList())
        {
            if (child is null) continue;
            if (child.TryGet<BlockSubpartRenderComponent>(default) is { } subpart) yield return subpart;
            foreach (var nested in Subparts(child)) yield return nested;
        }
    }

    public static ModelEntity? Model(object owner)
    {
        ModelEntity model;
        if (owner is BlockSubpartRenderComponent subpart)
        {
            if (SubpartRendererField!.GetValue(subpart) is null) return null; // destroyed
            model = subpart.FullRenderEntity;
        }
        else if (owner is BlockRenderComponent block && RendererField!.GetValue(block) is BlockModelRenderer renderer)
            model = renderer.FullRenderModel;
        else
            return null;
        return model.IsValid ? model : null;
    }

    private static ArmorRenderSector? SectorOf(object record)
    {
        _sectorField ??= record.GetType().GetField("RenderSector", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return _sectorField?.GetValue(record) as ArmorRenderSector;
    }
}
