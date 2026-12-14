// FNS Build Tools (vanilla mod): overlays. Port of the plugin's OverlayEngine.cs, OverlayController.cs, SectionOverlay.cs,
// ConveyorOverlay.cs/ConveyorScan.cs (networks only) and AsymmetryController.cs, by reflection:
// - ghost or hide block models, their subparts and 8 m armour sectors (ModelEntity / ArmorRenderSector SetOpacity and
//   SetRenderFlagsState(Visible), verified for the plugin in 4.0 and for mod scripts in 4.1.1.97);
// - highlight blocks (IHighlightable.AddHighlight) and draw outlines and labels through Ui3dDraw (every frame, also with
//   empty hands; the plugin drew only while a block was equipped).
// One overlay at a time; a grid change recomputes it (four times a second at most). Nothing is sent or saved; hidden or
// ghosted blocks still collide. Not ported (plugin only): conveyor port problem marks, trace, split preview, weak points,
// leak finder, construction, exhaust, turret arcs, rooms, access, find, snapshot diff and the left/right counterpart
// rule of the asymmetry finder.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools.Mod;

/// <summary>Which overlay runs.</summary>
internal enum OverlayKind
{
    None,
    Conveyor,
    Section,
    Asymmetry,
}

/// <summary>Runs one overlay at a time (UI thread).</summary>
internal sealed class Overlays
{
    private const int MaxDrawnBoxes = 500;
    private static readonly TimeSpan RecheckEvery = TimeSpan.FromMilliseconds(250);

    private static readonly ColorSRGB Cyan = new ColorSRGB(0x23, 0xD2, 0xFF, 0xFF);
    private static readonly ColorSRGB Red = new ColorSRGB(0xE0, 0x3C, 0x31, 0xFF);
    private static readonly ColorSRGB Yellow = new ColorSRGB(0xF2, 0xC9, 0x4C, 0xFF);
    private static readonly ColorSRGB Magenta = new ColorSRGB(0xE0, 0x40, 0xE0, 0xFF);
    private static readonly ColorSRGB Behind = new ColorSRGB(0xF2, 0xF2, 0xF2, 0x50);

    private static readonly ColorSRGB[] Networks =
    {
        new ColorSRGB(0x35, 0x84, 0xC4, 0xFF), new ColorSRGB(0xE9, 0x65, 0x12, 0xFF), new ColorSRGB(0xF2, 0xC9, 0x4C, 0xFF),
        new ColorSRGB(0x42, 0xB7, 0x7B, 0xFF), new ColorSRGB(0xC0, 0x40, 0xD0, 0xFF), new ColorSRGB(0x3C, 0xD0, 0xD0, 0xFF),
        new ColorSRGB(0x9A, 0xD0, 0x3C, 0xFF), new ColorSRGB(0x80, 0x60, 0xE0, 0xFF),
    };

    private readonly RenderLooks _looks = new RenderLooks();
    private readonly List<(GridRef Grid, int Version)> _grids = new List<(GridRef, int)>();
    private readonly List<(GridRef Grid, CellBox Box, ColorSRGB Color, float Thickness)> _boxes = new List<(GridRef, CellBox, ColorSRGB, float)>();
    private readonly List<(GridRef Grid, Vector3D A, Vector3D B)> _lines = new List<(GridRef, Vector3D, Vector3D)>();
    private readonly List<(GridRef Grid, Vector3D At, string Text, ColorSRGB Color)> _texts = new List<(GridRef, Vector3D, string, ColorSRGB)>();
    private GridRef? _root;
    private SectionCut _cut;
    private int?[]? _planes;
    private DateTime _nextCheck;
    private DateTime _lastScan;

    public Overlays()
    {
        Ui3dDraw.Session.Add(Draw);
    }

    public OverlayKind Current { get; private set; }

    public string Summary { get; private set; } = string.Empty;

    /// <summary>Ghost opacity, 0 (invisible) to 1 (solid); applies at once.</summary>
    public float Opacity
    {
        get => _looks.Opacity;
        set => _looks.SetOpacity(Math.Clamp(value, 0f, 1f));
    }

    public bool Is(OverlayKind kind) => Current == kind;

    /// <summary>Block models, armour sectors and highlights currently changed (self-test).</summary>
    public (int Models, int Sectors, int Highlights) Applied => _looks.Counts;

    public string ToggleConveyor() => Toggle(OverlayKind.Conveyor, () => BtGame.RequireTarget());

    public string ToggleAsymmetry() => Toggle(OverlayKind.Asymmetry, () => BtGame.RequireTarget());

    /// <summary>
    /// Section view on the target grid along the axis you face: the plane goes through your position (or the grid's
    /// middle when you are outside it) and the half between you and the plane is hidden.
    /// </summary>
    public string ToggleSection() => Toggle(OverlayKind.Section, () =>
    {
        GridRef grid = BtGame.RequireTarget();
        _cut = CutFromCamera(grid, null);
        return grid;
    });

    public string FlipSection()
    {
        RequireSection();
        _cut = _cut.Flipped();
        return Recompute();
    }

    public string ToggleSlab()
    {
        RequireSection();
        _cut = _cut.WithSlab(_cut.Slab == null ? SectionCut.DefaultSlab : null);
        return Recompute();
    }

    /// <summary>Moves the cut one cell the way you face (or against it).</summary>
    public string NudgeSection(int direction)
    {
        RequireSection();
        int away = 1;
        if (BtGame.Camera() is { } camera && _root != null)
        {
            Vector3D local = WorldTransform.TransformDirectionInv(new Vector3D(Vector3.Transform(new Vector3(0, 0, -1), camera.Orientation)), _root.Transform);
            double along = _cut.Axis == 0 ? local.X : _cut.Axis == 1 ? local.Y : local.Z;
            away = along < 0 ? -1 : 1;
        }

        _cut = _cut.Moved(direction * away);
        return Recompute();
    }

    /// <summary>Stops the running overlay and gives every block its normal look.</summary>
    public string Stop()
    {
        OverlayKind was = Current;
        Current = OverlayKind.None;
        _root = null;
        _grids.Clear();
        ClearDrawing();
        _looks.Restore();
        Summary = string.Empty;
        return was == OverlayKind.None ? "No overlay is running" : Name(was) + " off";
    }

    /// <summary>Four times a second: recompute when a grid changed; keep looks on rebuilt models.</summary>
    public void Tick()
    {
        if (Current == OverlayKind.None || DateTime.UtcNow < _nextCheck)
            return;

        _nextCheck = DateTime.UtcNow + RecheckEvery;
        try
        {
            if (_root == null || _root.Closing)
            {
                Stop();
                return;
            }

            bool changed = false;
            foreach ((GridRef grid, int version) in _grids)
                changed |= grid.Closing || grid.Version != version;

            // The asymmetry finder also follows the planes and repaints (paint does not bump the version).
            if (Current == OverlayKind.Asymmetry)
                changed |= !SamePlanes(_root.Planes(), _planes) || DateTime.UtcNow - _lastScan > TimeSpan.FromSeconds(3);

            if (changed)
                Recompute();
            else
                _looks.KeepApplied(false);
        }
        catch (Exception error)
        {
            BtLog.Info("Overlay stopped: " + error);
            Stop();
            Fns.ModUi.FnsUi.Session.Toast("Overlay stopped (" + error.GetType().Name + "). Check the SE2 log");
        }
    }

    private string Toggle(OverlayKind kind, Func<GridRef> target)
    {
        if (Current == kind)
            return Stop();

        GridRef root = target();
        Stop();
        Current = kind;
        _root = root;
        try
        {
            return Recompute();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private string Recompute()
    {
        GridRef root = _root ?? throw new InvalidOperationException("No overlay is running");
        List<GridRef> grids = Current == OverlayKind.Section || Current == OverlayKind.Asymmetry ? new List<GridRef> { root } : root.Ship();
        _grids.Clear();
        foreach (GridRef g in grids)
            _grids.Add((g, g.Version));

        ClearDrawing();
        _lastScan = DateTime.UtcNow;
        switch (Current)
        {
            case OverlayKind.Conveyor:
                Summary = ComputeConveyor(grids);
                break;

            case OverlayKind.Section:
                Summary = ComputeSection(root);
                break;

            case OverlayKind.Asymmetry:
                Summary = ComputeAsymmetry(root);
                break;
        }

        return Name(Current) + ": " + Summary;
    }

    // ---- Section view ----

    private string ComputeSection(GridRef grid)
    {
        SectionCut cut = _cut;
        _looks.Apply(new List<GridRef> { grid },
            block =>
            {
                BoundingBoxI b = BtGame.Aabb(block);
                return cut.BlockLook(b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z);
            },
            r => cut.SectorLook(r.Min.X, r.Min.Y, r.Min.Z, r.Max.X, r.Max.Y, r.Max.Z),
            null);
        GridSpans spans = grid.Bounds();
        DrawPlane(grid, spans, cut.Axis, cut.Boundary);
        if (cut.Slab is { } slab)
            DrawPlane(grid, spans, cut.Axis, cut.Boundary + slab);

        (int u, int v) = Others(cut.Axis);
        CellSpan su = spans.Get(u), sv = spans.Get(v);
        _texts.Add((grid, Point(cut.Axis, cut.Boundary - 0.5, u, (su.Min + su.Max) / 2.0, v, sv.Max + 1.5), cut.Describe(), Cyan));
        return cut.Describe() + ". Armour in 8 m sectors: wholly cut sectors hidden, crossed ones ghosted";
    }

    private SectionCut CutFromCamera(GridRef grid, int? slab)
    {
        WorldTransform camera = BtGame.Camera() ?? throw new InvalidOperationException("Camera direction is unavailable");
        Vector3D local = WorldTransform.TransformDirectionInv(new Vector3D(Vector3.Transform(new Vector3(0, 0, -1), camera.Orientation)), grid.Transform);
        (int axis, int sign) = Nudge.FacingAxis(local.X, local.Y, local.Z);
        CellSpan span = grid.Bounds().Get(axis);
        int boundary;
        try
        {
            Vector3I cell = BtGame.PlayerCell(grid);
            int at = axis == 0 ? cell.X : axis == 1 ? cell.Y : cell.Z;
            boundary = at >= span.Min && at <= span.Max ? at : (span.Min + span.Max + 1) / 2;
        }
        catch (InvalidOperationException)
        {
            boundary = (span.Min + span.Max + 1) / 2;
        }

        // Looking along +axis puts you on the - side: hide the - side (between you and the plane).
        return new SectionCut(axis, boundary, sign > 0 ? -1 : +1, slab);
    }

    private void RequireSection()
    {
        if (Current != OverlayKind.Section)
            throw new InvalidOperationException("Section view is off. Turn it on first");
    }

    private void DrawPlane(GridRef grid, GridSpans spans, int axis, int boundary)
    {
        (int u, int v) = Others(axis);
        CellSpan su = spans.Get(u), sv = spans.Get(v);
        double[] us = { su.Min - 0.5, su.Max + 0.5, su.Max + 0.5, su.Min - 0.5 };
        double[] vs = { sv.Min - 0.5, sv.Min - 0.5, sv.Max + 0.5, sv.Max + 0.5 };
        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) % 4;
            _lines.Add((grid, Point(axis, boundary - 0.5, u, us[i], v, vs[i]), Point(axis, boundary - 0.5, u, us[j], v, vs[j])));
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

    // ---- Asymmetry finder ----

    private string ComputeAsymmetry(GridRef grid)
    {
        int?[] planes = grid.Planes();
        _planes = planes;
        if (planes[0] == null && planes[1] == null && planes[2] == null)
            throw new InvalidOperationException("No symmetry planes on this grid. Set some first (Symmetry ring)");

        var boxes = new List<CellBox>();
        var types = new List<object?>();
        var paints = new List<object?>();
        foreach (object block in grid.Blocks())
        {
            boxes.Add(BtGame.ToCellBox(BtGame.Aabb(block)));
            types.Add(Rf.TryGetValue(block, "Definition"));
            paints.Add(Rf.TryGetValue(block, "Color"));
        }

        List<AsymmetryIssue> issues = Asymmetry.Find(boxes, types, paints, planes);
        var flagged = new Dictionary<int, AsymmetryKind>();
        var ghosts = new HashSet<CellBox>();
        foreach (AsymmetryIssue issue in issues)
        {
            if (!flagged.ContainsKey(issue.Block))
                flagged[issue.Block] = issue.Kind;

            if (issue.Kind == AsymmetryKind.Missing)
                ghosts.Add(issue.Expected);
        }

        int missing = 0, different = 0, paint = 0;
        foreach (KeyValuePair<int, AsymmetryKind> f in flagged)
        {
            ColorSRGB color = f.Value == AsymmetryKind.Missing ? Red : f.Value == AsymmetryKind.DifferentBlock ? Yellow : Magenta;
            if (f.Value == AsymmetryKind.Missing)
                missing++;
            else if (f.Value == AsymmetryKind.DifferentBlock)
                different++;
            else
                paint++;

            _boxes.Add((grid, boxes[f.Key], color, 3f));
        }

        foreach (CellBox ghost in ghosts)
            _boxes.Add((grid, ghost, Behind, 1.5f));

        var active = new List<string>();
        for (int a = 0; a < 3; a++)
            if (planes[a] != null)
                active.Add("XYZ"[a].ToString());

        string across = string.Join("/", active);
        return flagged.Count == 0
            ? "Symmetric across " + across + ": every block has its mirror"
            : string.Format(CultureInfo.InvariantCulture, "Asymmetry across {0}: {1} without a mirror (red), {2} different block (yellow), {3} different paint (magenta)",
                across, missing, different, paint);
    }

    private static bool SamePlanes(int?[] a, int?[]? b) => b != null && a[0] == b[0] && a[1] == b[1] && a[2] == b[2];

    // ---- Conveyor view ----

    private string ComputeConveyor(List<GridRef> grids)
    {
        Type conveyorType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors.ConveyorComponent", BtGame.Sim);
        Dictionary<object, int> networkOf = ConveyorNetworks(grids);
        var conveyors = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var networkOfBlock = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var sizes = new Dictionary<int, int>();
        int isolated = -1;
        foreach (GridRef grid in grids)
        {
            foreach (object block in grid.Blocks())
            {
                if (Rf.TryGetValue(block, "Entity") is not Entity entity || Rf.Component(entity, conveyorType) == null)
                    continue;

                conveyors.Add(block);
                int network = networkOf.TryGetValue(entity.DEntity, out int n) ? n : isolated--;
                networkOfBlock[block] = network;
                sizes[network] = sizes.TryGetValue(network, out int s) ? s + 1 : 1;
            }
        }

        // Largest network first gets FNS blue; single blocks linked to nothing pulse red.
        var order = new List<KeyValuePair<int, int>>(sizes);
        order.Sort((a, b) => b.Value.CompareTo(a.Value));
        var rank = new Dictionary<int, int>();
        int next = 0;
        foreach (KeyValuePair<int, int> kv in order)
            rank[kv.Key] = kv.Value == 1 && sizes.Count > 1 ? -1 : next++;

        var highlights = new List<(object Block, ColorSRGB Color, bool Pulse)>();
        foreach (KeyValuePair<object, int> kv in networkOfBlock)
        {
            int r = rank[kv.Value];
            highlights.Add((kv.Key, r < 0 ? Red : Networks[r % Networks.Length], r < 0));
        }

        _looks.Apply(grids, block => conveyors.Contains(block) ? Look.Normal : Look.Ghost, _ => Look.Ghost, highlights);
        int lone = 0;
        foreach (int r in rank.Values)
            if (r < 0)
                lone++;

        return string.Format(CultureInfo.InvariantCulture, "{0} conveyor block{1} in {2} network{3}{4}{5}",
            conveyors.Count, conveyors.Count == 1 ? string.Empty : "s", next, next == 1 ? string.Empty : "s",
            lone > 0 ? ", " + lone + " linked to nothing (pulsing red)" : string.Empty,
            grids.Count > 1 ? " (" + grids.Count + " grids: the target and its subgrids or docked ships)" : string.Empty);
    }

    /// <summary>Network id per block entity (DEntity): each grid's conveyor groups, merged across grids where the game links them.</summary>
    private static Dictionary<object, int> ConveyorNetworks(List<GridRef> grids)
    {
        Type systemType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors.ConveyorSystemComponent", BtGame.Sim);
        var parent = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        var systems = new List<object>();
        foreach (GridRef grid in grids)
        {
            object? system = Rf.Component(grid.Entity, systemType);
            if (system == null)
                continue;

            systems.Add(system);
            if (Rf.TryGetValue(system, "_groups") is IEnumerable groups)
                foreach (object? g in groups)
                    if (g != null)
                        parent[g] = g;
        }

        object Find(object g)
        {
            while (!ReferenceEquals(parent[g], g))
                g = parent[g] = parent[parent[g]];

            return g;
        }

        foreach (object system in systems)
        {
            try
            {
                object? connections = Rf.TryGetValue(system, "ConveyorGroupConnections");
                if (Rf.TryGetValue(connections, "Groups") is not IEnumerable clusters)
                    continue;

                foreach (object? cluster in clusters)
                {
                    object? first = null;
                    if (cluster is not IEnumerable members)
                        continue;

                    foreach (object? member in members)
                    {
                        object? group = Rf.TryGetValue(member, "Group");
                        if (group == null || !parent.ContainsKey(group))
                            continue;

                        if (first == null)
                        {
                            first = group;
                            continue;
                        }

                        object ra = Find(first), rb = Find(group);
                        if (!ReferenceEquals(ra, rb))
                            parent[ra] = rb;
                    }
                }
            }
            catch (Exception error)
            {
                BtLog.Info("Conveyors: cross-grid links unavailable (" + error.GetType().Name + "); each grid's networks are shown separately");
            }
        }

        var ids = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var networkOf = new Dictionary<object, int>();
        foreach (object group in new List<object>(parent.Keys))
        {
            object root = Find(group);
            if (!ids.TryGetValue(root, out int id))
                ids[root] = id = ids.Count;

            if (Rf.TryGetValue(group, "Blocks") is IEnumerable members)
                foreach (object? member in members)
                    if (member != null)
                        networkOf[member] = id;
        }

        return networkOf;
    }

    // ---- Drawing ----

    private void ClearDrawing()
    {
        _boxes.Clear();
        _lines.Clear();
        _texts.Clear();
    }

    private void Draw(Ui3dDraw draw)
    {
        if (Current == OverlayKind.None)
            return;

        int drawn = 0;
        foreach ((GridRef grid, CellBox box, ColorSRGB color, float thickness) in _boxes)
        {
            if (drawn++ >= MaxDrawnBoxes || grid.Closing)
                break;

            draw.Box(BtGame.CellBoxWorld(box, grid.Transform), color, thickness, Behind);
        }

        foreach ((GridRef grid, Vector3D a, Vector3D b) in _lines)
        {
            if (grid.Closing)
                continue;

            WorldTransform wt = grid.Transform;
            draw.Line(BtGame.CellToWorld(a.X, a.Y, a.Z, wt), BtGame.CellToWorld(b.X, b.Y, b.Z, wt), Cyan, 3f);
        }

        foreach ((GridRef grid, Vector3D at, string text, ColorSRGB color) in _texts)
        {
            if (!grid.Closing)
                draw.Text(BtGame.CellToWorld(at.X, at.Y, at.Z, grid.Transform), text, color);
        }
    }

    private static string Name(OverlayKind kind) => kind == OverlayKind.Conveyor ? "Conveyor view" : kind == OverlayKind.Section ? "Section view" : kind == OverlayKind.Asymmetry ? "Asymmetry finder" : "Overlay";
}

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
