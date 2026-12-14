// FNS mod UI kit: the FNS radial menu (docs/UI_STANDARDS.md section 4), drawn by reflection on a kit screen.
// Geometry and behaviour follow Build Tools' RadialScreen (v0.13): hub 62, outer 250, icons 34 at 132, labels at
// 165 (192 under an icon), state dot just outside the hub. The wedge under the pointer highlights; a click picks
// (the menu closes first, then the action runs); the hub goes back a ring or closes; Esc, a right click or a click
// outside the outer radius cancels. Disabled items stay in place, dimmed, and toast their reason when picked.
#nullable enable
using System;
using System.Collections.Generic;

namespace Fns.ModUi;

/// <summary>One radial entry: an action, a sub-ring, or both a label and a state.</summary>
public sealed class FnsRadialItem
{
    /// <summary>An entry labelled <paramref name="label"/>.</summary>
    public FnsRadialItem(string label)
    {
        Label = label;
    }

    /// <summary>One word on the top ring, a short phrase on sub-rings.</summary>
    public string Label { get; }

    /// <summary>Stroked SVG path on a 24 x 24 grid (top ring), or null.</summary>
    public string? Icon { get; init; }

    /// <summary>What picking it does (after the menu closes). Null with <see cref="Children"/> set: opens the ring.</summary>
    public Action? Run { get; init; }

    /// <summary>The sub-ring (3 to 9 items), built when it opens so it can follow the context.</summary>
    public Func<IReadOnlyList<FnsRadialItem>>? Children { get; init; }

    /// <summary>Toggle state: true = ON dot, false = OFF dot, null (or no function) = no dot.</summary>
    public Func<bool?>? IsOn { get; init; }

    /// <summary>Why the item cannot be used right now, or null when it can.</summary>
    public Func<string?>? Disabled { get; init; }
}

/// <summary>An open FNS radial menu.</summary>
public sealed class FnsRadial : IFnsClosable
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

    private readonly FnsUi _ui;
    private readonly Stack<IReadOnlyList<FnsRadialItem>> _rings = new Stack<IReadOnlyList<FnsRadialItem>>();
    private readonly List<object> _wedges = new List<object>();
    private object? _canvas;
    private IDisposable? _handle;
    private int _hover = -1;

    private FnsRadial(FnsUi ui)
    {
        _ui = ui;
    }

    /// <summary>Opens the radial with <paramref name="top"/> as its top ring (6 to 9 sectors).</summary>
    public static FnsRadial? Open(FnsUi ui, IReadOnlyList<FnsRadialItem> top)
    {
        (object View, IDisposable Handle)? opened = FnsScreenHost.Session.Open(ui);
        if (opened == null)
            return null;

        var radial = new FnsRadial(ui) { _handle = opened.Value.Handle };
        object canvas = FnsAvalonia.Control("Controls.Canvas");
        FnsReflect.Set(canvas, "Width", Size);
        FnsReflect.Set(canvas, "Height", Size);
        FnsReflect.Set(canvas, "Background", FnsAvalonia.Brush("#00000000"));
        FnsReflect.On(canvas, "PointerMoved", (_, e) => radial.Moved(e));
        FnsReflect.On(canvas, "PointerPressed", (_, e) => radial.Pressed(e));
        radial._canvas = canvas;

        object disc = FnsAvalonia.Control("Controls.Border");
        FnsReflect.Set(disc, "Width", Size + 40);
        FnsReflect.Set(disc, "Height", Size + 40);
        FnsReflect.Set(disc, "Background", FnsAvalonia.Brush(FnsTokens.Panel));
        FnsReflect.Set(disc, "BorderBrush", FnsAvalonia.Brush(FnsTokens.PanelBorder));
        FnsReflect.Set(disc, "BorderThickness", FnsAvalonia.Thickness(1));
        FnsReflect.Set(disc, "CornerRadius", FnsReflect.New(FnsReflect.Avalonia("Avalonia.CornerRadius"), (Size + 40) / 2));
        FnsAvalonia.Align(disc, "Center", "Center");
        FnsReflect.Set(disc, "Child", canvas);
        FnsAvalonia.Align(canvas, "Center", "Center");

        object backdrop = FnsAvalonia.Control("Controls.Grid");
        FnsReflect.Set(backdrop, "Background", FnsAvalonia.Brush(FnsTokens.Backdrop));
        FnsReflect.On(backdrop, "PointerPressed", (_, e) => radial.PressedOutside(e));
        FnsAvalonia.Add(backdrop, disc);
        FnsReflect.Set(opened.Value.View, "Content", backdrop);

        radial._rings.Push(top);
        radial.Draw();
        ui.Opened(radial);
        return radial;
    }

    /// <summary>True until closed.</summary>
    public bool IsOpen => _handle != null;

    /// <inheritdoc/>
    public void Close()
    {
        IDisposable? handle = _handle;
        _handle = null;
        _ui.Closed(this);
        handle?.Dispose();
    }

    private IReadOnlyList<FnsRadialItem> Ring => _rings.Peek();

    private void Draw()
    {
        object canvas = _canvas!;
        FnsAvalonia.Clear(canvas);
        _wedges.Clear();
        _hover = -1;
        IReadOnlyList<FnsRadialItem> ring = Ring;
        int n = Math.Max(ring.Count, 2);
        double step = 360.0 / n;
        for (int i = 0; i < ring.Count; i++)
        {
            FnsRadialItem item = ring[i];
            string? reason = Safe(item.Disabled);
            double middle = i * step;
            object wedge = Wedge(middle - step / 2, middle + step / 2);
            _wedges.Add(wedge);
            Place(canvas, wedge, 0, 0);

            double opacity = reason == null ? 1.0 : 0.4;
            if (item.Icon != null)
            {
                object icon = Icon(item.Icon);
                FnsReflect.Set(icon, "Opacity", opacity);
                (double ix, double iy) = Polar(middle, IconRadius);
                Place(canvas, icon, ix - IconSize / 2, iy - IconSize / 2);
            }

            object label = Label(item.Label, FnsTokens.BodySize - 3);
            FnsReflect.Set(label, "Opacity", opacity);
            (double lx, double ly) = Polar(middle, item.Icon == null ? LabelRadius : IconLabelRadius);
            Place(canvas, label, lx - LabelWidth / 2, ly - 12);

            bool? on = Safe(item.IsOn);
            if (on.HasValue)
            {
                object dot = Shape("Controls.Shapes.Ellipse", on.Value ? FnsTokens.Ok : FnsTokens.Off);
                FnsReflect.Set(dot, "Width", 10.0);
                FnsReflect.Set(dot, "Height", 10.0);
                (double dx, double dy) = Polar(middle, HubRadius + 22);
                Place(canvas, dot, dx - 5, dy - 5);
            }
        }

        object hub = Shape("Controls.Shapes.Ellipse", FnsTokens.Panel);
        FnsReflect.Set(hub, "Stroke", FnsAvalonia.Brush(FnsTokens.PanelBorder));
        FnsReflect.Set(hub, "StrokeThickness", 1.0);
        FnsReflect.Set(hub, "Width", HubRadius * 2);
        FnsReflect.Set(hub, "Height", HubRadius * 2);
        Place(canvas, hub, Center - HubRadius, Center - HubRadius);

        string hubText = _rings.Count > 1 ? "Back" : (_ui.App?.Name ?? "FNS") + "\nClose";
        object hubLabel = Label(hubText, FnsTokens.BodySize - 4);
        FnsReflect.Set(hubLabel, "Width", HubRadius * 2 - 14);
        Place(canvas, hubLabel, Center - (HubRadius * 2 - 14) / 2, Center - (_rings.Count > 1 ? 11 : 22));
    }

    private void Moved(EventArgs e)
    {
        int index = Target(e);
        if (index == _hover)
            return;

        if (_hover >= 0 && _hover < _wedges.Count)
            FnsReflect.Set(_wedges[_hover], "Fill", FnsAvalonia.Brush(FnsTokens.Wedge));

        _hover = index;
        if (_hover >= 0 && _hover < _wedges.Count && Safe(Ring[_hover].Disabled) == null)
            FnsReflect.Set(_wedges[_hover], "Fill", FnsAvalonia.Brush(FnsTokens.Info));
    }

    private void Pressed(EventArgs e)
    {
        FnsReflect.Set(e, "Handled", true);
        if (Button(e, "IsRightButtonPressed"))
        {
            Close();
            return;
        }

        int index = Target(e);
        if (index == -2)
        {
            Back();
            return;
        }

        if (index < 0)
        {
            Close();
            return;
        }

        Pick(Ring[index]);
    }

    private void PressedOutside(EventArgs e)
    {
        if (FnsReflect.Get(e, "Handled") is true)
            return;

        FnsReflect.Set(e, "Handled", true);
        Close();
    }

    private void Back()
    {
        if (_rings.Count > 1)
        {
            _rings.Pop();
            Draw();
            return;
        }

        Close();
    }

    private void Pick(FnsRadialItem item)
    {
        string? reason = Safe(item.Disabled);
        if (reason != null)
        {
            _ui.Toast(item.Label + ": " + reason);
            return;
        }

        if (item.Children != null && item.Run == null)
        {
            IReadOnlyList<FnsRadialItem> children = item.Children();
            if (children.Count == 0)
            {
                _ui.Toast(item.Label + ": nothing here right now");
                return;
            }

            _rings.Push(children);
            Draw();
            return;
        }

        Close();
        try
        {
            item.Run?.Invoke();
        }
        catch (Exception ex)
        {
            _ui.Log("radial action '" + item.Label + "' failed " + ex.GetType().Name + ": " + ex.Message);
            _ui.Toast(item.Label + " failed (" + ex.GetType().Name + "). Check the SE2 log.");
        }
    }

    /// <summary>-2 = hub, -1 = outside the ring, else the wedge index under the pointer.</summary>
    private int Target(EventArgs e)
    {
        object point = FnsReflect.Call(e, "GetPosition", _canvas)!;
        double x = (double)FnsReflect.Get(point, "X")! - Center;
        double y = (double)FnsReflect.Get(point, "Y")! - Center;
        double distance = Math.Sqrt(x * x + y * y);
        if (distance < HubRadius)
            return -2;

        if (distance > OuterRadius)
            return -1;

        int n = Math.Max(Ring.Count, 2);
        double angle = (Math.Atan2(x, -y) * 180 / Math.PI + 360) % 360; // 0 at the top, clockwise
        int index = (int)Math.Floor((angle + 180.0 / n) / (360.0 / n)) % n;
        return index < Ring.Count ? index : -1;
    }

    private bool Button(EventArgs e, string property)
    {
        object pointer = FnsReflect.Call(e, "GetCurrentPoint", _canvas)!;
        return FnsReflect.Get(FnsReflect.Get(pointer, "Properties")!, property) is true;
    }

    private static object Wedge(double startDeg, double endDeg)
    {
        Type point = FnsReflect.Avalonia("Avalonia.Point");
        Type size = FnsReflect.Avalonia("Avalonia.Size");
        object P(double deg, double radius)
        {
            (double x, double y) = Polar(deg, radius);
            return FnsReflect.New(point, x, y);
        }

        bool large = endDeg - startDeg > 180;
        object figure = FnsAvalonia.Control("Media.PathFigure");
        FnsReflect.Set(figure, "StartPoint", P(startDeg, HubRadius));
        FnsReflect.Set(figure, "IsClosed", true);
        object segments = FnsAvalonia.Control("Media.PathSegments");
        object line1 = FnsAvalonia.Control("Media.LineSegment");
        FnsReflect.Set(line1, "Point", P(startDeg, OuterRadius));
        object arc1 = FnsAvalonia.Control("Media.ArcSegment");
        FnsReflect.Set(arc1, "Point", P(endDeg, OuterRadius));
        FnsReflect.Set(arc1, "Size", FnsReflect.New(size, OuterRadius, OuterRadius));
        FnsReflect.Set(arc1, "IsLargeArc", large);
        FnsReflect.Set(arc1, "SweepDirection", FnsAvalonia.Enum("Media.SweepDirection", "Clockwise"));
        object line2 = FnsAvalonia.Control("Media.LineSegment");
        FnsReflect.Set(line2, "Point", P(endDeg, HubRadius));
        object arc2 = FnsAvalonia.Control("Media.ArcSegment");
        FnsReflect.Set(arc2, "Point", P(startDeg, HubRadius));
        FnsReflect.Set(arc2, "Size", FnsReflect.New(size, HubRadius, HubRadius));
        FnsReflect.Set(arc2, "IsLargeArc", large);
        FnsReflect.Set(arc2, "SweepDirection", FnsAvalonia.Enum("Media.SweepDirection", "CounterClockwise"));
        foreach (object s in new[] { line1, arc1, line2, arc2 })
            FnsAvalonia.Add(new ListAdapter(segments), s);

        FnsReflect.Set(figure, "Segments", segments);
        object figures = FnsAvalonia.Control("Media.PathFigures");
        FnsAvalonia.Add(new ListAdapter(figures), figure);
        object geometry = FnsAvalonia.Control("Media.PathGeometry");
        FnsReflect.Set(geometry, "Figures", figures);

        object path = Shape("Controls.Shapes.Path", FnsTokens.Wedge);
        FnsReflect.Set(path, "Data", geometry);
        FnsReflect.Set(path, "Stroke", FnsAvalonia.Brush(FnsTokens.PanelBorder));
        FnsReflect.Set(path, "StrokeThickness", 1.0);
        FnsReflect.Set(path, "IsHitTestVisible", false);
        return path;
    }

    private static object Icon(string svg)
    {
        object geometry = FnsReflect.CallStatic(FnsReflect.Avalonia("Avalonia.Media.Geometry"), "Parse", svg)!;
        object path = FnsAvalonia.Control("Controls.Shapes.Path");
        FnsReflect.Set(path, "Data", geometry);
        FnsReflect.Set(path, "Stroke", FnsAvalonia.Brush(FnsTokens.TextPrimary));
        FnsReflect.Set(path, "StrokeThickness", 1.8);
        FnsReflect.Set(path, "Width", IconSize);
        FnsReflect.Set(path, "Height", IconSize);
        FnsReflect.Set(path, "Stretch", FnsAvalonia.Enum("Media.Stretch", "Uniform"));
        FnsReflect.Set(path, "IsHitTestVisible", false);
        return path;
    }

    private static object Label(string text, double size)
    {
        object label = FnsAvalonia.Text(text, size);
        FnsReflect.Set(label, "Width", LabelWidth);
        FnsReflect.Set(label, "TextAlignment", FnsAvalonia.Enum("Media.TextAlignment", "Center"));
        FnsReflect.Set(label, "IsHitTestVisible", false);
        return label;
    }

    private static object Shape(string type, string fill)
    {
        object shape = FnsAvalonia.Control(type);
        FnsReflect.Set(shape, "Fill", FnsAvalonia.Brush(fill));
        FnsReflect.Set(shape, "IsHitTestVisible", false);
        return shape;
    }

    private static void Place(object canvas, object child, double left, double top)
    {
        Type canvasType = canvas.GetType();
        FnsReflect.CallStatic(canvasType, "SetLeft", child, left);
        FnsReflect.CallStatic(canvasType, "SetTop", child, top);
        FnsAvalonia.Add(canvas, child);
    }

    private static (double X, double Y) Polar(double degrees, double radius)
    {
        double r = degrees * Math.PI / 180;
        return (Center + radius * Math.Sin(r), Center - radius * Math.Cos(r));
    }

    private T? Safe<T>(Func<T>? f)
    {
        if (f == null)
            return default;

        try
        {
            return f();
        }
        catch (Exception ex)
        {
            _ui.LogOnce("radial-state:" + ex.GetType().Name, "radial state fault " + ex.GetType().Name + ": " + ex.Message);
            return default;
        }
    }

    /// <summary>Lets FnsAvalonia.Add append to a bare Avalonia collection (it looks for a Children property).</summary>
    private sealed class ListAdapter
    {
        public ListAdapter(object items)
        {
            Children = items;
        }

        public object Children { get; }
    }
}
