using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Keen.VRage.UI.Screens;

namespace Farvane.BuildTools;

/// <summary>
/// One action on the radial menu. Run it on the plugin; it reports its own result as a toast.
/// <paramref name="IsOn"/>, when set, marks a toggle: its wedge shows a lit dot while the tool is on.
/// </summary>
internal sealed record RadialItem(string Label, Action<Plugin> Run, Func<Plugin, bool>? IsOn = null);

/// <summary>
/// A top-level radial sector with its icon (SVG path data on a 24 x 24 box, drawn as strokes).
/// Items are built per open, so optional items can depend on what is installed.
/// </summary>
internal sealed record RadialSector(string Label, string Icon, Func<Plugin, IReadOnlyList<RadialItem>> Items);

internal sealed class RadialScreenModel : ScreenViewModel
{
    internal Plugin Plugin { get; }
    public RadialScreenModel(Plugin plugin)
    {
        Plugin = plugin;
        KeepsOtherScreensVisible = false;
        AllowsInputBelowUI = false;
        AllowsInputFromLowerScreens = false;
        InitializeInputContext();
    }
}

/// <summary>
/// Mouse-direction radial menu. The eight sectors (nine with FNS Studio Lighting) form the outer ring; the chosen sector's
/// items form an inner ring with the same geometry. Move the pointer toward a wedge to
/// highlight it, then click to pick it. The centre hub goes back, or closes on the top ring.
/// The menu closes before an action runs, so the game (aim, F key) is free again.
/// </summary>
internal sealed class RadialScreen : ScreenView
{
    private const double Size = 560;
    private const double Center = Size / 2;
    private const double HubRadius = 62;
    private const double OuterRadius = 250;
    private const double LabelRadius = 165;
    private const double IconRadius = 132;
    private const double IconLabelRadius = 192;
    private const double IconSize = 34;
    private const double LabelWidth = 120;
    private const int NoWedge = -1;
    private const int HubTarget = -2;

    private static readonly IBrush WedgeFill = new SolidColorBrush(Color.FromRgb(35, 50, 62));
    private static readonly IBrush WedgeHover = new SolidColorBrush(Color.FromRgb(28, 110, 140));
    private static readonly IBrush WedgeStroke = new SolidColorBrush(Color.FromRgb(66, 82, 96));
    private static readonly IBrush HubFill = new SolidColorBrush(Color.FromRgb(23, 31, 39));
    private static readonly IBrush IconStroke = new SolidColorBrush(Color.FromRgb(196, 214, 226));
    private static readonly IBrush DotOn = new SolidColorBrush(Color.FromRgb(96, 230, 140));
    private static readonly IBrush DotOff = new SolidColorBrush(Color.FromRgb(70, 86, 100));

    /// <summary>Sector icons: SVG path data on a 24 x 24 box, stroked (no fills, so one brush works on any wedge).</summary>
    internal static class Icons
    {
        public const string Symmetry = "M12 2 V5 M12 8 V11 M12 14 V17 M12 20 V22 M9 6 L3 12 L9 18 Z M15 6 L21 12 L15 18 Z";
        public const string Measure = "M2 16 L16 2 L22 8 L8 22 Z M6 12 L8 14 M9 9 L12 12 M12 6 L14 8 M15 3 L17 5";
        public const string Grid = "M12 2 L21 7 L21 17 L12 22 L3 17 L3 7 Z M3 7 L12 12 L21 7 M12 12 L12 22";
        public const string Nudge = "M12 2 V22 M2 12 H22 M9 5 L12 2 L15 5 M9 19 L12 22 L15 19 M5 9 L2 12 L5 15 M19 9 L22 12 L19 15";
        public const string Name = "M3 3 H13 L21 11 L11 21 L3 13 Z M6 7.5 A1.5 1.5 0 1 0 9 7.5 A1.5 1.5 0 1 0 6 7.5";
        public const string Check = "M12 2 L20 5 V11 C20 16 16.5 20 12 22 C7.5 20 4 16 4 11 V5 Z M8 12 L11 15 L16 9";
        public const string Inspect = "M3 10 A7 7 0 1 0 17 10 A7 7 0 1 0 3 10 M15.5 15.5 L21 21";
        public const string View = "M2 12 C5 6 19 6 22 12 C19 18 5 18 2 12 Z M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12";
        public const string Lighting = "M9 18 H15 M10 21 H14 M12 3 C8 3 6 6 6 9 C6 12 9 13 9 16 H15 C15 13 18 12 18 9 C18 6 16 3 12 3 Z";
    }

    private static bool Is<T>(Plugin p) where T : Overlay => p.Overlays.Current is T;

    private static readonly RadialSector[] Sectors =
    {
        new("Symmetry", Icons.Symmetry, _ => new RadialItem[]
        {
            new("All axes → CoG", p => p.RunSync(x => x.Symmetry.SetToCenterOfGrid(new[] { 0, 1, 2 }))),
            new("All axes → CoR", p => p.RunSync(x => x.Symmetry.SetToCenterOfRoom(corridor: false))),
            new("Corridor → CoR", p => p.RunSync(x => x.Symmetry.SetToCenterOfRoom(corridor: true))),
            new("Clear planes", p => p.RunSync(x => x.Symmetry.Clear(new[] { 0, 1, 2 }))),
        }),
        new("Measure", Icons.Measure, _ => new RadialItem[]
        {
            new("Mark A / B", p => p.RunSync(x => x.Measure.MarkAimed())),
            new("Midpoint → symmetry", p => p.RunSync(x => x.Measure.MidpointToSymmetry())),
            new("Clear width here", p => p.RunSync(x => x.Measure.ClearWidthHere())),
            new("Centerline readout", p => p.RunSync(x => x.Measure.ToggleReadout()), p => p.Measure.ReadoutOn),
            new("Clear marks", p => p.RunSync(x => x.Measure.ClearMarks())),
        }),
        new("Grid", Icons.Grid, _ => new RadialItem[]
        {
            new("Home grid (CoG)", p => p.RunLater((x, report) => x.Home.Home(useCenterOfMass: false, report))),
            new("Home grid (CoM)", p => p.RunLater((x, report) => x.Home.Home(useCenterOfMass: true, report))),
            new("Return grid", p => p.RunLater((x, report) => x.Home.Return(report))),
            new("Freeze / unfreeze", p => p.RunLater((x, report) => x.Freeze.Toggle(report))),
            new("Thrust balance", p => p.RunSync(x => x.Thrust.Report())),
        }),
        new("Nudge", Icons.Nudge, _ => new RadialItem[]
        {
            new("Facing −1 cell", p => p.RunSync(x => x.Symmetry.NudgeFacing(-2))),
            new("Facing −½", p => p.RunSync(x => x.Symmetry.NudgeFacing(-1))),
            new("Facing +½", p => p.RunSync(x => x.Symmetry.NudgeFacing(1))),
            new("Facing +1 cell", p => p.RunSync(x => x.Symmetry.NudgeFacing(2))),
        }),
        new("Name", Icons.Name, _ => new RadialItem[]
        {
            new("Start / stop selection", p => p.ToggleNamingSelection(), p => p.WorldSelectionEnabled),
            new("Open naming window", p => p.OpenNamingScreen()),
        }),
        new("Check", Icons.Check, _ => new RadialItem[]
        {
            new("Preflight check", p => p.RunSync(x => x.Inspect.Preflight())),
            new("Asymmetry finder", p => p.RunSync(x => x.Asymmetry.Toggle()), p => p.Asymmetry.IsOn),
            new("Fix asymmetry: plan", p => p.RunSync(x => x.Inspect.PlanFix()), Is<FixPlanOverlay>),
            new("Fix asymmetry: apply", p => p.RunLater((x, report) => x.Inspect.ApplyFix(report))),
            new("Split preview (aim)", p => p.RunSync(x => x.Inspect.ToggleSplit()), Is<SplitOverlay>),
            new("Weak points", p => p.RunSync(x => x.Inspect.ToggleWeakPoints()), Is<WeakPointsOverlay>),
            new("Leak finder (from here)", p => p.RunSync(x => x.Inspect.ToggleLeak()), Is<LeakOverlay>),
            new("Construction view", p => p.RunSync(x => x.Inspect.ToggleConstruction()), Is<ConstructionOverlay>),
            new("Placement blockers", p => p.RunSync(x => x.TogglePlacementBlockers()), p => p.Blockers.IsOn),
        }),
        new("Inspect", Icons.Inspect, _ => new RadialItem[]
        {
            new("Conveyor view", p => p.RunSync(x => x.Inspect.ToggleConveyor()), Is<ConveyorOverlay>),
            new("Section view", p => p.RunSync(x => x.Inspect.ToggleSection()), Is<SectionOverlay>),
            new("Section: flip", p => p.RunSync(x => x.Inspect.FlipSection())),
            new("Section: cut / slab", p => p.RunSync(x => x.Inspect.ToggleSlab())),
            new("Trace: mark A / B", p => p.RunSync(x => x.Inspect.MarkTrace()), Is<TraceOverlay>),
            new("Exhaust check", p => p.RunSync(x => x.Inspect.ToggleExhaust()), Is<ExhaustOverlay>),
            new("Overlay off", p => p.RunSync(x => x.Inspect.Off())),
            new("Inspect window", p => p.OpenInspectScreen()),
        }),
        new("View", Icons.View, _ =>
        {
            var items = new List<RadialItem>();
            for (var side = 0; side < HomeController.ViewNames.Length; side++)
            {
                var captured = side;
                items.Add(new RadialItem(HomeController.ViewNames[side], p => p.RunLater((x, report) => x.Home.View(captured, report))));
            }
            items.Add(new RadialItem("Back from view", p => p.RunLater((x, report) => x.Home.ReturnFromView(report))));
            return items;
        }),
    };

    /// <summary>Most presets the Lighting ring shows, so wedges stay readable (on/off and A/B take the rest of ten).</summary>
    internal const int MaxLightingPresets = 9;

    /// <summary>Eighth sector, shown only when FNS Studio Lighting is installed.</summary>
    private static readonly RadialSector Lighting = new("Lighting", Icons.Lighting, _ =>
    {
        var items = new List<RadialItem> { new("Studio lighting on/off", p => p.RunSync(_ => StudioLightingLink.Toggle()), _ => StudioLightingLink.Enabled) };
        if (StudioLightingLink.CompareAvailable) items.Add(new RadialItem("A/B compare", p => p.RunSync(_ => StudioLightingLink.ToggleCompare())));
        foreach (var name in StudioLightingLink.PresetNames.Take(MaxLightingPresets + 1 - items.Count))
            items.Add(new RadialItem(name, p => p.RunSync(_ => StudioLightingLink.ApplyPreset(name)),
                _ => StudioLightingLink.Enabled && StudioLightingLink.ActivePreset == name));
        return items;
    });

    private static IReadOnlyList<RadialSector> CurrentSectors() =>
        StudioLightingLink.Installed ? Sectors.Append(Lighting).ToArray() : Sectors;

    private readonly Canvas _canvas = new() { Width = Size, Height = Size, Background = Brushes.Transparent };
    private readonly List<Path> _wedges = new();
    private IReadOnlyList<string> _labels = Array.Empty<string>();
    private Action<int>? _pick;
    private Action? _hub;
    private int _hover = NoWedge;

    public RadialScreen()
    {
        _canvas.PointerMoved += (_, e) => Hover(e.GetPosition(_canvas));
        _canvas.PointerExited += (_, _) => Hover(new Point(-1000, -1000));
        _canvas.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            var target = TargetAt(e.GetPosition(_canvas));
            if (target == HubTarget) _hub?.Invoke();
            else if (target >= 0) _pick?.Invoke(target);
        };
        var border = new Border
        {
            Width = Size + 40,
            Height = Size + 40,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(23, 31, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(66, 82, 96)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius((Size + 40) / 2),
            Child = _canvas,
        };
        var overlay = new Grid { Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)) };
        overlay.Children.Add(border);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = Brushes.Transparent;
        Content = overlay;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowSectors();
    }

    private void ShowSectors()
    {
        var sectors = CurrentSectors();
        ShowRing(sectors.Select(sector => new Wedge(sector.Label, sector.Icon, null)).ToArray(), index => ShowItems(sectors[index]),
            "FNS Build Tools", "Close", () => Dispose());
    }

    private void ShowItems(RadialSector sector)
    {
        if (DataContext is not RadialScreenModel model) return;
        IReadOnlyList<RadialItem> items;
        try
        {
            items = sector.Items(model.Plugin);
        }
        catch (Exception error)
        {
            Diag.Failed("Radial " + sector.Label, error);
            items = Array.Empty<RadialItem>();
        }
        var plugin = model.Plugin;
        ShowRing(items.Select(item => new Wedge(item.Label, null, ItemState(item, plugin))).ToArray(), index => Run(items[index]),
            sector.Label, "‹ Back", ShowSectors);
    }

    /// <summary>What one wedge shows: its label, an optional icon, and an optional on/off state (a dot).</summary>
    private sealed record Wedge(string Label, string? Icon, bool? On);

    /// <summary>A toggle's state for its dot; a failing query shows no dot instead of breaking the menu.</summary>
    private static bool? ItemState(RadialItem item, Plugin plugin)
    {
        if (item.IsOn is null) return null;
        try
        {
            return item.IsOn(plugin);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Draws one ring of wedges with a labelled hub in the centre.</summary>
    private void ShowRing(IReadOnlyList<Wedge> wedges, Action<int> pick, string title, string hubLabel, Action hub)
    {
        _canvas.Children.Clear();
        _wedges.Clear();
        _labels = wedges.Select(w => w.Label).ToArray();
        _pick = pick;
        _hub = hub;
        _hover = NoWedge;
        for (var i = 0; i < wedges.Count; i++)
        {
            var wedge = new Path
            {
                Data = WedgeShape(i, wedges.Count),
                Fill = WedgeFill,
                Stroke = WedgeStroke,
                StrokeThickness = 1,
            };
            _wedges.Add(wedge);
            _canvas.Children.Add(wedge);
        }
        for (var i = 0; i < wedges.Count; i++)
        {
            var (start, end) = RadialGeometry.SectorAngles(i, wedges.Count);
            var middle = (start + end) / 2;
            var w = wedges[i];
            if (w.Icon is { } icon && TryIcon(icon) is { } shape)
            {
                var (ix, iy) = RadialGeometry.Polar(middle, IconRadius, Center, Center);
                _canvas.Children.Add(shape);
                Canvas.SetLeft(shape, ix - IconSize / 2);
                Canvas.SetTop(shape, iy - IconSize / 2);
            }
            var (x, y) = RadialGeometry.Polar(middle, w.Icon is null ? LabelRadius : IconLabelRadius, Center, Center);
            var text = new TextBlock
            {
                Text = w.Label,
                Width = LabelWidth,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false,
            };
            _canvas.Children.Add(text);
            Place(text, x, y);
            if (w.On is { } on)
            {
                // A dot between the label and the hub: lit while the tool is on.
                var (dx, dy) = RadialGeometry.Polar(middle, HubRadius + 22, Center, Center);
                var dot = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = on ? DotOn : DotOff,
                    Stroke = WedgeStroke,
                    IsHitTestVisible = false,
                };
                _canvas.Children.Add(dot);
                Canvas.SetLeft(dot, dx - 6);
                Canvas.SetTop(dot, dy - 6);
            }
        }
        var hubShape = new Ellipse
        {
            Width = HubRadius * 2,
            Height = HubRadius * 2,
            Fill = HubFill,
            Stroke = WedgeStroke,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(hubShape, Center - HubRadius);
        Canvas.SetTop(hubShape, Center - HubRadius);
        _canvas.Children.Add(hubShape);
        var hubText = new TextBlock
        {
            Text = title + "\n" + hubLabel,
            Width = HubRadius * 2 - 14,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(hubText);
        Place(hubText, Center, Center);
    }

    private void Hover(Point point)
    {
        var target = TargetAt(point);
        var wedge = target >= 0 ? target : NoWedge;
        if (wedge == _hover) return;
        if (_hover >= 0 && _hover < _wedges.Count) _wedges[_hover].Fill = WedgeFill;
        _hover = wedge;
        if (_hover >= 0 && _hover < _wedges.Count) _wedges[_hover].Fill = WedgeHover;
    }

    /// <summary>Which wedge is under a point: its index, <see cref="HubTarget"/> for the hub, or <see cref="NoWedge"/>.</summary>
    private int TargetAt(Point point)
    {
        if (_labels.Count == 0) return NoWedge;
        var dx = point.X - Center;
        var dy = point.Y - Center;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < HubRadius) return HubTarget;
        if (distance > OuterRadius) return NoWedge;
        return RadialGeometry.SectorAt(dx, dy, _labels.Count);
    }

    private void Run(RadialItem item)
    {
        if (DataContext is not RadialScreenModel model) return;
        var plugin = model.Plugin;
        // Close first so the game (aim, F key) is free; the item reports its result as a toast.
        Dispose();
        try { item.Run(plugin); }
        catch (Exception error) { Diag.Failed("Radial item " + item.Label, error); }
    }

    /// <summary>Annular wedge for item <paramref name="index"/> of <paramref name="count"/>.</summary>
    private static Geometry WedgeShape(int index, int count)
    {
        var (start, end) = RadialGeometry.SectorAngles(index, count);
        var large = end - start > Math.PI;
        var figure = new PathFigure
        {
            StartPoint = PolarPoint(start, HubRadius),
            IsClosed = true,
            Segments = new PathSegments
            {
                new LineSegment { Point = PolarPoint(start, OuterRadius) },
                new ArcSegment { Point = PolarPoint(end, OuterRadius), Size = new Size(OuterRadius, OuterRadius), IsLargeArc = large, SweepDirection = SweepDirection.Clockwise },
                new LineSegment { Point = PolarPoint(end, HubRadius) },
                new ArcSegment { Point = PolarPoint(start, HubRadius), Size = new Size(HubRadius, HubRadius), IsLargeArc = large, SweepDirection = SweepDirection.CounterClockwise },
            },
        };
        return new PathGeometry { Figures = new PathFigures { figure } };
    }

    /// <summary>An icon as a stroked path scaled into an <see cref="IconSize"/> box; null if the path data does not parse.</summary>
    private static Path? TryIcon(string data)
    {
        try
        {
            return new Path
            {
                Data = Geometry.Parse(data),
                Stroke = IconStroke,
                StrokeThickness = 1.8,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Stretch = Stretch.Uniform,
                Width = IconSize,
                Height = IconSize,
                IsHitTestVisible = false,
            };
        }
        catch (Exception error)
        {
            Diag.Failed("Radial icon", error);
            return null;
        }
    }

    private static Point PolarPoint(double angle, double radius)
    {
        var (x, y) = RadialGeometry.Polar(angle, radius, Center, Center);
        return new Point(x, y);
    }

    /// <summary>Centres a label on a point, using its fixed width or its measured size.</summary>
    private static void Place(Control control, double x, double y)
    {
        control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = control.DesiredSize;
        var width = control.Width > 0 ? control.Width : size.Width;
        Canvas.SetLeft(control, x - width / 2);
        Canvas.SetTop(control, y - size.Height / 2);
    }
}
