using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Core.Render;
using Keen.VRage.Render.Contracts;

namespace Farvane.BuildTools;

/// <summary>A view over a grid (and usually its ship group) that ghosts, hides, highlights and outlines.</summary>
internal abstract class Overlay
{
    protected Overlay(CubeGridComponent root) => Root = new WeakReference<CubeGridComponent>(root);

    public WeakReference<CubeGridComponent> Root { get; }
    public abstract string Name { get; }
    /// <summary>Cover the root's ship group (rotors, pistons, hinges, connectors) or the root grid only.</summary>
    public virtual bool IncludeGroup => true;
    /// <summary>Set to force a recompute on the next tick (settings changed, aim moved).</summary>
    public bool Dirty { get; set; }
    /// <summary>
    /// Recompute when a grid of the group changes (blocks placed or removed). Heavy overlays (whole-grid flood fills)
    /// say false: a change only marks them out of date, and Refresh recomputes, so building does not stutter.
    /// </summary>
    public virtual bool RecomputeOnChange => true;
    /// <summary>Called every tick before change detection; may set <see cref="Dirty"/>.</summary>
    public virtual void Poll() { }
    public abstract OverlayFrame Compute(IReadOnlyList<CubeGridComponent> grids);
}

/// <summary>
/// Runs one overlay at a time on the UI thread: computes it, applies it through <see cref="OverlayEngine"/>,
/// recomputes when a grid in the group changes (block storage version, group membership) or the overlay asks,
/// and draws its outlines in the block placer's per-frame draw job (visible while a block is equipped).
/// </summary>
internal sealed class OverlayController : IDisposable
{
    private const string Label = "[FNS Build Tools] ";
    private const string HarmonyId = SymmetryController.OwnerId + ".overlays";
    private const int MaxDrawnBoxes = 500;

    private static readonly AccessTools.FieldRef<BlockPlacerEntityComponent, UI3DSessionComponent> Ui3d =
        Reflect.FieldRef<BlockPlacerEntityComponent, UI3DSessionComponent>("_ui3D");
    private static readonly ColorSRGB ColorBehind = new(0xF2, 0xF2, 0xF2, 0x50);

    private static OverlayController? _instance;
    private readonly Harmony? _harmony;
    private readonly string? _unavailable;
    private readonly OverlayEngine _engine;
    private readonly List<(WeakReference<CubeGridComponent> Grid, int Version)> _grids = new();
    private Overlay? _current;
    private OverlayFrame? _frame;
    private DispatcherTimer? _timer;
    private int _drawFailed;
    private float _opacity;
    private bool _stale;

    public OverlayController(SymmetryController context, float opacity)
    {
        Context = context;
        _opacity = Math.Clamp(opacity, 0f, 1f);
        _engine = new OverlayEngine(_opacity);
        if (!context.IsSupported) return;
        try
        {
            if (OverlayEngine.Unavailable is { } missing) throw new InvalidOperationException(missing + " not found");
            var draw = AccessTools.Method(typeof(BlockPlacerEntityComponent), "DrawBlockPlacement", Type.EmptyTypes)
                ?? throw new InvalidOperationException("Block placer draw hook not found");
            _harmony = new Harmony(HarmonyId);
            _harmony.Patch(draw, postfix: new HarmonyMethod(typeof(OverlayController), nameof(OnDraw)));
            _instance = this;
        }
        catch (Exception error)
        {
            _unavailable = "Overlays unavailable in this game build (" + error.Message + ")";
            Log.Default.WriteLine(Label + _unavailable);
            _harmony?.UnpatchAll(HarmonyId);
        }
    }

    public SymmetryController Context { get; }

    /// <summary>Ghost opacity, 0 (invisible) to 1 (solid). Applies at once.</summary>
    public float Opacity
    {
        get => _opacity;
        set
        {
            _opacity = Math.Clamp(value, 0f, 1f);
            _engine.SetOpacity(_opacity);
        }
    }

    public Overlay? Current => _current;
    public T? CurrentAs<T>() where T : Overlay => _current as T;

    /// <summary>"Conveyor view (live): ..." for the tools screen, or null when no overlay runs.</summary>
    public string? Summary => _current is { } overlay && Volatile.Read(ref _frame) is { } frame
        ? overlay.Name + (_stale ? " (out of date: blocks changed; press Refresh)" : overlay.RecomputeOnChange ? " (live)" : "") + ": " + frame.Summary
        : null;

    /// <summary>The running overlay no longer matches the grid (it does not recompute on change).</summary>
    public bool Stale => _stale;

    public void RequireAvailable()
    {
        if (_unavailable is not null) throw new InvalidOperationException(_unavailable);
    }

    /// <summary>Starts <paramref name="overlay"/>, replacing any running one. Call on the UI thread.</summary>
    public string Start(Overlay overlay)
    {
        RequireAvailable();
        Stop();
        _current = overlay;
        var frame = Recompute();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        return overlay.Name + ": " + frame.Summary;
    }

    /// <summary>Stops the running overlay and gives every block its normal look.</summary>
    public string Stop()
    {
        var name = _current?.Name;
        _timer?.Stop();
        _timer = null;
        _current = null;
        _stale = false;
        Volatile.Write(ref _frame, null);
        _grids.Clear();
        try
        {
            _engine.Restore();
        }
        catch (Exception error)
        {
            Log.Default.WriteLine(Label + "Overlay restore failed: " + error.GetType().Name + " " + error.Message);
        }
        return name is null ? "No overlay was on" : name + " off";
    }

    /// <summary>Recomputes the running overlay now (after a setting changed).</summary>
    public string Refresh()
    {
        if (_current is null) throw new InvalidOperationException("No overlay is on");
        return _current.Name + ": " + Recompute().Summary;
    }

    private OverlayFrame Recompute()
    {
        var overlay = _current ?? throw new InvalidOperationException("No overlay is on");
        if (!overlay.Root.TryGetTarget(out var root) || root.GridClosing) throw new InvalidOperationException("The grid is gone");
        var grids = overlay.IncludeGroup ? GroupOf(root) : new List<CubeGridComponent> { root };
        _grids.Clear();
        foreach (var g in grids) _grids.Add((new WeakReference<CubeGridComponent>(g), g.CubeBlockStorage.Version));
        overlay.Dirty = false;
        _stale = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var frame = overlay.Compute(grids);
        var computeMs = watch.ElapsedMilliseconds;
        _engine.Apply(frame, grids);
        var applyMs = watch.ElapsedMilliseconds - computeMs;
        if (computeMs + applyMs > 50)
            Log.Default.WriteLine(Label + overlay.Name + ": compute " + computeMs + " ms, apply " + applyMs + " ms (" + grids.Count + " grid(s))");
        Volatile.Write(ref _frame, frame);
        return frame;
    }

    private void Tick()
    {
        var overlay = _current;
        if (overlay is null) return;
        try
        {
            if (!overlay.Root.TryGetTarget(out var root) || root.GridClosing)
            {
                Stop();
                return;
            }
            overlay.Poll();
            if (overlay.Dirty) Recompute();
            else if (!_stale && Changed(root, overlay.IncludeGroup))
            {
                if (overlay.RecomputeOnChange) Recompute();
                else
                {
                    _stale = true;
                    _engine.KeepApplied();
                }
            }
            else _engine.KeepApplied();
        }
        catch (Exception error)
        {
            Log.Default.WriteLine(Label + overlay.Name + " refresh failed: " + error);
            Stop();
        }
    }

    private bool Changed(CubeGridComponent root, bool includeGroup)
    {
        foreach (var (gridRef, version) in _grids)
            if (!gridRef.TryGetTarget(out var g) || g.GridClosing || g.CubeBlockStorage.Version != version) return true;
        if (!includeGroup) return false;
        var current = GroupOf(root);
        return current.Count != _grids.Count ||
            current.Any(g => !_grids.Any(k => k.Grid.TryGetTarget(out var known) && ReferenceEquals(known, g)));
    }

    /// <summary>Computes <paramref name="overlay"/> once without showing it (the preflight check reads its summary and issues).</summary>
    public OverlayFrame Evaluate(Overlay overlay)
    {
        RequireAvailable();
        if (!overlay.Root.TryGetTarget(out var root) || root.GridClosing) throw new InvalidOperationException("The grid is gone");
        return overlay.Compute(overlay.IncludeGroup ? GroupOf(root) : new List<CubeGridComponent> { root });
    }

    /// <summary>The root grid first, then the rest of its ship group (rotors, pistons, hinges, connectors).</summary>
    public static List<CubeGridComponent> GroupOf(CubeGridComponent root)
    {
        var grids = new List<CubeGridComponent> { root };
        foreach (var entity in root.GetAllGridsInShip())
        {
            if (entity?.TryGet<CubeGridComponent>(default) is not { GridClosing: false } grid) continue;
            if (!grids.Any(g => ReferenceEquals(g, grid))) grids.Add(grid);
        }
        return grids;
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
                Log.Default.WriteLine(Label + "Overlay outlines disabled after an error: " + error);
        }
    }

    private void Draw(BlockPlacerEntityComponent placer)
    {
        var frame = Volatile.Read(ref _frame);
        if (frame is null || frame.Drawings.Count == 0) return;
        var ui3d = Ui3d(placer);
        if (ui3d is null) return;
        Font font = placer.Definition.BuildDimensionsFont;
        var boxes = 0;
        foreach (var drawing in frame.Drawings)
        {
            if (!drawing.Grid.TryGetTarget(out var grid) || grid.GridClosing) continue;
            var wt = EntityTransformFunctions.GetWorldTransform(grid.Entity.Data);
            foreach (var (cells, color, thickness) in drawing.Boxes)
            {
                if (boxes++ >= MaxDrawnBoxes) break;
                UI3DDefaultRendering.DrawSelectionOutline(ui3d, CubeGridCoords.GridToWorldOriented(cells, wt), color, thickness, ColorBehind, 1f, 0.2f);
            }
            foreach (var (a, b, color) in drawing.Lines)
                UI3DDefaultRendering.DrawLine(ui3d, CubeGridCoords.LocalToWorld(a, wt), color, CubeGridCoords.LocalToWorld(b, wt), color, 3f,
                    UI3DSessionComponent.DepthBehavior.Both);
            foreach (var (at, text, color) in drawing.Texts)
            {
                var position = CubeGridCoords.LocalToWorld(at, wt);
                ui3d.AddText(in position, text, color, font, 1.2f, IMeshConsumer.TextAlignmentEnum.AlignCenter, false, false, default);
            }
        }
    }

    public void Dispose()
    {
        if (_current is not null) Dispatcher.UIThread.Post(() => Stop());
        _harmony?.UnpatchAll(HarmonyId);
        if (ReferenceEquals(_instance, this)) _instance = null;
    }
}
