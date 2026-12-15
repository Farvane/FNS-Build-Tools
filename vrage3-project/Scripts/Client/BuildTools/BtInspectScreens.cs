// FNS Build Tools (vanilla mod): the Inspect and Naming windows (kit FnsScreen). Ports of the plugin's InspectScreen.cs and
// NamingScreen.cs. Buttons that need your aim or position close the window first; their result shows as a toast.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Fns.ModUi;

namespace Farvane.BuildTools.Mod;

/// <summary>Opens the Inspect and Naming windows.</summary>
internal sealed class BtInspectScreens
{
    private static readonly string[] FindModes = { "Type", "Name", "Colour", "Off-palette" };

    private readonly FnsUi _ui;
    private readonly BuildToolsApp _app;
    private int _findMode;
    private string _findQuery = string.Empty;

    public BtInspectScreens(FnsUi ui, BuildToolsApp app)
    {
        _ui = ui;
        _app = app;
    }

    private InspectTools Tools => _app.Inspect;

    public void OpenInspect()
    {
        FnsScreen.Open(_ui, "Inspect", screen =>
        {
            object status = FnsAvalonia.Hint(string.Empty);
            void Refresh() => FnsAvalonia.SetText(status, _app.Overlays.Current == null ? "No overlay is running." : _app.Overlays.Summary);
            object Act(string label, Func<string> action) => FnsAvalonia.Button(label, () =>
            {
                BtScreens.Run(screen, action);
                Refresh();
            });
            object Closing(string label, Func<string> action) => FnsAvalonia.Button(label, () =>
            {
                screen.Close();
                BuildToolsApp.Toast(action);
            });
            object Later(string label, Action<Action<string>> start) => FnsAvalonia.Button(label, () => RunLater(screen, start, Refresh));

            object body = FnsAvalonia.Stack();
            void Section(string title, string note, params object[] content)
            {
                FnsAvalonia.Add(body, FnsAvalonia.Heading(title));
                foreach (object item in content)
                    FnsAvalonia.Add(body, item);

                FnsAvalonia.Add(body, FnsAvalonia.Hint(note));
            }

            object preflight = FnsAvalonia.Stack();
            void ShowPreflight()
            {
                FnsAvalonia.Clear(preflight);
                foreach (PreflightRow row in Tools.LastPreflight)
                {
                    string mark = row.Issues == null ? "–" : row.Issues == 0 ? "OK" : row.Issues.Value.ToString(CultureInfo.InvariantCulture);
                    object text = FnsAvalonia.Text(mark + "   " + row.Check + ": " + row.Detail, FnsTokens.BodySize,
                        row.Issues == null ? FnsTokens.TextSecondary : row.Issues == 0 ? FnsTokens.TextPrimary : FnsTokens.Caution);
                    FnsReflect.Set(text, "Width", 660.0);
                    FnsAvalonia.Add(preflight, row.Show is { } show ? FnsAvalonia.Row(text, Act("Show", show)) : FnsAvalonia.Row(text));
                }
            }

            ShowPreflight();
            Section("Preflight", "Every check on the ship you look at, with its subgrids. Air leaks and engineer access start from where you stand. Show opens a check's view.",
                FnsAvalonia.Row(Act("Run preflight check", () =>
                {
                    string verdict = Tools.Preflight();
                    ShowPreflight();
                    return verdict;
                })), preflight);

            Section("Overlays", "One runs at a time and only your view changes. Conveyor view: networks in colour; outlined ports: red not linked, yellow building, orange near miss, grey open end. " +
                "Split preview: what falls off if the aimed block goes. Weak points: blocks that alone hold 4 or more on. Leak finder: the way out of the space you stand in. Trace: mark two blocks to see the conveyor route.",
                FnsAvalonia.Row(Act("Conveyor view", Tools.ToggleConveyor), Act("Asymmetry finder", Tools.ToggleAsymmetry), Act("Weak points", Tools.ToggleWeakPoints), Act("Overlay off", _app.Overlays.Stop)),
                FnsAvalonia.Row(Closing("Split preview (aim)", Tools.ToggleSplit), Closing("Leak finder (from here)", Tools.ToggleLeak), Closing("Trace: mark A / B (aim)", Tools.MarkTrace)));

            Section("Checks", "Construction: unfinished yellow, damaged red, and the components still needed. Exhaust: flames and your blocks inside them. Turret arcs: rays your hull blocks (red) and blind spots (magenta). " +
                "Rooms: enclosed spaces with volumes. Engineer access: functional blocks out of tool reach from where you stand. Turret arcs, rooms and access update when you press Refresh.",
                FnsAvalonia.Row(Act("Construction view", Tools.ToggleConstruction), Act("Exhaust check", Tools.ToggleExhaust), Act("Turret arcs", Tools.ToggleTurrets), Act("Rooms", Tools.ToggleRooms)),
                FnsAvalonia.Row(Closing("Engineer access (from here)", Tools.ToggleAccess), Act("Refresh", _app.Overlays.Refresh)));

            Section("Section view", "Cuts whole blocks past a plane along the axis you face; the slab keeps one 2.5 m deck. Armour is cut in 8 m sectors.",
                FnsAvalonia.Row(Act("On / off", Tools.ToggleSection), Act("Flip", () => Tools.Section(s => s.Flip())), Act("Cut / slab", () => Tools.Section(s => s.ToggleSlab())),
                    Closing("Re-aim (facing)", () => Tools.Section(s => s.Reaim()))),
                FnsAvalonia.Row(Act("−1 m", () => Tools.Section(s => s.Move(-4))), Act("−1 cell", () => Tools.Section(s => s.Move(-1))),
                    Act("+1 cell", () => Tools.Section(s => s.Move(1))), Act("+1 m", () => Tools.Section(s => s.Move(4)))));

            Section("Snapshot", "Saves the grid's blocks under its name, then shows what was added (green), removed (red outlines), replaced or turned (yellow) and repainted (cyan) since.",
                FnsAvalonia.Row(Act("Take snapshot", Tools.TakeSnapshot), Act("Show changes since snapshot", Tools.ToggleSnapshotDiff)));

            object query = FnsAvalonia.Input("cargo 150 · PORT LIGHT · #3584C4 · preset name", 200, 420);
            FnsAvalonia.SetText(query, _findQuery);
            FnsAvalonia.OnTextChanged(query, () => _findQuery = FnsAvalonia.TextOf(query));
            object mode = Picker(FindModes, _findMode, i => _findMode = i, 160);
            string FindNow() => Tools.Find((FindMode)_findMode, _findQuery);
            FnsAvalonia.OnEnter(query, () =>
            {
                BtScreens.Run(screen, FindNow);
                Refresh();
            });
            Section("Find blocks", "Type: words in the block type. Name: words in a block's name. Colour: #RRGGBB. Off-palette: paint not in a Paint Gun Color Picker preset (its name) or a list of #RRGGBB colours.",
                FnsAvalonia.Row(mode, query, Act("Find", FindNow)),
                FnsAvalonia.Row(Act("Select matches for naming", () => _app.Overlays.Current is FindOverlay find
                    ? _app.Naming.Add(find.Matched) : throw new InvalidOperationException("Find blocks first"))));

            object paint = FnsAvalonia.Input("#RRGGBB", 9, 130);
            Section("Repaint", "Repaint matches gives every block the find matched the new colour. Snap moves every off-palette block of the ship to its nearest palette colour. Your own grids, in single player or a game you host.",
                FnsAvalonia.Row(paint, Later("Repaint matches", report => Tools.RepaintFound(FnsAvalonia.TextOf(paint), report)),
                    Later("Snap off-palette to nearest", report => Tools.SnapToPalette(_findMode == (int)FindMode.OffPalette ? _findQuery : string.Empty, report)),
                    Later("Undo repaint", Tools.UndoRepaint)));

            Section("Fix asymmetry", "Plan shows the missing mirror blocks (cyan; magenta for a left/right counterpart) before anything changes. Apply places them fully built, painted like their source: creative mode, your own grid. " +
                "Undo removes the last fix (up to 64 blocks). Check mirror rules compares the rules with blocks that already have their twin.",
                FnsAvalonia.Row(Act("Plan fix", _app.Fix.Plan), Later("Apply fix", _app.Fix.Apply), Later("Undo last fix", _app.Fix.Undo), Act("Check mirror rules", _app.Fix.CheckMirrors)));

            object stats = FnsAvalonia.Control("Controls.TextBox");
            FnsReflect.Set(stats, "IsReadOnly", true);
            FnsReflect.Set(stats, "AcceptsReturn", true);
            FnsReflect.Set(stats, "Height", 220.0);
            FnsReflect.Set(stats, "FontFamily", FnsReflect.CallStatic(FnsReflect.Avalonia("Avalonia.Media.FontFamily"), "Parse", "Consolas, Courier New, monospace"));
            Func<string> Stats(bool ship) => () =>
            {
                FnsAvalonia.SetText(stats, Tools.Stats(ship));
                return "Stats ready. Click in the text, then Ctrl+A and Ctrl+C copy them.";
            };
            Section("Grid stats", "Blocks, PCU, mass, size, components and the resource budget.",
                FnsAvalonia.Row(Act("Grid stats", Stats(false)), Act("Ship stats (with subgrids)", Stats(true))), stats);

            FnsReflect.Set(body, "Width", 800.0);
            FnsReflect.Set(body, "Margin", FnsAvalonia.Thickness(0, 0, 24, 0)); // clear of the scroll bar
            FnsAvalonia.Add(screen.Body, status);
            FnsAvalonia.Add(screen.Body, BtScreens.Scroll(body, 640));
            Refresh();
        });
    }

    public void OpenNaming()
    {
        NamingTool naming = _app.Naming;
        NamingDraft draft = naming.Draft;
        FnsScreen.Open(_ui, "Naming", screen =>
        {
            IReadOnlyList<RenamePlan> plans = Array.Empty<RenamePlan>();
            object selected = FnsAvalonia.Text(string.Empty);
            object preview = FnsAvalonia.Stack();
            object location = FnsAvalonia.Input("PORT", 40, 170), system = FnsAvalonia.Input("HGR", 40, 170), function = FnsAvalonia.Input("DOOR", 40, 170);
            object start = FnsAvalonia.Input("1", 6, 90), width = FnsAvalonia.Input("2", 1, 60);
            FnsAvalonia.SetText(location, draft.Location);
            FnsAvalonia.SetText(system, draft.System);
            FnsAvalonia.SetText(function, draft.Function);
            FnsAvalonia.SetText(start, draft.Start.ToString(CultureInfo.InvariantCulture));
            FnsAvalonia.SetText(width, draft.Width.ToString(CultureInfo.InvariantCulture));

            void Preview()
            {
                plans = Array.Empty<RenamePlan>();
                FnsAvalonia.Clear(preview);
                FnsAvalonia.SetText(selected, "Selected: " + naming.Count + " block(s)");
                draft.Location = FnsAvalonia.TextOf(location);
                draft.System = FnsAvalonia.TextOf(system);
                draft.Function = FnsAvalonia.TextOf(function);
                if (!int.TryParse(FnsAvalonia.TextOf(start), NumberStyles.None, CultureInfo.InvariantCulture, out int first)
                    || !int.TryParse(FnsAvalonia.TextOf(width), NumberStyles.None, CultureInfo.InvariantCulture, out int digits) || digits < 1 || digits > 6)
                {
                    FnsAvalonia.Add(preview, FnsAvalonia.Hint("First number and number width (1 to 6) must be whole numbers."));
                    return;
                }

                draft.Start = first;
                draft.Width = digits;
                if (naming.Count == 0 || (draft.Location + draft.System + draft.Function).Trim().Length == 0)
                {
                    FnsAvalonia.Add(preview, FnsAvalonia.Hint(naming.Count == 0 ? "No functional blocks selected yet." : "Type a location, system or function."));
                    return;
                }

                plans = naming.Plan();
                foreach (RenamePlan plan in plans.Take(100))
                    FnsAvalonia.Add(preview, FnsAvalonia.Text(plan.Original + "  →  " + plan.Proposed));

                if (plans.Count > 100)
                    FnsAvalonia.Add(preview, FnsAvalonia.Hint("…and " + (plans.Count - 100) + " more."));
            }

            foreach (object box in new[] { location, system, function, start, width })
                FnsAvalonia.OnTextChanged(box, () => BtScreens.Run(screen, () =>
                {
                    Preview();
                    return string.Empty;
                }));

            var templates = new List<string> { "Template…" };
            foreach (NamingTemplate template in Templates.BuiltIn)
                templates.Add(template.Name);

            var places = new List<string> { "Room or location…" };
            var codes = new List<string> { string.Empty };
            foreach (KeyValuePair<string, string> place in Templates.Abbreviations)
            {
                places.Add(place.Key + " (" + place.Value + ")");
                codes.Add(place.Value);
            }

            object template1 = Picker(templates, 0, i =>
            {
                if (i <= 0)
                    return;

                FnsAvalonia.SetText(system, Templates.BuiltIn[i - 1].System);
                FnsAvalonia.SetText(function, Templates.BuiltIn[i - 1].Function);
            }, 220);
            object place1 = Picker(places, 0, i =>
            {
                if (i > 0)
                    FnsAvalonia.SetText(location, codes[i]);
            }, 360);

            FnsAvalonia.Add(screen.Body, selected);
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(
                FnsAvalonia.Button(naming.Selecting ? "Stop selecting in the world" : "Select in the world", () =>
                {
                    screen.Close();
                    BuildToolsApp.Toast(naming.ToggleSelecting);
                }),
                FnsAvalonia.Button("Clear selection", () => BtScreens.Run(screen, () =>
                {
                    string cleared = naming.Clear();
                    Preview();
                    return cleared;
                }))));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Hint("Select with the selection key while you aim, with Select aimed block on the radial, from Find blocks, or in the Terminal's Control Panel."));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(template1, place1));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(Labelled("Location / room", location), Labelled("System", system), Labelled("Function", function),
                Labelled("First number", start), Labelled("Width", width)));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Heading("Preview (alphabetical by current name)"));
            FnsAvalonia.Add(screen.Body, BtScreens.Scroll(preview, 360));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Row(FnsAvalonia.Button("Apply names", () => RunLater(screen, report => naming.Apply(plans, report), Preview))));
            FnsAvalonia.Add(screen.Body, FnsAvalonia.Hint("Renames blocks on grids you own, in single player or a game you host."));
            Preview();
        });
    }

    private static object Labelled(string label, object control) => FnsAvalonia.Stack(FnsAvalonia.Hint(label), control);

    /// <summary>A combo box of plain strings.</summary>
    private static object Picker(IReadOnlyList<string> items, int index, Action<int> changed, double width)
    {
        object box = FnsAvalonia.Control("Controls.ComboBox");
        FnsReflect.Set(box, "ItemsSource", items);
        FnsReflect.Set(box, "SelectedIndex", index);
        FnsReflect.Set(box, "Width", width);
        FnsReflect.Set(box, "FontSize", FnsTokens.BodySize);
        FnsReflect.On(box, "SelectionChanged", (_, _) =>
        {
            if (FnsReflect.Get(box, "SelectedIndex") is int i && i >= 0)
                changed(i);
        });
        return box;
    }

    /// <summary>An action whose outcome arrives later: in the window while it is open, as a toast when it has closed.</summary>
    private void RunLater(FnsScreen screen, Action<Action<string>> start, Action after)
    {
        screen.Feedback("Working…");
        try
        {
            start(message =>
            {
                if (!screen.IsOpen)
                {
                    _ui.Toast(message);
                    return;
                }

                screen.Feedback(message);
                after();
            });
        }
        catch (Exception error)
        {
            if (!(error is InvalidOperationException || error is ArgumentException))
                BtLog.Info("Screen action failed: " + error);

            screen.Feedback(BtLog.Describe(error), FnsTokens.Warning);
        }
    }
}
