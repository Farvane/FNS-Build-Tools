// FNS Build Tools (vanilla mod): the Grid info, Plane presets and Settings windows (kit FnsScreen; docs/UI_STANDARDS.md
// section 3). Inspect, Edit and Naming are in BtInspectScreens.cs.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Fns.ModUi;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Opens the mod's smaller windows.</summary>
internal sealed class BtScreens
{
    private static readonly TimeSpan CaptureFor = TimeSpan.FromSeconds(10);

    private readonly FnsUi _ui;
    private readonly BuildToolsApp _app;

    public BtScreens(FnsUi ui, BuildToolsApp app)
    {
        _ui = ui;
        _app = app;
    }

    // ---- Grid info ----

    public void OpenGridInfo()
    {
        FnsScreen.Open(_ui, "Grid info", screen =>
        {
            GridRef grid;
            try
            {
                grid = BtGame.RequireTarget();
            }
            catch (InvalidOperationException)
            {
                FnsAvalonia.Add(screen.Body, BtUi.Text("No grid in your crosshair. Close this window, look at a ship or station, and open it again.", 700, FnsTokens.BodySize, FnsTokens.Caution));
                return;
            }

            var form = new BtForm(_ui, screen);
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Heading(grid.Name));
            foreach ((string label, string value) in Facts(grid))
                FnsAvalonia.Add(screen.Body, BtUi.Fact(label, value));

            FnsAvalonia.Add(screen.Body, BtUi.Section("Blocks, components and power"));
            object list = FnsAvalonia.Control("Controls.TextBox");
            FnsReflect.Set(list, "IsReadOnly", true);
            FnsReflect.Set(list, "AcceptsReturn", true);
            FnsReflect.Set(list, "Height", 260.0);
            FnsReflect.Set(list, "FontSize", BtUi.Small);
            FnsReflect.Set(list, "Foreground", FnsAvalonia.Brush(FnsTokens.TextPrimary));
            FnsReflect.Set(list, "FontFamily", FnsReflect.CallStatic(FnsReflect.Avalonia("Avalonia.Media.FontFamily"), "Parse", "Consolas, Courier New, monospace"));
            FnsReflect.Set(list, "IsVisible", false);
            Func<string> Stats(bool ship) => () =>
            {
                FnsAvalonia.SetText(list, _app.Inspect.Stats(ship));
                FnsReflect.Set(list, "IsVisible", true);
                return string.Empty;
            };
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(
                form.Button("List this grid", Stats(false)),
                form.Button("List the whole ship", Stats(true)),
                form.Button("Copy the list", () =>
                {
                    FnsReflect.Call(list, "SelectAll");
                    FnsReflect.Call(list, "Copy");
                    return "Copied.";
                }, () => FnsAvalonia.TextOf(list).Length == 0 ? string.Empty : null)));
            FnsAvalonia.Add(screen.Body, list);
            form.Update();
        });
    }

    private List<(string Label, string Value)> Facts(GridRef grid)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        GridSpans s = grid.Bounds();
        int attached = grid.Ship().Count - 1;
        var facts = new List<(string, string)>
        {
            ("Size", string.Format(inv, "{0:0.00} × {1:0.00} × {2:0.00} m (X × Y × Z)", s.X.Meters, s.Y.Meters, s.Z.Meters)),
            ("Blocks", grid.BlockCount.ToString("N0", inv) + (attached > 0 ? ", plus " + attached + " attached grid" + (attached == 1 ? string.Empty : "s") : string.Empty)),
        };

        int?[] planes = grid.Planes();
        var on = new List<string>();
        for (int axis = 0; axis < 3; axis++)
            if (planes[axis] is { } plane)
                on.Add("XYZ"[axis] + (plane == s.Get(axis).PlaneDistance ? " (at the center)" : string.Empty));

        facts.Add(("Symmetry planes", on.Count == 0 ? "None set" : string.Join(", ", on)));
        if (grid.Mass() is { } mass)
        {
            facts.Add(("Mass", GridStats.Mass(mass.Mass)));
            Vector3 com = mass.CenterOfMass;
            double[] off = { com.X - s.X.PlaneDistance * 0.125, com.Y - s.Y.PlaneDistance * 0.125, com.Z - s.Z.PlaneDistance * 0.125 };
            var parts = new List<string>();
            for (int axis = 0; axis < 3; axis++)
                if (Math.Abs(off[axis]) >= 0.05)
                    parts.Add(string.Format(inv, "{0:0.00} m toward {1}{2}", Math.Abs(off[axis]), off[axis] > 0 ? "+" : "−", "XYZ"[axis]));

            facts.Add(("Center of mass", parts.Count == 0 ? "In the middle of the grid" : "Off the middle: " + string.Join(", ", parts)));
            try
            {
                facts.Add(("Thrust", ThrustTool.Report()));
            }
            catch (InvalidOperationException)
            {
                facts.Add(("Thrust", "No thrusters on this grid"));
            }
        }
        else
        {
            facts.Add(("Mass", "Not available: this grid is static"));
        }

        if (_app.Freeze.Describe(grid) is { } frozen)
            facts.Add(("Freeze", frozen));

        return facts;
    }

    // ---- Plane presets ----

    public void OpenPlanePresets()
    {
        FnsScreen.Open(_ui, "Plane presets", screen =>
        {
            var form = new BtForm(_ui, screen);
            object name = FnsAvalonia.Input("e.g. Hangar bay", BtSettings.MaxPresetNameLength, 280);
            object list = FnsAvalonia.Stack();

            string? NoGrid()
            {
                try
                {
                    BtGame.RequireTarget();
                    return null;
                }
                catch (InvalidOperationException)
                {
                    return "Look at a grid before you open this window.";
                }
            }

            string? CannotSave() => NoGrid() ?? (SymmetryTools.CurrentPlanes() is { } p && p[0] == null && p[1] == null && p[2] == null ? "This grid has no symmetry planes to save."
                : BtSettings.NormalizeName(FnsAvalonia.TextOf(name)).Length == 0 ? "Type a name first." : null);

            void Rebuild()
            {
                FnsAvalonia.Clear(list);
                if (_app.Settings.PlanePresets.Count == 0)
                    FnsAvalonia.Add(list, BtUi.Note("No saved presets yet.", 600));
                else
                    FnsAvalonia.Add(list, BtUi.Note("Use sets all three planes on the grid in your crosshair; an axis the preset has no plane for is turned off.", 860));

                bool usable = NoGrid() == null;
                foreach (string key in _app.Settings.PlanePresets.Keys)
                {
                    string preset = key;
                    object use = form.Button("Use", () => _app.ApplyPlanePreset(preset), null, null, 90);
                    FnsAvalonia.SetEnabled(use, usable);
                    FnsAvalonia.Add(list, FnsAvalonia.Row(BtUi.Text(preset, 280), BtUi.Note(Describe(_app.Settings.PlanePresets[preset]), 330), use,
                        form.Button("Delete", () => _app.DeletePlanePreset(preset), null, null, 90)));
                }
            }

            object saveNote = BtUi.Note("Saves the symmetry planes of the grid in your crosshair.", 420);
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(name, form.Button("Save planes", () => _app.SavePlanePreset(FnsAvalonia.TextOf(name)), CannotSave, saveNote), saveNote));
            FnsAvalonia.OnTextChanged(name, form.Update);
            FnsAvalonia.Add(screen.Body, BtUi.Section("Saved presets"));
            FnsAvalonia.Add(screen.Body, Scroll(list, 460));
            form.OnUpdate(Rebuild);
            form.Update();
        });
    }

    private static string Describe(int?[] planes)
    {
        var parts = new List<string>();
        for (int axis = 0; axis < 3; axis++)
            if (planes[axis] is { } plane)
                parts.Add(GridMath.DescribePlane("XYZ"[axis], plane));

        return string.Join(" · ", parts);
    }

    // ---- Settings ----

    public void OpenSettings()
    {
        FnsScreen.Open(_ui, "Settings", screen =>
        {
            var form = new BtForm(_ui, screen);
            FnsAvalonia.Add(screen.Body, BtUi.Note("Changes are saved as you make them.", 800));
            if (_app.StandingDown)
                FnsAvalonia.Add(screen.Body, BtUi.Text("The Build Tools Pulsar plugin is loaded, so this mod stays idle.", 800, FnsTokens.BodySize, FnsTokens.Caution));

            KeyRow(screen, form, "Open the menu", () => _app.Settings.Hotkey, _app.SetHotkey, BtSettings.DefaultHotkey, needsModifier: true);
            KeyRow(screen, form, "Select a block for naming", () => _app.Settings.SelectKey, _app.SetSelectKey, BtSettings.DefaultSelectKey, needsModifier: false);

            // The slider draws its own number, so the label names the unit.
            object opacity = FnsAvalonia.Control("Controls.Slider");
            FnsReflect.Set(opacity, "Minimum", 0.0);
            FnsReflect.Set(opacity, "Maximum", 100.0);
            FnsReflect.Set(opacity, "Value", Math.Round(_app.Settings.GhostOpacity * 100.0));
            FnsReflect.Set(opacity, "Width", 400.0);
            FnsAvalonia.Align(opacity, null, "Center");
            DateTime saveAt = DateTime.MaxValue;
            FnsReflect.On(opacity, "ValueChanged", (_, _) =>
            {
                float value = FnsReflect.Get(opacity, "Value") is double d ? (float)(Math.Round(d) / 100.0) : 0.25f;
                if (Math.Abs(value - _app.Overlays.Opacity) < 0.001f)
                    return;

                _app.Overlays.Opacity = value;
                bool waiting = saveAt != DateTime.MaxValue;
                saveAt = DateTime.UtcNow + TimeSpan.FromMilliseconds(500);
                if (waiting)
                    return;

                // Saved once the slider rests, also when the window has closed by then.
                BtTasks.Session.Every(TimeSpan.FromMilliseconds(100), () =>
                {
                    if (DateTime.UtcNow < saveAt)
                        return false;

                    saveAt = DateTime.MaxValue;
                    if (screen.IsOpen)
                        form.Run(() => _app.SetGhostOpacity(_app.Overlays.Opacity));
                    else
                        _app.SetGhostOpacity(_app.Overlays.Opacity);

                    return true;
                });
            });
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(BtUi.Text("See-through blocks (% solid)", 300), opacity));

            FnsAvalonia.Add(screen.Body, CheckBox("Stop Home Grid from landing on other grids", _app.Settings.HomeClearanceCheck, on => form.Run(() => _app.SetClearanceCheck(on))));
            FnsAvalonia.Add(screen.Body, CheckBox("Write details to the game log (for bug reports)", _app.Settings.DebugLogging, on => form.Run(() => _app.SetDebug(on))));

            string build = BtGame.GameBuild;
            FnsAvalonia.Add(screen.Body, BtUi.Note("Build Tools v" + BuildToolsApp.Version + ", tested on SE2 " + BuildToolsApp.ValidatedBuild +
                (build == BuildToolsApp.ValidatedBuild ? string.Empty : "; you are on " + build) + Environment.NewLine + "Settings file: %AppData%\\SpaceEngineers2\\FNS\\BuildTools\\settings.json", 800));
            if (_app.SettingsError != null)
                screen.Feedback(_app.SettingsError, FnsTokens.Caution);

            form.Update();
        });
    }

    /// <summary>A key setting: press the button, then the new keys.</summary>
    private void KeyRow(FnsScreen screen, BtForm form, string label, Func<string> current, Func<string, string> set, string standard, bool needsModifier)
    {
        object key = FnsAvalonia.Button(string.Empty, () => { }, 230);
        FnsAvalonia.Align(key, null, "Center");
        bool capturing = false;
        form.OnUpdate(() =>
        {
            if (!capturing)
                FnsReflect.Set(key, "Content", current().Length == 0 ? "Off" : current());
        });
        FnsReflect.On(key, "Click", (_, _) =>
        {
            if (capturing)
                return;

            capturing = true;
            FnsReflect.Set(key, "Content", "Press the new keys…");
            DateTime until = DateTime.UtcNow + CaptureFor;
            bool released = false;
            BtTasks.Session.Every(TimeSpan.Zero, () =>
            {
                if (!screen.IsOpen)
                    return true;

                string? held = FnsChord.Held(_ui);
                released |= held == null; // Enter or Space may have pressed the button
                if (held == null || !released)
                {
                    if (DateTime.UtcNow < until)
                        return false;

                    capturing = false;
                    form.Update();
                    return true;
                }

                capturing = false;
                form.Run(() => needsModifier && held.IndexOf('+') < 0
                    ? throw new InvalidOperationException("Hold Ctrl, Alt or Shift as well: " + held + " alone would open the menu while you play")
                    : set(held));
                return true;
            });
        });
        FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(BtUi.Text(label, 300), key,
            form.Button("Default", () => set(standard), () => current() == standard ? string.Empty : null),
            form.Button("Turn off", () => set(string.Empty), () => current().Length == 0 ? string.Empty : null)));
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
