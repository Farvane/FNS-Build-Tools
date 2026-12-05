using System;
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
        panel.Children.Add(Heading("Overlays"));
        panel.Children.Add(overlays);
        panel.Children.Add(aimed);
        panel.Children.Add(Note("Conveyor view: networks in colour, port problems outlined (red not linked, yellow building, orange near miss, grey open end). Split preview: what falls off if the aimed block goes. Weak points: blocks that alone hold 4+ blocks on. Leak finder: the way out of the room you stand in and the gap (red). Trace: mark two blocks to see the conveyor route between them."));
        panel.Children.Add(opacity);
        panel.Children.Add(Heading("Section view"));
        panel.Children.Add(section);
        panel.Children.Add(Note("Cuts whole blocks past a plane along the axis you face; the slab keeps one 2.5 m deck. Armour is drawn in 8 m sectors: cut sectors hide, crossed ones ghost. While it is on, the nudge hotkeys (Ctrl+Alt+= / -, Shift for 1 m) move the cut."));
        panel.Children.Add(Heading("Find blocks"));
        panel.Children.Add(find);
        panel.Children.Add(Note("Type: words in the block type. Name: words in a block's name. Colour: #RRGGBB. Off-palette: paint not in a Paint Color Picker preset (its name) or a list of #RRGGBB colours."));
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
        if (DataContext is InspectScreenModel model) _status.Text = model.Plugin.Overlays.Summary ?? "No overlay on.";
    }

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
