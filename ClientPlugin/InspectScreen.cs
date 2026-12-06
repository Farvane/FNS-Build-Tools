using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.VRage.UI.Screens;

namespace Farvane.BuildTools;

internal sealed class InspectScreenModel : ScreenViewModel
{
    internal Plugin Plugin { get; }
    public InspectScreenModel(Plugin plugin)
    {
        Plugin = plugin;
        KeepsOtherScreensVisible = false;
        AllowsInputBelowUI = false;
        AllowsInputFromLowerScreens = false;
        InitializeInputContext();
    }
}

/// <summary>
/// Inspect window: the overlays (conveyor view, section view, split preview, weak points, leak finder, trace, find),
/// ghost opacity, fix asymmetry and grid stats. Actions that need your aim close the window first.
/// </summary>
internal sealed class InspectScreen : ScreenView
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Slider _ghostOpacity = new() { Minimum = 0, Maximum = 100, SmallChange = 5, LargeChange = 10, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 320 };
    private readonly ComboBox _findMode = new() { Width = 160, ItemsSource = new[] { "Type", "Name", "Colour", "Off-palette" }, SelectedIndex = 0 };
    private readonly TextBox _findQuery = new() { Width = 300, Watermark = "cargo 150 · PORT LIGHT · #3584C4 · preset name" };
    private readonly TextBox _paint = new() { Width = 120, Watermark = "#RRGGBB" };
    private readonly StackPanel _preflight = new() { Spacing = 4 };
    private readonly TextBox _stats = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 220, FontFamily = new FontFamily("Consolas, Courier New, monospace") };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _opacitySave = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _loadingOpacity;

    public InspectScreen()
    {
        var overlays = Row(
            Act("Conveyor view", p => p.Inspect.ToggleConveyor()),
            Act("Section view", p => p.Inspect.ToggleSection()),
            Act("Weak points", p => p.Inspect.ToggleWeakPoints()),
            Act("Overlay off", p => p.Inspect.Off()));
        var checks = Row(
            Act("Construction view", p => p.Inspect.ToggleConstruction()),
            Act("Exhaust check", p => p.Inspect.ToggleExhaust()),
            Act("Turret arcs", p => p.Inspect.ToggleTurrets()),
            Act("Rooms", p => p.Inspect.ToggleRooms()),
            Closing("Engineer access (from here)", p => p.RunSync(x => x.Inspect.ToggleAccess())),
            Act("Refresh", p => p.Inspect.RefreshOverlay()));
        var snapshot = Row(
            Act("Take snapshot", p => p.Inspect.TakeSnapshot()),
            Act("Show changes since snapshot", p => p.Inspect.ToggleSnapshotDiff()));
        var preflight = Row(Act("Run preflight check", p => p.Inspect.Preflight()));
        var aimed = Row(
            Closing("Split preview (aim)", p => p.RunSync(x => x.Inspect.ToggleSplit())),
            Closing("Leak finder (from here)", p => p.RunSync(x => x.Inspect.ToggleLeak())),
            Closing("Trace: mark A / B (aim)", p => p.RunSync(x => x.Inspect.MarkTrace())));
        var section = Row(
            Act("−1 m", p => p.Inspect.MoveSection(-4)), Act("−1 cell", p => p.Inspect.MoveSection(-1)),
            Act("+1 cell", p => p.Inspect.MoveSection(1)), Act("+1 m", p => p.Inspect.MoveSection(4)),
            Act("Flip", p => p.Inspect.FlipSection()), Act("Cut / slab", p => p.Inspect.ToggleSlab()),
            Closing("Re-aim (facing)", p => p.RunSync(x => x.Inspect.SectionFromCamera())));
        var opacity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        opacity.Children.Add(new TextBlock { Text = "Ghost opacity (%)", VerticalAlignment = VerticalAlignment.Center, Width = 150 });
        opacity.Children.Add(_ghostOpacity);
        _ghostOpacity.PropertyChanged += (_, args) =>
        {
            if (args.Property != RangeBase.ValueProperty || _loadingOpacity || DataContext is not InspectScreenModel m) return;
            // The slider template re-sets its value after loading; only a real change counts.
            if (Math.Abs(_ghostOpacity.Value - m.Plugin.Overlays.Opacity * 100) < 0.5) return;
            m.Plugin.Overlays.Opacity = (float)(_ghostOpacity.Value / 100);
            _opacitySave.Stop();
            _opacitySave.Start();
        };
        _opacitySave.Tick += (_, _) => SaveOpacity();
        var find = Row(_findMode, _findQuery, Act("Find", p => p.Inspect.Find((FindMode)Math.Max(0, _findMode.SelectedIndex), _findQuery.Text ?? "")),
            Act("Select matches for naming", p => p.Inspect.SelectFound()));
        var fix = Row(
            Act("Plan fix", p => p.Inspect.PlanFix()),
            Later("Apply fix", (p, report) => p.Inspect.ApplyFix(report)),
            Later("Undo last fix", (p, report) => p.Inspect.UndoFix(report)),
            Act("Check mirror rules", p => p.Inspect.CheckMirrors()));
        var repaint = Row(
            new TextBlock { Text = "New colour", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 10) }, _paint,
            Later("Repaint matches", (p, report) => p.Inspect.RepaintFound(_paint.Text ?? "", report)),
            Later("Snap off-palette to nearest", (p, report) => p.Inspect.SnapToPalette(_findMode.SelectedIndex == 3 ? _findQuery.Text ?? "" : "", report)),
            Later("Undo repaint", (p, report) => p.Inspect.UndoRepaint(report)));
        var stats = Row(
            Act("Grid stats", p => Stats(p.Inspect.Stats(ship: false))),
            Act("Ship stats (with subgrids)", p => Stats(p.Inspect.Stats(ship: true))),
            Act("Copy", _ => Copy()));
        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Left };
        close.Click += (_, _) => Dispose();

        var panel = new StackPanel { Margin = new Thickness(30), Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = "[FNS] GRIDWORX - Inspect", FontSize = 25 });
        panel.Children.Add(Note("With a block equipped, look at a grid. One overlay runs at a time; only your view changes (nothing is saved or sent, hidden blocks still collide). Outlines show while a block is equipped."));
        panel.Children.Add(_status);
        panel.Children.Add(Heading("Preflight"));
        panel.Children.Add(preflight);
        panel.Children.Add(_preflight);
        panel.Children.Add(Note("Runs every check on the looked-at ship (with subgrids): conveyors, symmetry, weak points, construction, exhaust, turrets, resources, air leaks and engineer access from where you stand, paint palette and rooms. Show opens a check's view."));
        panel.Children.Add(Heading("Overlays"));
        panel.Children.Add(overlays);
        panel.Children.Add(aimed);
        panel.Children.Add(Note("Conveyor view: networks in colour, port problems outlined (red not linked, yellow building, orange near miss, grey open end). Split preview: what falls off if the aimed block goes. Weak points: blocks that alone hold 4+ blocks on. Leak finder: the way out of the room you stand in and the gap (red). Trace: mark two blocks to see the conveyor route between them."));
        panel.Children.Add(opacity);
        panel.Children.Add(Heading("Checks"));
        panel.Children.Add(checks);
        panel.Children.Add(Note("Construction: unfinished blocks yellow, damaged red, and the components still needed. Exhaust: flame volumes and your blocks inside them (no flame damage in SE2, only clipping). Turret arcs: rays your hull blocks (red) and blind spots 50 m out (magenta); single-player or host. Rooms: enclosed spaces with volumes. Engineer access: functional blocks an engineer cannot get within tool reach of from where you stand (red). Turret arcs, rooms and access are heavy: they update when you press Refresh."));
        panel.Children.Add(Heading("Snapshot"));
        panel.Children.Add(snapshot);
        panel.Children.Add(Note("Saves the looked-at grid's blocks under its name, then shows what was added (green), removed (red outlines), replaced or turned (yellow) and repainted (cyan) since."));
        panel.Children.Add(Heading("Section view"));
        panel.Children.Add(section);
        panel.Children.Add(Note("Cuts whole blocks past a plane along the axis you face; the slab keeps one 2.5 m deck. Armour is drawn in 8 m sectors: cut sectors hide, crossed ones ghost. While it is on, the nudge hotkeys (Ctrl+Alt+= / -, Shift for 1 m) move the cut."));
        panel.Children.Add(Heading("Find blocks"));
        panel.Children.Add(find);
        panel.Children.Add(Note("Type: words in the block type. Name: words in a block's name. Colour: #RRGGBB. Off-palette: paint not in a Paint Color Picker preset (its name) or a list of #RRGGBB colours."));
        panel.Children.Add(Heading("Repaint"));
        panel.Children.Add(repaint);
        panel.Children.Add(Note("Repaint matches: every block the find matched gets the new colour. Snap: every off-palette block of the ship takes its nearest palette colour (the Off-palette find's preset or list, else the last one used). Both run on the server (single-player or host); Undo repaint puts the old paint back."));
        panel.Children.Add(Heading("Fix asymmetry"));
        panel.Children.Add(fix);
        panel.Children.Add(Note("Plan shows the missing mirror blocks (cyan; magenta = left/right counterpart) before anything changes. Apply places them fully built on the server, painted like their source (single-player or host). Undo removes the last fix (up to 64 blocks). Check mirror rules compares the rules with blocks that already have their twin."));
        panel.Children.Add(Heading("Grid stats"));
        panel.Children.Add(stats);
        panel.Children.Add(_stats);
        panel.Children.Add(_feedback);
        panel.Children.Add(close);

        var border = new Border
        {
            Width = 820,
            MaxHeight = 820,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(23, 31, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(66, 82, 96)),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = panel }
        };
        var overlay = new Grid { Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)) };
        overlay.Children.Add(border);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = Brushes.Transparent;
        Content = overlay;
        _timer.Tick += (_, _) => Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is InspectScreenModel model)
        {
            _loadingOpacity = true;
            _ghostOpacity.Value = Math.Round(model.Plugin.Overlays.Opacity * 100);
            _loadingOpacity = false;
        }
        Refresh();
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        if (_opacitySave.IsEnabled) SaveOpacity();
        base.OnDetachedFromVisualTree(e);
    }

    private void SaveOpacity()
    {
        _opacitySave.Stop();
        if (DataContext is not InspectScreenModel m) return;
        try
        {
            m.Plugin.SetGhostOpacity((float)(_ghostOpacity.Value / 100));
        }
        catch (Exception error)
        {
            _feedback.Text = "Opacity not saved (" + error.GetType().Name + ")";
        }
    }

    private void Refresh()
    {
        if (DataContext is not InspectScreenModel model) return;
        _status.Text = model.Plugin.Overlays.Summary ?? "No overlay on.";
        var rows = model.Plugin.Inspect.LastPreflight;
        if (ReferenceEquals(rows, _shownPreflight)) return;
        _shownPreflight = rows;
        _preflight.Children.Clear();
        foreach (var row in rows)
        {
            var line = new DockPanel();
            var mark = new TextBlock
            {
                Text = row.Issues is null ? "–" : row.Issues == 0 ? "✓" : row.Issues.ToString(),
                Width = 40,
                Foreground = row.Issues is null ? Brushes.Gray : row.Issues == 0 ? Brushes.LightGreen : Brushes.Orange,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(mark, Dock.Left);
            line.Children.Add(mark);
            if (row.Show is { } show)
            {
                var button = Act("Show", _ => show());
                button.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(button, Dock.Right);
                line.Children.Add(button);
            }
            line.Children.Add(new TextBlock { Text = row.Check + ": " + row.Detail, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            _preflight.Children.Add(line);
        }
    }

    private IReadOnlyList<PreflightRow>? _shownPreflight;

    private string Stats(string text)
    {
        _stats.Text = text;
        return "Stats ready. Copy puts them on the clipboard";
    }

    private string Copy()
    {
        if (string.IsNullOrEmpty(_stats.Text)) throw new InvalidOperationException("Make the stats first");
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("The clipboard is unavailable");
        _ = clipboard.SetTextAsync(_stats.Text);
        return "Copied";
    }

    private Button Act(string label, Func<Plugin, string> action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 10, 10) };
        button.Click += (_, _) =>
        {
            if (DataContext is not InspectScreenModel model) return;
            try
            {
                _feedback.Text = action(model.Plugin);
            }
            catch (Exception error)
            {
                _feedback.Text = error is InvalidOperationException ? error.Message : "Failed (" + error.GetType().Name + "). Check the SE2 log.";
            }
            Refresh();
        };
        return button;
    }

    /// <summary>Closes the window first (it hides your aim), then runs the action; the result shows as a toast.</summary>
    private Button Closing(string label, Action<Plugin> action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 10, 10) };
        button.Click += (_, _) =>
        {
            if (DataContext is not InspectScreenModel model) return;
            var plugin = model.Plugin;
            Dispose();
            action(plugin);
        };
        return button;
    }

    private Button Later(string label, Action<Plugin, Action<string>> start)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 10, 10) };
        button.Click += (_, _) =>
        {
            if (DataContext is not InspectScreenModel model) return;
            button.IsEnabled = false;
            _feedback.Text = "Working…";
            void Report(string message)
            {
                _feedback.Text = message;
                button.IsEnabled = true;
                Refresh();
            }
            try
            {
                start(model.Plugin, Report);
            }
            catch (Exception error)
            {
                Report(error is InvalidOperationException ? error.Message : "Failed (" + error.GetType().Name + "). Check the SE2 log.");
            }
        };
        return button;
    }

    private static WrapPanel Row(params Control[] children)
    {
        var row = new WrapPanel();
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 19, Margin = new Thickness(0, 6, 0, 0) };
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
}
