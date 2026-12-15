// FNS Build Tools (vanilla mod): how overlays change the picture. Port of the plugin's OverlayEngine.cs, by reflection:
// ghosts or hides block models, their subparts and 8 m armour sectors (ModelEntity / ArmorRenderSector SetOpacity and
// SetRenderFlagsState(Visible), verified for the plugin in 4.0 and for mod scripts in 4.1.1.97) and adds highlights
// (IHighlightable.AddHighlight). Nothing is sent or saved; hidden or ghosted blocks still collide.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>
/// Applies looks to the renderer: ghosts or hides block models, their subparts and armour sectors, and adds highlights.
/// Keeps looks on models the game rebuilds (new render id) and sectors it re-meshes; gives everything back on Restore.
/// </summary>
internal sealed class RenderLooks
{
    private const string Client = "Game2.Client";

    private readonly Dictionary<object, Applied> _models = new Dictionary<object, Applied>(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, Look> _sectors = new Dictionary<object, Look>(ReferenceEqualityComparer.Instance);
    private readonly List<IDisposable> _highlights = new List<IDisposable>();
    private List<GridRef> _grids = new List<GridRef>();
    private Func<BoundingBoxI, Look>? _sectorLook;
    private object? _visible;
    private int _failures;
    private Exception? _firstFailure;

    public float Opacity { get; private set; } = 0.25f;

    public (int Models, int Sectors, int Highlights) Counts => (_models.Count, _sectors.Count, _highlights.Count);

    public void SetOpacity(float opacity)
    {
        Opacity = opacity;
        foreach (KeyValuePair<object, Applied> kv in _models)
            if (kv.Value.Look == Look.Ghost && Model(kv.Key) is { } model)
                Try(() => Rf.Call(model, "SetOpacity", opacity));

        foreach (KeyValuePair<object, Look> kv in _sectors)
            if (kv.Value == Look.Ghost)
                Try(() => Rf.Call(kv.Key, "SetOpacity", opacity));
    }

    /// <summary>Applies new looks to <paramref name="grids"/>; anything no longer wanted goes back to normal.</summary>
    public void Apply(List<GridRef> grids, Func<object, Look>? blockLook, Func<BoundingBoxI, Look>? sectorLook,
        List<(object Block, ColorSRGB Color, bool Pulse)>? highlights)
    {
        foreach (IDisposable h in _highlights)
            Try(h.Dispose);

        _highlights.Clear();
        _grids = grids;
        _sectorLook = sectorLook;
        Type renderType = Rf.TypeOf("Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockRenderComponent", Client);
        var wanted = new Dictionary<object, Look>(ReferenceEqualityComparer.Instance);
        if (blockLook != null)
        {
            foreach (GridRef grid in grids)
            {
                foreach (object block in grid.Blocks())
                {
                    Look look = blockLook(block);
                    if (look == Look.Normal || Rf.TryGetValue(block, "Entity") is not Entity entity)
                        continue;

                    object? render = Rf.Component(entity, renderType);
                    if (render != null)
                        wanted[render] = look;

                    foreach (object subpart in Subparts(entity))
                        wanted[subpart] = look;
                }
            }
        }

        foreach (KeyValuePair<object, Applied> kv in new List<KeyValuePair<object, Applied>>(_models))
        {
            if (wanted.ContainsKey(kv.Key))
                continue;

            Try(() => Transition(kv.Key, kv.Value, Look.Normal));
            _models.Remove(kv.Key);
        }

        foreach (KeyValuePair<object, Look> kv in wanted)
        {
            if (!_models.TryGetValue(kv.Key, out Applied? state))
                _models[kv.Key] = state = new Applied { Look = Look.Normal };

            state.Desired = kv.Value;
        }

        if (highlights != null)
            AddHighlights(highlights, renderType);

        KeepApplied(true);
    }

    /// <summary>Re-applies looks to rebuilt models and re-meshed sectors.</summary>
    public void KeepApplied(bool force)
    {
        foreach (KeyValuePair<object, Applied> kv in _models)
        {
            if (Model(kv.Key) is not { } model)
                continue;

            object? id = Rf.TryGetValue(model, "Id");
            if (!Equals(id, kv.Value.Id))
            {
                // A rebuilt model starts normal: visible and opaque.
                kv.Value.Id = id;
                kv.Value.Look = Look.Normal;
            }

            if (kv.Value.Look != kv.Value.Desired || force)
                Try(() => Transition(kv.Key, kv.Value, kv.Value.Desired));
        }

        Type armourType = Rf.TypeOf("Keen.Game2.Client.WorldObjects.CubeGrids.ArmorRenderComponent", Client);
        var current = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (GridRef grid in _grids)
        {
            if (grid.Closing || Rf.Component(grid.Entity, armourType) is not { } armour || Rf.TryGetValue(armour, "_sectorUpdateRecords") is not IDictionary records)
                continue;

            foreach (DictionaryEntry entry in records)
            {
                if (entry.Value == null || Rf.TryGetValue(entry.Value, "RenderSector") is not { } sector)
                    continue;

                current.Add(sector);
                Look desired = _sectorLook != null && Rf.TryGetValue(sector, "RegionCellRange") is BoundingBoxI range ? _sectorLook(range) : Look.Normal;
                Look had = _sectors.TryGetValue(sector, out Look look) ? look : Look.Normal;
                if (had != desired || (force && desired != Look.Normal))
                    Try(() => SetLook(sector, had, desired));

                if (desired == Look.Normal)
                    _sectors.Remove(sector);
                else
                    _sectors[sector] = desired;
            }
        }

        foreach (object gone in new List<object>(_sectors.Keys))
            if (!current.Contains(gone))
                _sectors.Remove(gone);
    }

    /// <summary>Gives everything back its normal look; each item on its own so one failure cannot strand the rest.</summary>
    public void Restore()
    {
        foreach (IDisposable h in _highlights)
            Try(h.Dispose);

        foreach (KeyValuePair<object, Applied> kv in _models)
            Try(() => Transition(kv.Key, kv.Value, Look.Normal));

        foreach (KeyValuePair<object, Look> kv in _sectors)
            Try(() => SetLook(kv.Key, kv.Value, Look.Normal));

        _highlights.Clear();
        _models.Clear();
        _sectors.Clear();
        _grids = new List<GridRef>();
        if (_failures > 0)
            BtLog.Info("Overlay: " + _failures + " item(s) could not be reset (" + _firstFailure?.GetType().Name + " " + _firstFailure?.Message + "); they were likely already gone");

        _failures = 0;
        _firstFailure = null;
    }

    private void AddHighlights(List<(object Block, ColorSRGB Color, bool Pulse)> highlights, Type renderType)
    {
        Type propertiesType = Rf.TypeOf("Keen.VRage.Render.Data.HighlightProperties", "VRage.Render");
        foreach ((object block, ColorSRGB color, bool pulse) in highlights)
        {
            if (Rf.TryGetValue(block, "Entity") is not Entity entity || Rf.Component(entity, renderType) is not { } render)
                continue;

            Try(() =>
            {
                object properties = Activator.CreateInstance(propertiesType, color, pulse ? 1f : 0f)
                    ?? throw new MissingMemberException(propertiesType.Name, ".ctor(ColorSRGB, float)");
                if (Rf.Call(render, "AddHighlight", properties, null) is IDisposable handle)
                    _highlights.Add(handle);
            });
        }
    }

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
        if (Model(owner) is not { } model)
            return;

        SetLook(model, state.Look, to);
        state.Look = to;
        state.Id = Rf.TryGetValue(model, "Id");
    }

    /// <summary>Changes only what differs: visibility for Hidden, opacity for Ghost.</summary>
    private void SetLook(object target, Look from, Look to)
    {
        _visible ??= Enum.Parse(Rf.TypeOf("Keen.VRage.Render.Data.RenderFlags", "VRage.Render"), "Visible");
        if (to == Look.Hidden)
        {
            Rf.Call(target, "SetRenderFlagsState", _visible, false);
            return;
        }

        if (from == Look.Hidden)
            Rf.Call(target, "SetRenderFlagsState", _visible, true);

        Rf.Call(target, "SetOpacity", to == Look.Ghost ? Opacity : 1f);
    }

    /// <summary>The render components of a block's subparts (doors, turret heads, wheels) and theirs.</summary>
    private static List<object> Subparts(Entity entity)
    {
        var list = new List<object>();
        Type subpartType = Rf.TypeOf("Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockSubpartRenderComponent", Client);
        Collect(entity, subpartType, list, 0);
        return list;
    }

    private static void Collect(Entity entity, Type subpartType, List<object> list, int depth)
    {
        if (depth > 8 || entity.TryGet<HierarchyComponent>(default)?.Children is not IEnumerable children)
            return;

        foreach (object? child in children)
        {
            if (child is not Entity c)
                continue;

            object? subpart = Rf.Component(c, subpartType);
            if (subpart != null)
                list.Add(subpart);

            Collect(c, subpartType, list, depth + 1);
        }
    }

    /// <summary>The ModelEntity (boxed) of a block or subpart render component, or null when it has none.</summary>
    private static object? Model(object owner)
    {
        object? renderer = Rf.TryGetValue(owner, "_renderer");
        if (renderer == null)
            return null;

        object? model = owner.GetType().Name == "BlockSubpartRenderComponent" ? Rf.TryGetValue(owner, "FullRenderEntity") : Rf.TryGetValue(renderer, "FullRenderModel");
        return model != null && Rf.TryGetValue(model, "IsValid") is true ? model : null;
    }

    private sealed class Applied
    {
        public Look Look;
        public Look Desired;
        public object? Id;
    }
}
