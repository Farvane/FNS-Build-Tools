using System;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;

namespace Farvane.BuildTools;

/// <summary>
/// Player-facing commands of the inspection overlays (conveyor view, section view, find, trace, split preview,
/// leak finder). Each toggles its overlay on the looked-at grid. The *For methods take an explicit grid or block:
/// test seams for se-mcp, which cannot aim the block placer.
/// </summary>
internal sealed partial class InspectTools
{
    private readonly OverlayController _overlays;
    private readonly SymmetryController _context;

    public InspectTools(OverlayController overlays, SymmetryController context)
    {
        _overlays = overlays;
        _context = context;
    }

    private CubeGridComponent TargetGrid()
    {
        _overlays.RequireAvailable();
        _context.RequireTarget(out var grid);
        return grid;
    }

    /// <summary>Turns <typeparamref name="T"/> off when it runs, otherwise starts <paramref name="create"/>.</summary>
    private string Toggle<T>(Func<CubeGridComponent, T> create) where T : Overlay
    {
        if (_overlays.Current is T) return _overlays.Stop();
        return _overlays.Start(create(TargetGrid())) + ". Live until toggled off";
    }

    /// <summary>Turns off whichever overlay runs.</summary>
    public string Off() => _overlays.Stop();

    public string ToggleConveyor() => Toggle(grid => new ConveyorOverlay(grid));

    internal string ConveyorFor(CubeGridComponent grid) => _overlays.Start(new ConveyorOverlay(grid));
}
