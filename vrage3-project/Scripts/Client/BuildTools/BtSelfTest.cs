// FNS Build Tools (vanilla mod): in-game self-test for automated checks (settings.json "SelfTest": true; off by default and
// never shipped on). After a world loads it targets the nearest grid and exercises the tools once, logging
// "SELFTEST PASS|FAIL|SKIP <step>: <detail>" per step and "SELFTEST DONE pass=N fail=N skip=N". The grid's symmetry
// planes are put back afterwards; Home Grid and the views are returned. Frame-driven, one step at a time.
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Fns.ModUi;

namespace Farvane.BuildTools.Mod;

/// <summary>The self-test (UI thread).</summary>
internal sealed class BtSelfTest
{
    private readonly BuildToolsApp _app;
    private readonly List<Step> _steps = new List<Step>();
    private int _index = -1;
    private DateTime _stepStarted;
    private DateTime _startAt = DateTime.MaxValue;
    private int _pass, _fail, _skip;
    private bool _done;
    private GridRef? _grid;
    private int?[]? _originalPlanes;
    private string? _reported;
    private long _drawnBefore;

    public BtSelfTest(BuildToolsApp app)
    {
        _app = app;
        Build();
    }

    public void Tick(FnsUi ui)
    {
        if (_done || ui.GameSession == null)
            return;

        if (_startAt == DateTime.MaxValue)
        {
            _startAt = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            Log("SELFTEST START mod v" + BuildToolsApp.Version + " (" + _steps.Count + " steps)");
            return;
        }

        if (DateTime.UtcNow < _startAt)
            return;

        if (_index < 0)
            Next();

        if (_index >= _steps.Count)
        {
            Finish();
            return;
        }

        Step step = _steps[_index];
        try
        {
            if (!step.Started)
            {
                step.Started = true;
                _reported = null;
                step.Begin?.Invoke();
                _stepStarted = DateTime.UtcNow;
                return;
            }

            if (DateTime.UtcNow - _stepStarted < step.MinWait)
                return;

            string? result = step.Check();
            if (result == null)
            {
                if (DateTime.UtcNow - _stepStarted <= step.Timeout)
                    return;

                Record(step, "FAIL", "timed out" + (_reported != null ? " (last report: " + _reported + ")" : string.Empty));
            }
            else if (result.StartsWith("SKIP ", StringComparison.Ordinal))
            {
                Record(step, "SKIP", result.Substring(5));
            }
            else if (result.StartsWith("FAIL ", StringComparison.Ordinal))
            {
                Record(step, "FAIL", result.Substring(5));
            }
            else
            {
                Record(step, "PASS", result);
            }
        }
        catch (Exception error)
        {
            Record(step, "FAIL", error.GetType().Name + ": " + error.Message);
        }

        Next();
    }

    private void Build()
    {
        Add("target", null, () =>
        {
            // An automated run spawns a small dynamic ship named "FNS Mod Test Ship"; wait up to 45 s for it.
            foreach (GridRef g in BtGame.AllGrids())
            {
                if (g.Entity.DebugName != null && g.Entity.DebugName.StartsWith("FNS Mod Test Ship", StringComparison.Ordinal))
                {
                    _grid = g;
                    BtGame.TestTarget = g;
                    _originalPlanes = g.Planes();
                    return "test ship '" + g.Name + "', " + g.BlockCount + " blocks; placer " + (BtGame.Placer() != null ? "found" : "not found (no block equipped)");
                }
            }

            if (DateTime.UtcNow - _stepStarted < TimeSpan.FromSeconds(45))
                return null;

            GridRef? best = null;
            double bestDistance = double.MaxValue;
            Keen.VRage.Core.WorldTransform? camera = BtGame.Camera();
            foreach (GridRef g in BtGame.AllGrids())
            {
                if (g.BlockCount < 2)
                    continue;

                double d = camera is { } c ? (g.Transform.Position - c.Position).Length() : 0;
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = g;
                }
            }

            if (best == null)
                return "FAIL no grid with blocks in the world";

            _grid = best;
            BtGame.TestTarget = best;
            _originalPlanes = best.Planes();
            return "nearest grid '" + best.Name + "', " + best.BlockCount + " blocks, " + Math.Round(bestDistance) + " m; placer " + (BtGame.Placer() != null ? "found" : "not found");
        }, TimeSpan.FromSeconds(60));

        Add("info", null, () =>
        {
            string info = SymmetryTools.Info();
            string status = SymmetryTools.Status();
            return status.Contains("Current planes") ? info.Replace("\n", " | ") : "FAIL status: " + status;
        });

        Add("symmetry-cog", () => SymmetryTools.ToCenterOfGrid(SymmetryTools.All), () =>
        {
            GridSpans spans = _grid!.Bounds();
            int?[] planes = _grid.Planes();
            return planes[0] == spans.X.PlaneDistance && planes[1] == spans.Y.PlaneDistance && planes[2] == spans.Z.PlaneDistance
                ? "planes at CoG: " + planes[0] + "/" + planes[1] + "/" + planes[2]
                : null;
        }, TimeSpan.FromSeconds(5));

        int?[]? beforeNudge = null;
        Add("nudge", () =>
        {
            beforeNudge = _grid!.Planes();
            SymmetryTools.NudgeFacing(2);
        }, () =>
        {
            int?[] now = _grid!.Planes();
            int moved = 0;
            for (int a = 0; a < 3; a++)
                if (now[a] != beforeNudge![a])
                    moved += (now[a] ?? 0) - (beforeNudge[a] ?? 0);

            return moved == 2 || moved == -2 ? "one plane moved by one cell" : null;
        }, TimeSpan.FromSeconds(5));

        Add("presets", () =>
        {
            SymmetryTools.ToCenterOfGrid(SymmetryTools.All);
        }, () =>
        {
            if (_grid!.Planes()[0] == null)
                return null;

            _app.SavePlanePreset("FNS SelfTest");
            SymmetryTools.Clear(SymmetryTools.All);
            _app.ApplyPlanePreset("FNS SelfTest");
            _app.DeletePlanePreset("FNS SelfTest");
            return "saved, applied and deleted a plane preset";
        }, TimeSpan.FromSeconds(5));

        Add("clear-planes", () => SymmetryTools.Clear(SymmetryTools.All), () =>
        {
            int?[] p = _grid!.Planes();
            return p[0] == null && p[1] == null && p[2] == null ? "all planes cleared" : null;
        }, TimeSpan.FromSeconds(5));

        Add("measure", () =>
        {
            _drawnBefore = Ui3dDraw.Session.FramesDrawn;
            List<object> blocks = _grid!.Blocks();
            _app.Measure.MarkBox(_grid, BtGame.ToCellBox(BtGame.Aabb(blocks[0])));
            _reported = _app.Measure.MarkBox(_grid, BtGame.ToCellBox(BtGame.Aabb(blocks[blocks.Count - 1])));
        }, () =>
        {
            string midpoint = _app.Measure.MidpointToSymmetry();
            long drawn = Ui3dDraw.Session.FramesDrawn - _drawnBefore;
            return drawn > 0 ? _reported + "; " + midpoint + "; outlines drawn " + drawn + " frames" : "FAIL marks not drawn (" + Ui3dDraw.Session.Stats() + ")";
        }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));

        Add("clear-width", null, () =>
        {
            try
            {
                return _app.Measure.ClearWidthHere();
            }
            catch (InvalidOperationException error)
            {
                return "SKIP " + error.Message;
            }
        });

        Add("thrust", null, () =>
        {
            try
            {
                return ThrustTool.Report().Replace(Environment.NewLine, " | ");
            }
            catch (InvalidOperationException error)
            {
                return "refused as expected: " + error.Message;
            }
        });

        Add("section", () => _reported = _app.Inspect.ToggleSection(), () =>
        {
            (int models, int sectors, int _) = _app.Overlays.Applied;
            string summary = _reported + " [" + models + " models, " + sectors + " armour sectors changed]";
            _app.Inspect.Section(x => x.Flip());
            _app.Inspect.Section(x => x.ToggleSlab());
            _app.Inspect.Section(x => x.Move(1));
            _app.Overlays.Stop();
            (int afterModels, int afterSectors, int _) = _app.Overlays.Applied;
            return afterModels == 0 && afterSectors == 0 ? summary + "; flip/slab/move ok; restored" : "FAIL not restored";
        }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));

        Add("asymmetry", () =>
        {
            SymmetryTools.ToCenterOfGrid(SymmetryTools.All);
        }, () =>
        {
            if (_grid!.Planes()[0] == null)
                return null;

            string result = _app.Inspect.ToggleAsymmetry();
            _app.Overlays.Stop();
            return result;
        }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));

        Add("conveyor", () => _reported = _app.Inspect.ToggleConveyor(), () =>
        {
            (int models, int sectors, int highlights) = _app.Overlays.Applied;
            _app.Overlays.Stop();
            return _reported + " [" + models + " ghosted, " + sectors + " sectors, " + highlights + " highlights]";
        }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));

        new BtSelfTestSteps(_app, () => _grid ?? throw new InvalidOperationException("no target grid"))
            .AddTo((name, begin, check, timeout) => Add(name, begin, check, TimeSpan.FromSeconds(timeout), TimeSpan.FromMilliseconds(700)));

        AddLater("freeze", report => _app.Freeze.Toggle(report), TimeSpan.FromSeconds(8));
        AddLater("unfreeze-all", report =>
        {
            if (_app.Freeze.FrozenCount > 0)
                _app.Freeze.UnfreezeAll(report);
            else
                report("SKIP nothing frozen (the grid was static or the freeze was refused)");
        }, TimeSpan.FromSeconds(8));

        AddLater("home-grid", report => _app.Home.Home(useCenterOfMass: false, report), TimeSpan.FromSeconds(20));
        AddLater("return-grid", report =>
        {
            if (_app.Home.CanReturn)
                _app.Home.Return(report);
            else
                report("SKIP nothing to return");
        }, TimeSpan.FromSeconds(20));

        AddLater("view-front", report => _app.Home.View(0, report), TimeSpan.FromSeconds(20));
        AddLater("back-from-view", report =>
        {
            if (_app.Home.CanReturnFromView)
                _app.Home.ReturnFromView(report);
            else
                report("SKIP no view to return from");
        }, TimeSpan.FromSeconds(20));

        Add("lighting-link", null, () => StudioLink.Installed
            ? "Studio Lighting found: " + StudioLink.PresetNames.Count + " presets, " + (StudioLink.Enabled ? "on" : "off")
            : "SKIP FNS Studio Lighting is not running");

        Add("radial", () => _app.OpenRadial(FnsUi.Session), () =>
        {
            bool open = FnsUi.Session.AnyOpen;
            CloseAll();
            return open ? "radial opened and closed" : "FAIL radial did not open";
        }, TimeSpan.FromSeconds(3));

        Add("screens", () =>
        {
            _app.Screens!.OpenGridInfo();
            _app.Screens.OpenPlanePresets();
            _app.Screens.OpenSettings();
        }, () =>
        {
            bool open = FnsUi.Session.AnyOpen;
            CloseAll();
            return open ? "Grid info, Plane presets and Settings opened and closed" : "FAIL no screen open";
        }, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
    }

    private void Add(string name, Action? begin, Func<string?> check, TimeSpan? timeout = null, TimeSpan? minWait = null) =>
        _steps.Add(new Step(name, begin, check, timeout ?? TimeSpan.FromSeconds(3), minWait ?? TimeSpan.FromMilliseconds(300)));

    // A step whose outcome arrives through a report callback (server answers).
    private void AddLater(string name, Action<Action<string>> start, TimeSpan timeout) =>
        Add(name, () =>
        {
            try
            {
                start(message => _reported = message);
            }
            catch (InvalidOperationException error)
            {
                _reported = "refused at start: " + error.Message;
            }
        }, () =>
        {
            if (_reported == null)
                return null;

            if (_reported.StartsWith("SKIP ", StringComparison.Ordinal))
                return _reported;

            // A fault (status unavailable, an exception) fails; a rule refusal is a valid answer.
            if (_reported.IndexOf("unavailable (", StringComparison.Ordinal) >= 0 || _reported.IndexOf("Check the SE2 log", StringComparison.Ordinal) >= 0)
                return "FAIL " + _reported;

            bool refused = _reported.IndexOf("refused", StringComparison.OrdinalIgnoreCase) >= 0 || _reported.IndexOf("Could not", StringComparison.Ordinal) >= 0
                || _reported.IndexOf("rejected", StringComparison.Ordinal) >= 0 || _reported.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0;
            return (refused ? "answered with a refusal: " : string.Empty) + _reported;
        }, timeout, TimeSpan.FromMilliseconds(200));

    /// <summary>Closes every kit window and passes <paramref name="result"/> through.</summary>
    internal static string CloseAll(string result)
    {
        CloseAll();
        return result;
    }

    private static void CloseAll()
    {
        object? open = typeof(FnsUi).GetField("_open", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(FnsUi.Session);
        if (open is List<IFnsClosable> list)
            foreach (IFnsClosable c in new List<IFnsClosable>(list))
                c.Close();
    }

    private void Next()
    {
        _index++;
        _stepStarted = DateTime.UtcNow;
    }

    private void Record(Step step, string outcome, string detail)
    {
        if (outcome == "PASS")
            _pass++;
        else if (outcome == "FAIL")
            _fail++;
        else
            _skip++;

        Log("SELFTEST " + outcome + " " + step.Name + ": " + detail);
    }

    private void Finish()
    {
        _done = true;
        try
        {
            _app.Measure.ClearMarks();
            _app.Overlays.Stop();
            if (_grid != null && _originalPlanes != null && !_grid.Closing)
                SymmetryTools.ApplyPlanes(_originalPlanes);
        }
        catch (Exception error)
        {
            Log("SELFTEST cleanup failed: " + error.Message);
        }

        BtGame.TestTarget = null;
        Log("SELFTEST DONE pass=" + _pass + " fail=" + _fail + " skip=" + _skip + "; UI3D " + Ui3dDraw.Session.Stats());
    }

    private static void Log(string line) => BtLog.Info(line);

    private sealed class Step
    {
        public Step(string name, Action? begin, Func<string?> check, TimeSpan timeout, TimeSpan minWait)
        {
            Name = name;
            Begin = begin;
            Check = check;
            Timeout = timeout;
            MinWait = minWait;
        }

        public string Name { get; }

        public Action? Begin { get; }

        public Func<string?> Check { get; }

        public TimeSpan Timeout { get; }

        public TimeSpan MinWait { get; }

        public bool Started { get; set; }
    }
}
