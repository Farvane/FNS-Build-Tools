// FNS Build Tools (vanilla mod): the standard FNS screens (kit FnsScreen; docs/UI_STANDARDS.md section 3). The plugin's
// Tools and Inspect windows become three smaller screens: Grid info (target, planes, mass, thrust balance, freeze state,
// overlay summary), Plane presets and Settings.
#nullable enable
using System;
using Fns.ModUi;

namespace Farvane.BuildTools.Mod;

/// <summary>Opens the mod's screens.</summary>
internal sealed class BtScreens
{
    private readonly FnsUi _ui;
    private readonly BuildToolsApp _app;

    public BtScreens(FnsUi ui, BuildToolsApp app)
    {
        _ui = ui;
        _app = app;
    }

    public void OpenGridInfo()
    {
        FnsScreen.Open(_ui, "Grid info", screen =>
        {
            object text = Wrap(FnsAvalonia.Text(string.Empty), 760);
            void Refresh() => FnsReflect.Set(text, "Text", GridReport());
            Refresh();
            FnsAvalonia.Add(screen.Body, text);
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(
                FnsAvalonia.Button("Refresh", () => Run(screen, () =>
                {
                    Refresh();
                    return "Refreshed.";
                }), 120),
                FnsAvalonia.Button("Thrust balance", () => Run(screen, () =>
                {
                    FnsReflect.Set(text, "Text", GridReport() + Environment.NewLine + Environment.NewLine + ThrustTool.Report());
                    return string.Empty;
                }))));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Hint("Look at a grid, then Refresh. Mass and thrust need a ship (static grids have no center of mass)."));
        });
    }

    public void OpenPlanePresets()
    {
        FnsScreen.Open(_ui, "Plane presets", screen =>
        {
            object name = FnsAvalonia.Input("Preset name", BtSettings.MaxPresetNameLength, 280);
            object list = FnsAvalonia.Stack();

            void Rebuild()
            {
                FnsAvalonia.Clear(list);
                if (_app.Settings.PlanePresets.Count == 0)
                    FnsAvalonia.Add(list, FnsAvalonia.Hint("No saved plane sets yet."));

                foreach (string key in _app.Settings.PlanePresets.Keys)
                {
                    string preset = key;
                    int?[] planes = _app.Settings.PlanePresets[preset];
                    FnsAvalonia.Add(list, FnsAvalonia.Row(
                        Label(preset + "  (" + Describe(planes) + ")", 420),
                        FnsAvalonia.Button("Apply", () => Run(screen, () => _app.ApplyPlanePreset(preset)), 100),
                        FnsAvalonia.Button("Delete", () => Run(screen, () =>
                        {
                            string result = _app.DeletePlanePreset(preset);
                            Rebuild();
                            return result;
                        }), 100)));
                }
            }

            Rebuild();
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(name, FnsAvalonia.Button("Save current planes", () => Run(screen, () =>
            {
                string result = _app.SavePlanePreset(FnsAvalonia.TextOf(name));
                Rebuild();
                return result;
            }))));
            FnsAvalonia.Add(screen.Body, Scroll(list, 460));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Hint("Apply puts a set on the grid you look at; an axis that was off is cleared. Sets work across grids and worlds."));
        });
    }

    public void OpenSettings()
    {
        FnsScreen.Open(_ui, "Settings", screen =>
        {
            object status = Wrap(FnsAvalonia.Text(Status()), 700);
            FnsAvalonia.Add(screen.Body, status);

            object hotkey = FnsAvalonia.Input(BtSettings.DefaultHotkey, 40, 220);
            FnsAvalonia.SetText(hotkey, _app.Settings.Hotkey);
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(Label("Hotkey (opens the radial)", 250), hotkey,
                FnsAvalonia.Button("Save hotkey", () => Run(screen, () => _app.SetHotkey(FnsAvalonia.TextOf(hotkey))))));

            object selectKey = FnsAvalonia.Input("off", 40, 220);
            FnsAvalonia.SetText(selectKey, _app.Settings.SelectKey);
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(Label("Naming selection key", 250), selectKey,
                FnsAvalonia.Button("Save key", () => Run(screen, () => _app.SetSelectKey(FnsAvalonia.TextOf(selectKey))))));

            object opacity = FnsAvalonia.Control("Controls.Slider");
            FnsReflect.Set(opacity, "Minimum", 0.0);
            FnsReflect.Set(opacity, "Maximum", 100.0);
            FnsReflect.Set(opacity, "Value", Math.Round(_app.Settings.GhostOpacity * 100.0));
            FnsReflect.Set(opacity, "Width", 300.0);
            FnsAvalonia.Align(opacity, null, "Center");
            object opacityText = Label(Math.Round(_app.Settings.GhostOpacity * 100.0) + " %", 70);
            FnsReflect.On(opacity, "ValueChanged", (_, _) =>
            {
                double value = FnsReflect.Get(opacity, "Value") is double d ? Math.Round(d) : 25;
                FnsReflect.Set(opacityText, "Text", value + " %");
                _app.Overlays.Opacity = (float)(value / 100.0);
            });
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(Label("Ghost opacity (overlays)", 250), opacity, opacityText,
                FnsAvalonia.Button("Save", () => Run(screen, () => _app.SetGhostOpacity(_app.Overlays.Opacity)), 90)));

            FnsAvalonia.Add(screen.Body, CheckBox("Home Grid refuses to land on other grids (clearance check)", _app.Settings.HomeClearanceCheck,
                on => Run(screen, () => _app.SetClearanceCheck(on))));
            FnsAvalonia.Add(screen.Body, CheckBox("Debug logging (step-by-step lines in the SE2 log)", _app.Settings.DebugLogging,
                on => Run(screen, () => _app.SetDebug(on))));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Hint("Settings file: " + _app.SettingsFile));
            if (_app.SettingsError != null)
                screen.Feedback(_app.SettingsError, FnsTokens.Caution);
        });
    }

    private string Status()
    {
        string build = BtGame.GameBuild;
        return "Mod v" + BuildToolsApp.Version + " · SE2 " + build + (build == BuildToolsApp.ValidatedBuild ? " (validated)" : " (validated on " + BuildToolsApp.ValidatedBuild + ")") +
               (_app.StandingDown ? Environment.NewLine + "Standing down: the Build Tools Pulsar plugin is loaded." : string.Empty);
    }

    private string GridReport()
    {
        string text = SymmetryTools.Status();
        try
        {
            text += Environment.NewLine + Environment.NewLine + SymmetryTools.Info();
            GridRef grid = BtGame.RequireTarget();
            if (_app.Freeze.Describe(grid) is { } frozen)
                text += Environment.NewLine + frozen;
        }
        catch (InvalidOperationException)
        {
            // Status already says why there is no target.
        }

        if (_app.Overlays.Current != null)
            text += Environment.NewLine + Environment.NewLine + "Overlay: " + _app.Overlays.Summary;

        return text;
    }

    private static string Describe(int?[] planes)
    {
        var parts = new string[3];
        for (int axis = 0; axis < 3; axis++)
            parts[axis] = GridMath.DescribePlane("XYZ"[axis], planes[axis] ?? GridMath.DisabledPlane);

        return string.Join(" · ", parts);
    }

    internal static void Run(FnsScreen screen, Func<string> action)
    {
        try
        {
            screen.Feedback(action());
        }
        catch (Exception error)
        {
            if (!(error is InvalidOperationException || error is ArgumentException))
                BtLog.Info("Screen action failed: " + error);

            screen.Feedback(BtLog.Describe(error), FnsTokens.Warning);
        }
    }

    private static object Wrap(object text, double maxWidth)
    {
        FnsReflect.Set(text, "TextWrapping", FnsAvalonia.Enum("Media.TextWrapping", "Wrap"));
        FnsReflect.Set(text, "MaxWidth", maxWidth);
        return text;
    }

    private static object Label(string text, double width)
    {
        object label = FnsAvalonia.Text(text);
        FnsReflect.Set(label, "Width", width);
        FnsAvalonia.Align(label, null, "Center");
        return label;
    }

    internal static object Scroll(object content, double maxHeight)
    {
        object scroll = FnsAvalonia.Control("Controls.ScrollViewer");
        FnsReflect.Set(scroll, "Content", content);
        FnsReflect.Set(scroll, "MaxHeight", maxHeight);
        return scroll;
    }

    private static object CheckBox(string text, bool value, Action<bool> changed)
    {
        object box = FnsAvalonia.Control("Controls.CheckBox");
        FnsReflect.Set(box, "Content", FnsAvalonia.Text(text));
        FnsReflect.Set(box, "IsChecked", (bool?)value);
        FnsReflect.On(box, "IsCheckedChanged", (_, _) => changed(FnsReflect.Get(box, "IsChecked") is true));
        return box;
    }
}
