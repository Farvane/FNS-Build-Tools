// FNS Build Tools (vanilla mod): the Inspect, Edit and Naming windows (kit FnsScreen). Inspect only looks: preflight, views
// and the snapshot. Edit changes the ship: find and repaint, palette, fix asymmetry. Anything whose result is in the world
// closes the window first, because the window covers it; the color key then stays on the HUD (BtLegend).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Fns.ModUi;

namespace Farvane.BuildTools.Mod;

/// <summary>Opens the Inspect, Edit and Naming windows.</summary>
internal sealed class BtInspectScreens
{
    private const double Width = 1120;
    private const double Column = 550;

    private static readonly string[] FindModes = { "Block type", "Block name", "Color", "Not on a palette" };
    private static readonly string[] FindExamples = { "e.g. cargo", "e.g. PORT LIGHT", "e.g. #3584C4", "e.g. a color picker preset, or #3584C4 #E96512" };

    private readonly FnsUi _ui;
    private readonly BuildToolsApp _app;
    private int _findMode;
    private string _findQuery = string.Empty;
    private string _newColor = string.Empty;

    public BtInspectScreens(FnsUi ui, BuildToolsApp app)
    {
        _ui = ui;
        _app = app;
    }

    private InspectTools Tools => _app.Inspect;

    // ---- Inspect ----

    public void OpenInspect(bool preflight = false)
    {
        FnsScreen.Open(_ui, "Inspect", screen =>
        {
            var form = new BtForm(_ui, screen);
            string? noGrid = Target(screen);

            // The view that is on now, and how to turn it off.
            object current = BtUi.Text(string.Empty, 800);
            object off = form.Button("Turn off", _app.Overlays.Stop, null, null, 120);
            object refresh = form.Button("Refresh", _app.Overlays.Refresh, null, null, 120);
            object currentRow = FnsAvalonia.Row(current, refresh, off);
            form.OnUpdate(() =>
            {
                Overlay? view = _app.Overlays.Current;
                FnsReflect.Set(currentRow, "IsVisible", view != null);
                FnsReflect.Set(refresh, "IsVisible", view != null && !view.RecomputeOnChange);
                if (view != null)
                    FnsAvalonia.SetText(current, "On now: " + view.Name + ". " + _app.Overlays.Finding);
            });
            FnsAvalonia.Add(screen.Body, currentRow);

            object body = FnsAvalonia.Stack();
            object results = FnsAvalonia.Stack();
            object checkNote = BtUi.Note("Checks the whole ship, subgrids included, for common problems. Air leaks and reach are checked from where you stand.", 820);
            string RunPreflight()
            {
                string verdict = Tools.Preflight();
                ShowPreflight(form, results);
                return verdict;
            }

            FnsAvalonia.Add(body, FnsAvalonia.Row(form.Button("Run preflight check", RunPreflight, () => noGrid, null, 220), checkNote));
            FnsAvalonia.Add(body, results);
            ShowPreflight(form, results);

            FnsAvalonia.Add(body, BtUi.Section("Views"));
            object left = FnsAvalonia.Stack(), right = FnsAvalonia.Stack();
            FnsReflect.Set(left, "Width", Column);
            FnsReflect.Set(right, "Width", Column);
            void View<T>(object column, string name, string what, Func<string> toggle, Func<string?>? blocked = null) where T : Overlay
            {
                // Captured, not Is<T>() in the lambda: in game every row then shared one delegate, and one view lit them all.
                Type kind = typeof(T);
                FnsAvalonia.Add(column, Tool(form, name, what, toggle, () => _app.Overlays.Current?.GetType() == kind, () => noGrid ?? blocked?.Invoke()));
            }

            View<ConveyorOverlay>(left, "Conveyor view", "Pipe networks in color, and ports that do not connect.", Tools.ToggleConveyor);
            View<TraceOverlay>(left, "Conveyor trace", "The route between two blocks. Aim at one end, Show, then the same at the other end.", Tools.MarkTrace);
            View<SectionOverlay>(left, "Section view", "Cuts the ship open where you face. Move the cut from the radial.", Tools.ToggleSection);
            View<SplitOverlay>(left, "Split preview", "What falls off if the block you aim at is removed.", Tools.ToggleSplit);
            View<WeakPointsOverlay>(left, "Weak points", "Single blocks that hold 4 or more others on.", Tools.ToggleWeakPoints);
            View<LeakOverlay>(left, "Leak finder", "The way out of the room you stand in.", Tools.ToggleLeak);
            View<RoomsOverlay>(left, "Rooms", "Sealed rooms and their volumes.", Tools.ToggleRooms);

            View<ConstructionOverlay>(right, "Construction view", "Unfinished and damaged blocks, and the parts they still need.", Tools.ToggleConstruction);
            View<AccessOverlay>(right, "Engineer access", "Blocks you cannot reach on foot from where you stand.", Tools.ToggleAccess);
            View<ExhaustOverlay>(right, "Exhaust check", "Thruster flames that pass through your own blocks.", Tools.ToggleExhaust);
            View<TurretOverlay>(right, "Turret arcs", "Where your hull blocks your turrets, and blind spots.", Tools.ToggleTurrets);
            View<AsymmetryOverlay>(right, "Asymmetry finder", "Blocks without a mirror on the other side.", Tools.ToggleAsymmetry, NoPlanes);
            View<SnapshotOverlay>(right, "Changes since snapshot", "What was added, removed, replaced or repainted.", Tools.ToggleSnapshotDiff, NoSnapshot);
            object snapshotNote = BtUi.Note("Remembers the grid as it is now, to compare with later.", 400);
            FnsAvalonia.Add(right, FnsAvalonia.Row(Titled("Take a snapshot", snapshotNote), form.Button("Save", Tools.TakeSnapshot, () => noGrid, null, 110)));

            FnsAvalonia.Add(body, FnsAvalonia.Row(left, right));
            FnsReflect.Set(body, "Width", Width);
            FnsReflect.Set(body, "Margin", FnsAvalonia.Thickness(0, 0, 24, 0));
            FnsAvalonia.Add(screen.Body, BtScreens.Scroll(body, 680));
            if (preflight && noGrid == null)
                form.Run(RunPreflight);
            else
                form.Update();
        });
    }

    /// <summary>The preflight results: problems first, then what could not be checked, then what is fine.</summary>
    private void ShowPreflight(BtForm form, object results)
    {
        FnsAvalonia.Clear(results);
        FnsReflect.Set(results, "Spacing", 6.0);
        var rows = new List<PreflightRow>(Tools.LastPreflight.OrderBy(r => r.Issues > 0 ? 0 : r.Issues == null ? 1 : 2));
        foreach (PreflightRow row in rows)
        {
            bool problem = row.Issues > 0;
            string color = problem ? FnsTokens.Caution : row.Issues == 0 ? FnsTokens.Ok : FnsTokens.TextSecondary;
            string state = problem ? row.Issues + (row.Issues == 1 ? " issue" : " issues") : row.Issues == 0 ? "OK" : "Info";
            string detail = row.Detail.Length == 0 ? string.Empty : char.ToUpperInvariant(row.Detail[0]) + row.Detail.Substring(1);
            var cells = new List<object>
            {
                BtUi.Text(state, 90, BtUi.Small, color),
                BtUi.Text(row.Check, 210, BtUi.Small),
                BtUi.Text(detail, 660, BtUi.Small, problem ? FnsTokens.TextPrimary : FnsTokens.TextSecondary),
            };

            // Show only where there is something to see.
            if (row.Show is { } show && row.Issues != 0)
                cells.Add(form.Closing("Show", () => _app.ShowView(show), null, null, 90));

            FnsAvalonia.Add(results, FnsAvalonia.Row(cells.ToArray()));
        }
    }

    /// <summary>One view: its name, one line on what it does (or why it cannot run), and Show or Turn off.</summary>
    private object Tool(BtForm form, string name, string what, Func<string> toggle, Func<bool> isOn, Func<string?> blocked)
    {
        object note = BtUi.Note(what, 400);
        object button = FnsAvalonia.Button("Show", () => { }, 110);
        object title = BtUi.Text(name, 400);
        form.Explain(button, () => isOn() ? null : blocked(), note);
        form.OnUpdate(() =>
        {
            bool on = isOn();
            FnsReflect.Set(button, "Content", on ? "Turn off" : "Show");
            FnsAvalonia.SetText(title, on ? name + " (on)" : name);
            FnsReflect.Set(title, "Foreground", FnsAvalonia.Brush(on ? FnsTokens.Ok : FnsTokens.TextPrimary));
        });
        FnsReflect.On(button, "Click", (_, _) =>
        {
            if (isOn())
            {
                form.Run(_app.Overlays.Stop);
                return;
            }

            form.Close();
            _app.ShowView(toggle);
        });
        return FnsAvalonia.Row(Titled(title, note), button);
    }

    // ---- Edit ----

    public void OpenEdit()
    {
        FnsScreen.Open(_ui, "Edit", screen =>
        {
            var form = new BtForm(_ui, screen);
            string? noGrid = Target(screen);
            object body = FnsAvalonia.Stack();
            FindOverlay? Found() => _app.Overlays.Current is FindOverlay { Matched.Count: > 0 } find ? find : null;
            string? NoMatches() => Found() == null ? "Find some blocks first." : null;

            // 1. Find
            FnsAvalonia.Add(body, BtUi.Section("Find blocks"));
            object query = FnsAvalonia.Input(FindExamples[_findMode], 200, 430);
            FnsAvalonia.SetText(query, _findQuery);
            FnsAvalonia.OnTextChanged(query, () => _findQuery = FnsAvalonia.TextOf(query));
            object mode = BtUi.Picker(FindModes, _findMode, i =>
            {
                _findMode = i;
                FnsReflect.Set(query, query.GetType().GetProperty("PlaceholderText") != null ? "PlaceholderText" : "Watermark", FindExamples[i]);
            }, 190);
            string Find() => Tools.Find((FindMode)_findMode, _findQuery);
            FnsAvalonia.OnEnter(query, () => form.Run(Find));
            FnsAvalonia.Add(body, FnsAvalonia.Row(mode, query, form.Button("Use aimed block", () =>
            {
                (GridRef _, object block) = BtGame.AimedBlock();
                FnsAvalonia.SetText(query, _findMode == (int)FindMode.Type ? BlockInfo.TypeName(block)
                    : _findMode == (int)FindMode.Name ? BlockInfo.ShownName(block) : PaintOf(block));
                return "Filled in from the block in your crosshair. Press Find.";
            }, () => noGrid), form.Button("Find", Find, () => noGrid, null, 90)));
            object found = BtUi.Text(string.Empty, Width, BtUi.Small, FnsTokens.TextSecondary);
            form.OnUpdate(() => FnsAvalonia.SetText(found, _app.Overlays.Current is FindOverlay ? _app.Overlays.Finding : "Searches the ship in your crosshair, subgrids included."));
            FnsAvalonia.Add(body, found);
            FnsAvalonia.Add(body, FnsAvalonia.Row(
                form.Closing("Look at the matches", () => { }, NoMatches),
                form.Button("Select them for naming", () => _app.Naming.Add(Found()!.Matched), NoMatches)));

            // 2. Repaint
            FnsAvalonia.Add(body, BtUi.Section("Repaint the matches"));
            object color = FnsAvalonia.Input("e.g. #3584C4", 9, 150);
            object sample = BtUi.Swatch("#00000000", 34);
            void Sample() => FnsReflect.Set(sample, "Background", FnsAvalonia.Brush(BlockFilter.TryParseHex(_newColor, out (byte, byte, byte) rgb) ? BlockFilter.Hex(rgb) : "#00000000"));
            FnsAvalonia.SetText(color, _newColor);
            FnsAvalonia.OnTextChanged(color, () =>
            {
                _newColor = FnsAvalonia.TextOf(color);
                Sample();
                form.Update();
            });
            Sample();
            object repaintNote = BtUi.Note("Gives every match the new color.", 380);
            FnsAvalonia.Add(body, FnsAvalonia.Row(BtUi.Text("New color", 110), sample, color,
                form.Later("Repaint matches", report => Tools.RepaintFound(_newColor, report),
                    () => NoMatches() ?? (BlockFilter.TryParseHex(_newColor, out _) ? null : "Choose a color first."), repaintNote), repaintNote));
            object swatches = FnsAvalonia.Row(BtUi.Text("Pick one", 110));
            FnsAvalonia.Add(swatches, form.Button("From aimed block", () =>
            {
                FnsAvalonia.SetText(color, PaintOf(BtGame.AimedBlock().Block));
                return "New color taken from the block in your crosshair.";
            }, () => noGrid));
            if (noGrid == null)
            {
                foreach (string hex in ShipColors(12))
                    FnsAvalonia.Add(swatches, BtUi.Swatch(hex, 34, () => FnsAvalonia.SetText(color, hex)));

                FnsAvalonia.Add(swatches, BtUi.Note("Colors on this ship", 200));
            }

            FnsAvalonia.Add(body, swatches);

            // 3. Palette
            FnsAvalonia.Add(body, BtUi.Section("Match the ship to a palette"));
            object palette = FnsAvalonia.Input(FindExamples[(int)FindMode.OffPalette], 300, 430);
            FnsAvalonia.SetText(palette, Tools.LastPalette);
            object paletteNote = BtUi.Note("Every block that is not on the palette takes the palette color closest to its own.", 420);
            FnsAvalonia.Add(body, FnsAvalonia.Row(palette, form.Later("Match to palette", report => Tools.SnapToPalette(FnsAvalonia.TextOf(palette), report),
                () => noGrid, paletteNote), paletteNote));
            object undoNote = BtUi.Note("Puts the old paint back after the last repaint or palette match.", 500);
            FnsAvalonia.Add(body, FnsAvalonia.Row(form.Later("Undo repaint", Tools.UndoRepaint, () => Tools.CanUndoRepaint ? null : "Nothing has been repainted yet.", undoNote), undoNote));

            // 4. Fix asymmetry
            FnsAvalonia.Add(body, BtUi.Section("Fix asymmetry"));
            object planNote = BtUi.Note("Closes this window and outlines the missing mirror blocks. Nothing changes yet.", 800);
            FnsAvalonia.Add(body, FnsAvalonia.Row(form.Closing("1. Show plan", () => _app.ShowView(_app.Fix.Plan),
                () => noGrid ?? NoPlanes() ?? (_app.Overlays.Current is FixPlanOverlay ? "The plan is showing. Place the blocks, or turn the view off from the radial." : null), planNote), planNote));
            object placeNote = BtUi.Note("Places the outlined blocks, finished and painted like their mirror.", 800);
            object place = form.Later("2. Place blocks", _app.Fix.Apply, () => _app.Fix.HasPlan ? null : "Show the plan first and check the outlines.", placeNote);
            form.OnUpdate(() => FnsReflect.Set(place, "Content", _app.Overlays.Current is FixPlanOverlay { Plan.Count: > 0 } plan ? "2. Place " + plan.Plan.Count + (plan.Plan.Count == 1 ? " block" : " blocks") : "2. Place blocks"));
            FnsAvalonia.Add(body, FnsAvalonia.Row(place, placeNote));
            object undoFixNote = BtUi.Note("Removes the blocks the last fix placed (up to 64).", 800);
            FnsAvalonia.Add(body, FnsAvalonia.Row(form.Later("Undo last fix", _app.Fix.Undo, () => _app.Fix.CanUndo ? null : "No fix to undo.", undoFixNote), undoFixNote));
            object testNote = BtUi.Note("For bug reports: compares this tool's mirroring with blocks that already have a mirror.", 800);
            FnsAvalonia.Add(body, FnsAvalonia.Row(form.Button("Self-check", _app.Fix.CheckMirrors, () => noGrid ?? NoPlanes(), testNote), testNote));

            FnsReflect.Set(body, "Width", Width);
            FnsReflect.Set(body, "Margin", FnsAvalonia.Thickness(0, 0, 24, 0));
            FnsAvalonia.Add(screen.Body, BtScreens.Scroll(body, 680));
            FnsAvalonia.Add(screen.Body, BtUi.Note("Changes work in single player or a game you host, on grids you own. Placing blocks also needs creative mode.", Width));
            form.Update();
        });
    }

    // ---- Naming ----

    public void OpenNaming()
    {
        NamingTool naming = _app.Naming;
        NamingDraft draft = naming.Draft;
        FnsScreen.Open(_ui, "Naming", screen =>
        {
            var form = new BtForm(_ui, screen);
            IReadOnlyList<RenamePlan> plans = Array.Empty<RenamePlan>();
            object body = FnsAvalonia.Stack();

            // 1. Select
            object selected = BtUi.Section(string.Empty);
            FnsAvalonia.Add(body, selected);
            object selectNote = BtUi.Note(naming.HasKey ? "Closes this window. Aim at a block and press " + naming.KeyText + " to add or remove it."
                : "Set a selection key in Settings first, or use Select aimed block on the radial.", 620);
            FnsAvalonia.Add(body, FnsAvalonia.Row(
                form.Closing(naming.Selecting ? "Stop selecting" : "Select blocks", () => BuildToolsApp.Toast(naming.ToggleSelecting), () => naming.HasKey || naming.Selecting ? null : "Set a selection key in Settings first, or use Select aimed block on the radial.", selectNote),
                form.Button("Clear selection", naming.Clear, () => naming.Count == 0 ? string.Empty : null), selectNote));
            FnsAvalonia.Add(body, BtUi.Note("You can also use Find blocks in the Edit window, or select blocks in the terminal's Control Panel and come back here.", 900));

            // 2. Name
            FnsAvalonia.Add(body, BtUi.Section("2. Build the name"));
            object location = FnsAvalonia.Input("e.g. PORT", 40, 200), system = FnsAvalonia.Input("e.g. HGR", 40, 200), function = FnsAvalonia.Input("e.g. DOOR", 40, 200);
            object start = FnsAvalonia.Input("e.g. 1", 6, 110), digits = FnsAvalonia.Input("e.g. 2", 1, 110);
            FnsAvalonia.SetText(location, draft.Location);
            FnsAvalonia.SetText(system, draft.System);
            FnsAvalonia.SetText(function, draft.Function);
            FnsAvalonia.SetText(start, draft.Start.ToString(CultureInfo.InvariantCulture));
            FnsAvalonia.SetText(digits, draft.Width.ToString(CultureInfo.InvariantCulture));

            var templates = new List<string> { "Fill in from a template…" };
            foreach (NamingTemplate template in Templates.BuiltIn)
                templates.Add(template.Name);

            var places = new List<string> { "Choose a room…" };
            var codes = new List<string> { string.Empty };
            foreach (KeyValuePair<string, string> place in Templates.Abbreviations)
            {
                places.Add(place.Key + " (" + place.Value + ")");
                codes.Add(place.Value);
            }

            FnsAvalonia.Add(body, FnsAvalonia.Row(
                BtUi.Picker(places, 0, i =>
                {
                    if (i > 0)
                        FnsAvalonia.SetText(location, codes[i]);
                }, 410),
                BtUi.Picker(templates, 0, i =>
                {
                    if (i <= 0)
                        return;

                    FnsAvalonia.SetText(system, Templates.BuiltIn[i - 1].System);
                    FnsAvalonia.SetText(function, Templates.BuiltIn[i - 1].Function);
                }, 290)));
            FnsAvalonia.Add(body, FnsAvalonia.Row(Labelled("Location", location), Labelled("System", system), Labelled("Function", function),
                Labelled("Start at", start), Labelled("Digits", digits)));

            // 3. Preview and apply
            FnsAvalonia.Add(body, BtUi.Section("3. Check and apply"));
            object preview = FnsAvalonia.Stack();
            FnsReflect.Set(preview, "Spacing", 4.0);
            string? problem = null;
            void Preview()
            {
                plans = Array.Empty<RenamePlan>();
                FnsAvalonia.Clear(preview);
                FnsAvalonia.SetText(selected, "1. Select blocks: " + (naming.Count == 0 ? "none yet" : naming.Count + " selected"));
                draft.Location = FnsAvalonia.TextOf(location);
                draft.System = FnsAvalonia.TextOf(system);
                draft.Function = FnsAvalonia.TextOf(function);
                bool numbers = int.TryParse(FnsAvalonia.TextOf(start), NumberStyles.None, CultureInfo.InvariantCulture, out int first)
                    & int.TryParse(FnsAvalonia.TextOf(digits), NumberStyles.None, CultureInfo.InvariantCulture, out int width);
                problem = naming.Count == 0 ? "Select some blocks first."
                    : NamingEngine.NormalizeToken(draft.Location + draft.System + draft.Function).Length == 0 ? "Fill in a location, system or function."
                    : !numbers || width < 1 || width > 6 ? "Start at must be a whole number, and Digits 1 to 6." : null;
                if (problem != null)
                    return;

                draft.Start = first;
                draft.Width = width;
                plans = naming.Plan();
                foreach (RenamePlan plan in plans.Take(100))
                    FnsAvalonia.Add(preview, FnsAvalonia.Row(BtUi.Text(plan.Original, 430, BtUi.Small, FnsTokens.TextSecondary), BtUi.Text("→  " + plan.Proposed, 430, BtUi.Small)));

                if (plans.Count > 100)
                    FnsAvalonia.Add(preview, BtUi.Note("…and " + (plans.Count - 100) + " more.", 430));
            }

            form.OnUpdate(Preview);
            foreach (object box in new[] { location, system, function, start, digits })
                FnsAvalonia.OnTextChanged(box, form.Update);

            FnsAvalonia.Add(body, BtScreens.Scroll(preview, 260));
            object applyNote = BtUi.Note("Numbered in alphabetical order of the current names. Works on grids you own, in single player or a game you host.", 700);
            FnsAvalonia.Add(body, FnsAvalonia.Row(form.Later("Apply names", report => naming.Apply(plans, report), () => problem, applyNote), applyNote));
            FnsReflect.Set(body, "Width", 940.0);
            FnsAvalonia.Add(screen.Body, body);
            form.Update();
        });
    }

    // ---- Shared ----

    /// <summary>Says which grid the window works on; returns the reason when there is none.</summary>
    private static string? Target(FnsScreen screen)
    {
        try
        {
            GridRef grid = BtGame.RequireTarget();
            FnsAvalonia.Add(screen.Body, BtUi.Text("In your crosshair: " + grid.Name + ", " + grid.BlockCount.ToString("N0", CultureInfo.InvariantCulture) + " blocks", 900));
            return null;
        }
        catch (InvalidOperationException)
        {
            FnsAvalonia.Add(screen.Body, BtUi.Text("No grid in your crosshair. Close this window, look at a ship or station, and open it again.", 1000, FnsTokens.BodySize, FnsTokens.Caution));
            return "Needs a grid in your crosshair.";
        }
    }

    private static string? NoPlanes()
    {
        try
        {
            foreach (int? plane in BtGame.RequireTarget().Planes())
                if (plane != null)
                    return null;
        }
        catch (InvalidOperationException error)
        {
            return error.Message;
        }

        return "Set a symmetry plane first (radial, Symmetry).";
    }

    private static string? NoSnapshot()
    {
        try
        {
            return File.Exists(InspectTools.SnapshotPath(BtGame.RequireTarget().Name.Trim())) ? null : "Take a snapshot of this grid first.";
        }
        catch (InvalidOperationException error)
        {
            return error.Message;
        }
    }

    private static string PaintOf(object block) => PaintMath.Session.Of(block) is { } paint ? BlockFilter.Hex(paint)
        : throw new InvalidOperationException("That block has no paint");

    /// <summary>The ship's paint colors, most used first.</summary>
    private static List<string> ShipColors(int max)
    {
        var all = new List<string>();
        foreach (GridRef grid in BtGame.RequireTarget().Ship())
            foreach (object block in grid.Blocks())
                if (PaintMath.Session.Of(block) is { } paint)
                    all.Add(BlockFilter.Hex(paint));

        return all.GroupBy(c => c).OrderByDescending(g => g.Count()).Take(max).Select(g => g.Key).ToList();
    }

    private static object Titled(object title, object note)
    {
        object stack = FnsAvalonia.Stack(title, note);
        FnsReflect.Set(stack, "Spacing", 2.0);
        return stack;
    }

    private static object Titled(string title, object note) => Titled(BtUi.Text(title, 400), note);

    private static object Labelled(string label, object control)
    {
        object stack = FnsAvalonia.Stack(FnsAvalonia.Text(label, BtUi.Small, FnsTokens.TextSecondary), control);
        FnsReflect.Set(stack, "Spacing", 4.0);
        return stack;
    }
}
