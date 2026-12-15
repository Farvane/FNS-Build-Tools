// FNS Build Tools (vanilla mod): the self-test steps for the Inspect, repaint, naming, fix-asymmetry and blocker tools
// (v1.1.0). Read-only checks run on any grid. The steps that change the world (fix, repaint, rename) run only on the
// spawned "FNS Mod Test Ship", read the result back from the game, and put everything back.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Adds the steps to the self-test.</summary>
internal sealed class BtSelfTestSteps
{
    private readonly BuildToolsApp _app;
    private readonly Func<GridRef> _grid;
    private CellBox? _sealedRoom;

    public BtSelfTestSteps(BuildToolsApp app, Func<GridRef> grid)
    {
        _app = app;
        _grid = grid;
    }

    /// <summary>Checks of one step: called until it returns a result ("FAIL ..." and "SKIP ..." as in BtSelfTest) or times out on null.</summary>
    public delegate void AddStep(string name, Action? begin, Func<string?> check, double timeoutSeconds);

    private bool IsTestShip => _grid().Entity.DebugName?.StartsWith("FNS Mod Test Ship", StringComparison.Ordinal) == true;

    public void AddTo(AddStep add)
    {
        add("catalog", null, () =>
        {
            (int prefabs, int definitions) = BlockCatalog.Session.Counts();
            var unknown = new HashSet<string>();
            foreach (object block in _grid().Blocks())
                if (BlockCatalog.Session.Definition(BlockInfo.NameOf(block)) == null || BlockCatalog.Session.Prefab(BlockInfo.NameOf(block)) == null)
                    unknown.Add(BlockInfo.NameOf(block));

            return prefabs < 100 || definitions < 100 ? "FAIL only " + prefabs + " prefabs, " + definitions + " definitions"
                : prefabs + " prefabs, " + definitions + " block definitions; not found by name: " + (unknown.Count == 0 ? "none" : string.Join(", ", unknown));
        }, 20);

        View(add, "weak-points", () => new WeakPointsOverlay(_grid()), frame => !IsTestShip || (frame.Issues > 0 && Contains(frame, "mount points checked")));
        View(add, "split", () =>
        {
            // The block that holds the most on, as the weak-point search finds it.
            var contacts = new BlockContacts(_grid());
            foreach (object block in _grid().Blocks())
                contacts.IndexOf(block);

            List<(int Block, int Holds)> weak = SplitAnalysis.WeakPoints(contacts.Blocks.Count, contacts.Neighbours);
            return new SplitOverlay(_grid(), contacts.Blocks[weak.Count > 0 ? weak[0].Block : 0], follow: false);
        }, frame => !IsTestShip || Contains(frame, "would drop"));
        View(add, "rooms", () => new RoomsOverlay(_grid()), frame => !IsTestShip || frame.Issues == null && Contains(frame, "enclosed room"));
        add("leak", null, () =>
        {
            if (!IsTestShip)
                return "SKIP needs the test ship";

            GridRef grid = _grid();
            GridSpans s = grid.Bounds();
            OpenGrid open = OpenGrid.Sample((s.X.Min, s.Y.Min, s.Z.Min), (s.X.Max, s.Y.Max, s.Z.Max), 1, grid.EmptyTest(), RoomsOverlay.MaxVolume)!;
            RoomsResult rooms = Spaces.Rooms(open, 64);
            if (rooms.Rooms.Count != 1)
                return "FAIL expected one sealed room, found " + rooms.Rooms.Count;

            CellBox b = rooms.Rooms[0].Bounds;
            _sealedRoom = b;
            var centre = new Vector3I((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2, (b.MinZ + b.MaxZ) / 2);
            OverlayFrame closed = Overlays.Evaluate(new LeakOverlay(grid, centre));
            OverlayFrame leaking = Overlays.Evaluate(new LeakOverlay(grid, centre + new Vector3I(40, 0, 0)));
            string text = "sealed room: " + closed.Summary + "; open room: " + leaking.Summary + " (" + leaking.Lines.Count + " path lines)";
            return closed.Issues == 0 && leaking.Issues == 1 && leaking.Lines.Count > 0 ? text : "FAIL " + text;
        }, 10);
        View(add, "access", () =>
        {
            CellBox b = _sealedRoom ?? throw new InvalidOperationException("needs the test ship's sealed room");
            return new AccessOverlay(_grid(), new Vector3I((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2, (b.MinZ + b.MaxZ) / 2));
        }, frame => frame.Issues > 0);
        View(add, "construction", () => new ConstructionOverlay(_grid()), _ => true);
        View(add, "exhaust", () => new ExhaustOverlay(_grid()), frame => !IsTestShip || !Contains(frame, "no thrusters"));
        View(add, "turrets", () => new TurretOverlay(_grid()), _ => true);
        View(add, "find-type", () => new FindOverlay(_grid(), FindMode.Type, "armor", new List<(byte R, byte G, byte B)>()), frame => !IsTestShip || !Contains(frame, "No matches"));
        View(add, "trace", () =>
        {
            foreach (ConveyorGrid scan in ConveyorScan.Scan(new List<GridRef> { _grid() }))
            {
                List<(int A, int B)> links = ConveyorAnalysis.Links(scan.Info, scan.Ports, scan.Verdicts, scan.Partners);
                if (links.Count > 1)
                    return new TraceOverlay(_grid(), scan.Blocks[links[0].A], scan.Blocks[links[links.Count - 1].B]);
            }

            throw new InvalidOperationException("no linked conveyors on this grid");
        }, frame => Contains(frame, "route of"));

        add("snapshot", null, () =>
        {
            string path = InspectTools.SnapshotPath(_grid().Name.Trim());
            if (File.Exists(path))
                return "SKIP a snapshot named " + _grid().Name + " exists; not replacing it";

            try
            {
                string taken = _app.Inspect.TakeSnapshot();
                string diff = _app.Inspect.ToggleSnapshotDiff();
                return diff.IndexOf("no changes", StringComparison.Ordinal) >= 0 ? taken + "; " + diff : "FAIL " + diff;
            }
            finally
            {
                _app.Overlays.Stop();
                File.Delete(path);
            }
        }, 10);

        add("stats", null, () =>
        {
            string stats = _app.Inspect.Stats(ship: true);
            return stats.IndexOf("Components:", StringComparison.Ordinal) < 0 ? "FAIL no components: " + stats : stats.Replace(Environment.NewLine, " | ").Replace("\n", " | ");
        }, 10);

        add("preflight", null, () =>
        {
            string verdict = _app.Inspect.Preflight();
            var failed = new List<string>();
            foreach (PreflightRow row in _app.Inspect.LastPreflight)
            {
                BtLog.Info("SELFTEST   " + row.Check + " [" + (row.Issues?.ToString() ?? "-") + "] " + row.Detail);
                if (row.Detail.StartsWith("check failed", StringComparison.Ordinal))
                    failed.Add(row.Check);
            }

            return failed.Count == 0 ? verdict : "FAIL " + string.Join(", ", failed);
        }, 30);

        AddFix(add);
        AddRepaint(add);
        AddNaming(add);

        add("blockers", null, () =>
        {
            object? placer = BtGame.Placer();
            if (placer == null)
                return "SKIP no block equipped";

            if (!BlockerTool.PlacerHasInput(Fns.ModUi.FnsUi.Session, placer))
                return "FAIL a click would be ignored: the placer does not seem to have the input";

            string toggled = _app.Blockers.Toggle();
            string found = _app.Blockers.CheckNow(placer);
            bool collisionOff = _app.Blockers.CollisionOff;
            if (_app.Blockers.IsOn)
                _app.Blockers.Toggle();

            if (collisionOff)
                return "FAIL the collision check failed (see the log)";

            return toggled.Substring(0, toggled.IndexOf(':')) + "; now: " + found;
        }, 5);

        add("inspect-screens", () =>
        {
            _app.InspectScreens!.OpenInspect();
            _app.InspectScreens.OpenEdit();
            _app.InspectScreens.OpenNaming();
        }, () => Fns.ModUi.FnsUi.Session.AnyOpen ? BtSelfTest.CloseAll("Inspect, Edit and Naming opened and closed") : "FAIL no screen open", 5);
    }

    /// <summary>Shows an overlay, checks its frame and that it drew or changed something when it says so, then restores.</summary>
    private void View(AddStep add, string name, Func<Overlay> create, Func<OverlayFrame, bool> expect)
    {
        string? shown = null;
        bool ok = false;
        add(name, () =>
        {
            try
            {
                Overlay overlay = create();
                ok = expect(Overlays.Evaluate(overlay));
                shown = _app.Overlays.Start(overlay);
            }
            catch (InvalidOperationException error)
            {
                shown = "SKIP " + error.Message;
            }
        }, () =>
        {
            if (shown == null || shown.StartsWith("SKIP ", StringComparison.Ordinal))
                return shown;

            if (!_app.Legend.Attached)
                return null; // the color key follows within a quarter second

            (int models, int sectors, int highlights) = _app.Overlays.Applied;
            string text = shown + " [" + models + " models, " + sectors + " sectors, " + highlights + " highlights, " + _app.Overlays.Drawings + " drawings]";
            _app.Overlays.Stop();
            (int leftModels, int leftSectors, int leftHighlights) = _app.Overlays.Applied;
            return leftModels + leftSectors + leftHighlights > 0 ? "FAIL not restored: " + text : ok ? text : "FAIL unexpected: " + text;
        }, 10);
    }

    private void AddFix(AddStep add)
    {
        int before = 0, planned = 0;
        string? report = null;
        add("fix-plan", () =>
        {
            SymmetryTools.Clear(SymmetryTools.All);
            SymmetryTools.ToCenterOfGrid(2);
        }, () =>
        {
            if (!IsTestShip)
                return "SKIP needs the test ship";

            int?[] planes = _grid().Planes();
            if (planes[2] == null || planes[0] != null)
                return null;

            before = _grid().BlockCount;
            string plan = _app.Fix.Plan();
            planned = (_app.Overlays.Current as FixPlanOverlay)?.Plan.Count ?? 0;
            return planned > 0 ? plan : "FAIL nothing planned: " + plan;
        }, 10);

        add("fix-apply", () => report = Start(_app.Fix.Apply, r => report = r), () =>
        {
            if (!IsTestShip)
                return "SKIP needs the test ship";

            if (report == null)
                return null;

            if (report.StartsWith("Placed", StringComparison.Ordinal) && report.IndexOf("WARNING", StringComparison.Ordinal) < 0)
                return _grid().BlockCount == before + planned ? report + " (client shows " + _grid().BlockCount + " blocks)" : null;

            return "FAIL " + report;
        }, 15);

        add("fix-rules", null, () => IsTestShip ? _app.Fix.CheckMirrors() : "SKIP needs the test ship", 10);

        add("fix-undo", () => report = Start(_app.Fix.Undo, r => report = r), () =>
        {
            if (!IsTestShip)
                return "SKIP needs the test ship";

            if (report == null)
                return null;

            return !report.StartsWith("Removed", StringComparison.Ordinal) ? "FAIL " + report
                : _grid().BlockCount == before ? report + " (back to " + before + " blocks)" : null;
        }, 15);
    }

    private void AddRepaint(AddStep add)
    {
        string? report = null;
        var original = new List<(object Block, object? Color)>();
        int Painted((byte R, byte G, byte B) want)
        {
            int n = 0;
            foreach ((object block, object? _) in original)
                if (PaintMath.Session.Of(block) is { } paint && BlockFilter.Near(paint, want))
                    n++;

            return n;
        }

        add("repaint", () =>
        {
            if (!IsTestShip)
                return;

            foreach (object block in _grid().Blocks())
                original.Add((block, Rf.Get(block, "Color")));

            _app.Overlays.Start(new FindOverlay(_grid(), FindMode.Type, "armor", new List<(byte R, byte G, byte B)>()));
            report = Start(r => _app.Inspect.RepaintFound("#3584C4", r), r => report = r);
        }, () => !IsTestShip ? "SKIP needs the test ship"
            : report == null ? null
            : !report.StartsWith("Repainted", StringComparison.Ordinal) ? "FAIL " + report
            : Painted((0x35, 0x84, 0xC4)) is int n && n > 0 ? report + " (" + n + " read back #3584C4)" : "FAIL paint not read back: " + report, 15);

        add("repaint-snap", () => report = IsTestShip ? Start(r => _app.Inspect.SnapToPalette("#E96512", r), r => report = r) : null,
            () => !IsTestShip ? "SKIP needs the test ship" : report == null ? null : report.IndexOf("no block left off", StringComparison.Ordinal) >= 0 ? report : "FAIL " + report, 15);

        add("repaint-undo", () => report = IsTestShip ? Start(_app.Inspect.UndoRepaint, r => report = r) : null, () =>
        {
            if (!IsTestShip)
                return "SKIP needs the test ship";

            if (report == null)
                return null;

            // Undo takes back the snap: the blocks the first repaint coloured are blue again.
            _app.Overlays.Stop();
            return !report.StartsWith("Put back", StringComparison.Ordinal) ? "FAIL " + report
                : Painted((0x35, 0x84, 0xC4)) > 0 ? report + " (first repaint's color is back)" : null;
        }, 15);
    }

    private void AddNaming(AddStep add)
    {
        string? report = null;
        object? block = null;
        string was = string.Empty, want = string.Empty;
        add("rename", () =>
        {
            if (!IsTestShip)
                return;

            var found = new List<(GridRef, object)>();
            foreach (object b in _grid().Blocks())
            {
                if (!BlockInfo.IsFunctional(b) || block != null)
                    continue;

                block = b;
                found.Add((_grid(), b));
            }

            _app.Naming.Clear();
            _app.Naming.Add(found);
            was = BlockInfo.CustomName(block);
            _app.Naming.Draft.Location = "test";
            _app.Naming.Draft.Function = "door";
            IReadOnlyList<RenamePlan> plan = _app.Naming.Plan();
            want = plan[0].Proposed;
            report = Start(r => _app.Naming.Apply(plan, r), r => report = r);
        }, () => !IsTestShip ? "SKIP needs the test ship"
            : report == null ? null
            : !report.StartsWith("Renamed 1 of 1", StringComparison.Ordinal) ? "FAIL " + report
            : BlockInfo.CustomName(block) == want ? report + ": \"" + was + "\" → \"" + want + "\" read back" : null, 15);
        add("rename-draft", () =>
        {
            _app.Naming.Draft.Location = string.Empty;
            _app.Naming.Draft.Function = string.Empty;
        }, () => _app.Naming.Count == 0 ? "selection cleared after renaming" : "FAIL selection kept", 3);
    }

    // Starts an action that reports later; a refusal thrown at the start is its report.
    private static string? Start(Action<Action<string>> start, Action<string> report)
    {
        try
        {
            start(report);
            return null;
        }
        catch (InvalidOperationException error)
        {
            return "refused at start: " + error.Message;
        }
    }

    private static bool Contains(OverlayFrame frame, string text) => frame.Summary.IndexOf(text, StringComparison.Ordinal) >= 0;
}
