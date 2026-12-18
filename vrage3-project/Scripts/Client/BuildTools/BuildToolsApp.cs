// FNS Build Tools (vanilla mod, needs -loadScripts): the kit app. Port of the plugin's ClientPlugin/Plugin.cs and its
// radial (RadialScreen.cs) onto the FNS mod UI kit. One hotkey (default Ctrl+Alt+F3, UI_STANDARDS registry) opens the FNS
// radial: Symmetry, Measure, Grid, Nudge, Inspect, Edit, View, Lighting (when FNS Studio Lighting runs) and Settings. Only the
// grid-changing tools touch the world, through the in-process server after the game's rules pass; overlays and outlines
// are local. When the Build Tools Pulsar plugin is loaded the mod stands down: both would answer the same chord.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Fns.ModUi;
using Keen.VRage.Core.Game.Systems;

namespace Farvane.BuildTools.Mod;

/// <summary>The mod's kit app.</summary>
public sealed class BuildToolsApp : IFnsModUiApp
{
    /// <summary>Mod version (tags mod-vX.Y.Z).</summary>
    public const string Version = "1.1.1";

    /// <summary>The SE2 build this release was checked on.</summary>
    public const string ValidatedBuild = "4.1.1.97";

    private const string PluginAssembly = "FNSBuildTools";

    private string _file = BtSettings.DefaultFile();
    private BtSettings _settings = new BtSettings();
    private string? _settingsError;
    private FnsChord? _hotkey;
    private bool _pluginLoaded;
    private Session? _session;
    private BtScreens? _screens;
    private BtInspectScreens? _inspectScreens;
    private BtSelfTest? _selfTest;

    /// <summary>Created by the kit.</summary>
    public BuildToolsApp()
    {
        Inspect = new InspectTools(Overlays);
        Fix = new FixTool(Overlays);
        Legend = new BtLegend(Overlays);
    }

    /// <inheritdoc/>
    public string Name => "Build Tools";

    /// <inheritdoc/>
    public string LogPrefix => "[FNS Build Tools] ";

    internal MeasureTool Measure { get; } = new MeasureTool();

    internal HomeTool Home { get; } = new HomeTool();

    internal FreezeTool Freeze { get; } = new FreezeTool();

    internal Overlays Overlays { get; } = new Overlays();

    internal InspectTools Inspect { get; }

    internal FixTool Fix { get; }

    internal BtLegend Legend { get; }

    internal NamingTool Naming { get; } = new NamingTool();

    internal BlockerTool Blockers { get; } = new BlockerTool();

    internal BtSettings Settings => _settings;

    internal string SettingsFile => _file;

    internal string? SettingsError => _settingsError;

    internal FnsChord? Hotkey => _hotkey;

    internal BtScreens? Screens => _screens;

    internal BtInspectScreens? InspectScreens => _inspectScreens;

    internal bool StandingDown => _pluginLoaded && !_settings.IgnorePlugin;

    /// <inheritdoc/>
    public void Start(FnsUi ui)
    {
        try
        {
            _settings = BtSettings.Load(_file);
        }
        catch (Exception error) when (error is FormatException || error is IOException || error is UnauthorizedAccessException)
        {
            _settingsError = "settings.json could not be read (" + error.Message + "); running on the defaults and not saving over it.";
            BtLog.Info(_settingsError);
        }

        BtLog.DebugEnabled = _settings.DebugLogging;
        Home.ClearanceCheck = _settings.HomeClearanceCheck;
        Overlays.Opacity = _settings.GhostOpacity;
        _pluginLoaded = IsPluginLoaded();
        _hotkey = ParseHotkey(_settings.Hotkey);
        _screens = new BtScreens(ui, this);
        _inspectScreens = new BtInspectScreens(ui, this);
        Naming.SetKey(ParseSelectKey(_settings.SelectKey));
        Inspect.LastPalette = _settings.LastPalette;
        Inspect.PaletteUsed = palette =>
        {
            if (_settingsError == null && !_settings.SelfTest)
                Commit(s => s.LastPalette = palette);
        };
        string build = BtGame.GameBuild;
        BtLog.Info("mod v" + Version + " loaded on SE2 " + build + (build == ValidatedBuild ? string.Empty : " (validated on " + ValidatedBuild + ")") +
                   "; hotkey " + (_hotkey?.Text ?? "off") + (StandingDown ? "; standing down (Build Tools Pulsar plugin loaded)" : string.Empty));
        if (StandingDown)
            ui.Toast("The Build Tools Pulsar plugin is loaded; the mod stays idle (both use the same hotkey).");

        if (_settings.SelfTest)
            _selfTest = new BtSelfTest(this);
    }

    /// <inheritdoc/>
    public void Tick(FnsUi ui)
    {
        Session? session = ui.GameSession;
        if (!ReferenceEquals(session, _session))
        {
            // A new world: nothing held from the last one is valid.
            _session = session;
            BtTasks.Session.Clear();
            Freeze.Reset();
            Measure.ClearMarks();
            Overlays.Stop();
            Legend.Remove();
            Inspect.Reset();
            Fix.Reset();
            Naming.Reset();
            Blockers.Reset();
            BlockCatalog.Session.Reset();
        }

        Ui3dDraw.Session.FromKitTick();
        if (StandingDown)
            return;

        BtTasks.Session.Tick();
        Measure.Tick();
        Overlays.Tick();
        Legend.Tick(ui);
        Naming.Tick(ui);
        Blockers.Tick(ui);
        _selfTest?.Tick(ui);
        if (_hotkey != null && _hotkey.Pressed(ui) && !ui.AnyOpen)
            OpenRadial(ui);
    }

    // ---- Settings ----

    internal void Commit(Action<BtSettings> change)
    {
        if (_settingsError != null)
            throw new InvalidOperationException(_settingsError);

        BtSettings next = _settings.Clone();
        change(next);
        next.Save(_file);
        _settings = next;
    }

    internal string SetHotkey(string text)
    {
        string chord = text.Trim();
        FnsChord? parsed = chord.Length == 0 ? null : FnsChord.Parse(chord);
        Commit(s => s.Hotkey = chord);
        _hotkey = parsed;
        return parsed == null ? "Hotkey off. Turn it back on here (Settings)." : "Hotkey saved: " + parsed.Text + ".";
    }

    internal string SetSelectKey(string text)
    {
        string key = text.Trim();
        FnsChord? parsed = key.Length == 0 ? null : FnsChord.Parse(key);
        Commit(s => s.SelectKey = key);
        Naming.SetKey(parsed);
        return parsed == null ? "Selection key off." : "Selection key saved: " + parsed.Text + ".";
    }

    internal string SetGhostOpacity(float opacity)
    {
        Overlays.Opacity = Math.Clamp(opacity, 0f, 1f);
        Commit(s => s.GhostOpacity = Overlays.Opacity);
        return "See-through blocks are now " + Math.Round(Overlays.Opacity * 100) + "% solid.";
    }

    internal string SetClearanceCheck(bool on)
    {
        Commit(s => s.HomeClearanceCheck = on);
        Home.ClearanceCheck = on;
        return "Home Grid clearance check " + (on ? "on" : "off") + ".";
    }

    internal string SetDebug(bool on)
    {
        Commit(s => s.DebugLogging = on);
        BtLog.DebugEnabled = on;
        return "Debug logging " + (on ? "on" : "off") + ".";
    }

    internal string SavePlanePreset(string name)
    {
        string key = BtSettings.NormalizeName(name);
        if (key.Length == 0)
            throw new InvalidOperationException("Type a name for the preset");

        int?[] planes = SymmetryTools.CurrentPlanes();
        if (planes[0] == null && planes[1] == null && planes[2] == null)
            throw new InvalidOperationException("The target grid has no symmetry planes to save");

        Commit(s => s.PlanePresets[key] = planes);
        return "Saved planes as \"" + key + "\"";
    }

    internal string ApplyPlanePreset(string name)
    {
        if (!_settings.PlanePresets.TryGetValue(name, out int?[]? planes))
            throw new InvalidOperationException("Preset " + name + " no longer exists");

        SymmetryTools.ApplyPlanes(planes);
        return "Applied planes \"" + name + "\" to the target grid";
    }

    internal string DeletePlanePreset(string name)
    {
        Commit(s => s.PlanePresets.Remove(name));
        return "Deleted \"" + name + "\"";
    }

    // ---- Radial ----

    internal void OpenRadial(FnsUi ui)
    {
        var sectors = new List<FnsRadialItem>
        {
            new FnsRadialItem("Symmetry") { Icon = Icons.Symmetry, Children = SymmetryRing },
            new FnsRadialItem("Measure") { Icon = Icons.Measure, Children = MeasureRing },
            new FnsRadialItem("Grid") { Icon = Icons.Grid, Children = GridRing },
            new FnsRadialItem("Nudge") { Icon = Icons.Nudge, Children = NudgeRing },
            new FnsRadialItem("Inspect") { Icon = Icons.Inspect, Children = InspectRing },
            new FnsRadialItem("Edit") { Icon = Icons.Edit, Children = EditRing },
            new FnsRadialItem("View") { Icon = Icons.View, Children = ViewRing },
        };
        if (StudioLink.Installed)
            sectors.Add(new FnsRadialItem("Lighting") { Icon = Icons.Lighting, Children = LightingRing });

        sectors.Add(new FnsRadialItem("Settings") { Icon = Icons.Settings, Run = () => _screens!.OpenSettings() });
        FnsRadial.Open(ui, sectors);
    }

    private IReadOnlyList<FnsRadialItem> SymmetryRing() => new[]
    {
        Sync("All axes → grid center", () => SymmetryTools.ToCenterOfGrid(SymmetryTools.All)),
        Sync("X → grid center", () => SymmetryTools.ToCenterOfGrid(0)),
        Sync("Y → grid center", () => SymmetryTools.ToCenterOfGrid(1)),
        Sync("Z → grid center", () => SymmetryTools.ToCenterOfGrid(2)),
        Sync("All axes → room center", () => SymmetryTools.ToCenterOfRoom(corridor: false)),
        Sync("Corridor → room center", () => SymmetryTools.ToCenterOfRoom(corridor: true)),
        Sync("Clear planes", () => SymmetryTools.Clear(SymmetryTools.All)),
        new FnsRadialItem("Plane presets…") { Run = () => _screens!.OpenPlanePresets() },
    };

    private IReadOnlyList<FnsRadialItem> MeasureRing() => new[]
    {
        Sync("Mark A / B", Measure.MarkAimed),
        Sync("Midpoint → symmetry", Measure.MidpointToSymmetry),
        Sync("Clear width here", Measure.ClearWidthHere),
        Sync("Centerline readout", Measure.ToggleReadout, () => Measure.ReadoutOn),
        Sync("Clear marks", Measure.ClearMarks),
        Sync("Blocker marks", Blockers.Toggle, () => Blockers.IsOn),
    };

    private IReadOnlyList<FnsRadialItem> GridRing() => new[]
    {
        new FnsRadialItem("Grid info") { Run = () => _screens!.OpenGridInfo() },
        Later("Home: by grid center", report => Home.Home(useCenterOfMass: false, report)),
        Later("Home: by center of mass", report => Home.Home(useCenterOfMass: true, report)),
        Later("Return grid", Home.Return, null, () => Home.CanReturn ? null : "Nothing to return: Home a grid first"),
        Later("Freeze / release", Freeze.Toggle, () => Freeze.FrozenCount > 0 ? true : (bool?)null),
        Later("Release all frozen", Freeze.UnfreezeAll, null, () => Freeze.FrozenCount > 0 ? null : "No grids are frozen"),
    };

    private IReadOnlyList<FnsRadialItem> NudgeRing() => new[]
    {
        Sync("Facing −1 cell", () => SymmetryTools.NudgeFacing(-2)),
        Sync("Facing −½", () => SymmetryTools.NudgeFacing(-1)),
        Sync("Facing +½", () => SymmetryTools.NudgeFacing(1)),
        Sync("Facing +1 cell", () => SymmetryTools.NudgeFacing(2)),
    };

    private IReadOnlyList<FnsRadialItem> InspectRing() => new[]
    {
        new FnsRadialItem("Inspect window…") { Run = () => _inspectScreens!.OpenInspect() },
        new FnsRadialItem("Preflight check") { Run = () => _inspectScreens!.OpenInspect(preflight: true) },
        View<ConveyorOverlay>("Conveyor view", Inspect.ToggleConveyor),
        new FnsRadialItem("Section view") { Children = SectionRing, IsOn = () => Overlays.Is<SectionOverlay>() },
        View<SplitOverlay>("Split preview", Inspect.ToggleSplit),
        View<LeakOverlay>("Leak finder", Inspect.ToggleLeak),
        View<AsymmetryOverlay>("Asymmetry finder", Inspect.ToggleAsymmetry),
        View<TraceOverlay>("Conveyor trace", Inspect.MarkTrace),
        Sync("View off", Overlays.Stop, null, () => Overlays.Current == null ? "No view is on" : null),
    };

    private IReadOnlyList<FnsRadialItem> SectionRing()
    {
        Func<string?> off = () => Overlays.Is<SectionOverlay>() ? null : "Turn the section view on first";
        FnsRadialItem Change(string label, Action<SectionOverlay> change) => Sync(label, () => Inspect.Section(change), null, off);
        return new[]
        {
            View<SectionOverlay>("On / off", Inspect.ToggleSection),
            Change("Cut 1 m further", s => s.Move(4)),
            Change("Cut 1 cell further", s => s.Move(1)),
            Change("Cut 1 cell closer", s => s.Move(-1)),
            Change("Cut 1 m closer", s => s.Move(-4)),
            Change("Cut where I face", s => s.Reaim()),
            Change("Show other side", s => s.Flip()),
            Change("One deck only", s => s.ToggleSlab()),
        };
    }

    private IReadOnlyList<FnsRadialItem> EditRing() => new[]
    {
        new FnsRadialItem("Edit window…") { Run = () => _inspectScreens!.OpenEdit() },
        View<FixPlanOverlay>("Fix asymmetry: plan", Fix.Plan),
        Later("Fix asymmetry: place", Fix.Apply, null, () => Fix.HasPlan ? null : "Show the plan first and check the outlines"),
        new FnsRadialItem("Naming window…") { Run = () => _inspectScreens!.OpenNaming() },
        Sync("Select aimed block", Naming.ToggleAimed),
        Sync("Selection mode", Naming.ToggleSelecting, () => Naming.Selecting),
        Sync("Clear selection", Naming.Clear, null, () => Naming.Count == 0 ? "Nothing is selected" : null),
    };

    /// <summary>A radial toggle for a view.</summary>
    private FnsRadialItem View<T>(string label, Func<string> toggle) where T : Overlay =>
        new FnsRadialItem(label) { IsOn = () => Overlays.Is<T>(), Run = () => ShowView(toggle) };

    /// <summary>
    /// Starts (or stops) a view. The color key on the HUD shows what it found, so a toast is only for a view that did not
    /// start, or when the key cannot be shown.
    /// </summary>
    internal void ShowView(Func<string> toggle) => Toast(() =>
    {
        string text = toggle();
        if (Overlays.Current == null)
            return text;

        Overlay started = Overlays.Current;
        BtTasks.Session.Every(TimeSpan.FromMilliseconds(600), () =>
        {
            if (!Legend.Attached && ReferenceEquals(Overlays.Current, started))
                FnsUi.Session.Toast(text);

            return true;
        });
        return string.Empty;
    });

    private IReadOnlyList<FnsRadialItem> ViewRing()
    {
        var items = new List<FnsRadialItem>();
        for (int side = 0; side < HomeTool.ViewNames.Length; side++)
        {
            int captured = side;
            items.Add(Later(HomeTool.ViewNames[side], report => Home.View(captured, report)));
        }

        items.Add(Later("Back from view", Home.ReturnFromView, null, () => Home.CanReturnFromView ? null : "No view to return from"));
        return items;
    }

    private IReadOnlyList<FnsRadialItem> LightingRing()
    {
        var items = new List<FnsRadialItem> { Sync("Studio lighting on/off", StudioLink.Toggle, () => StudioLink.Enabled) };
        if (StudioLink.CompareAvailable)
            items.Add(Sync("A/B compare", StudioLink.ToggleCompare));

        foreach (string name in StudioLink.PresetNames)
        {
            if (items.Count >= 9)
                break;

            string preset = name;
            items.Add(Sync(preset, () => StudioLink.ApplyPreset(preset), () => StudioLink.Enabled && StudioLink.ActivePreset == preset));
        }

        while (items.Count < 3)
            items.Add(new FnsRadialItem("—") { Disabled = () => "No more presets" });

        return items;
    }

    /// <summary>A radial item whose action returns its result text at once (shown as a toast).</summary>
    private static FnsRadialItem Sync(string label, Func<string> action, Func<bool>? isOn = null, Func<string?>? disabled = null) =>
        new FnsRadialItem(label)
        {
            IsOn = isOn == null ? null : () => isOn(),
            Disabled = disabled,
            Run = () => Toast(action),
        };

    /// <summary>A radial item whose outcome arrives later (server answer), shown as a toast then.</summary>
    private static FnsRadialItem Later(string label, Action<Action<string>> start, Func<bool?>? isOn = null, Func<string?>? disabled = null) =>
        new FnsRadialItem(label)
        {
            IsOn = isOn,
            Disabled = disabled,
            Run = () =>
            {
                try
                {
                    start(message => FnsUi.Session.Toast(message));
                }
                catch (Exception error)
                {
                    Report(error);
                }
            },
        };

    internal static void Toast(Func<string> action)
    {
        try
        {
            string text = action();
            if (text.Length > 0)
                FnsUi.Session.Toast(text);
        }
        catch (Exception error)
        {
            Report(error);
        }
    }

    private static void Report(Exception error)
    {
        if (!(error is InvalidOperationException || error is ArgumentException))
            BtLog.Info("Action failed: " + error);

        FnsUi.Session.Toast(BtLog.Describe(error));
    }

    private static FnsChord? ParseHotkey(string text)
    {
        try
        {
            return FnsChord.Parse(text);
        }
        catch (FormatException error)
        {
            BtLog.Info("Hotkey '" + text + "' in settings.json is not valid (" + error.Message + "); using " + BtSettings.DefaultHotkey);
            return FnsChord.Parse(BtSettings.DefaultHotkey);
        }
    }

    private static FnsChord? ParseSelectKey(string text)
    {
        try
        {
            return FnsChord.Parse(text);
        }
        catch (FormatException error)
        {
            BtLog.Info("SelectKey '" + text + "' in settings.json is not valid (" + error.Message + "); the key is off");
            return null;
        }
    }

    private static bool IsPluginLoaded()
    {
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (assembly.GetName().Name == PluginAssembly)
                return true;

        return false;
    }

    /// <summary>The plugin radial's icons (RadialScreen.Icons), plus Settings.</summary>
    internal static class Icons
    {
        public const string Symmetry = "M12 2 V5 M12 8 V11 M12 14 V17 M12 20 V22 M9 6 L3 12 L9 18 Z M15 6 L21 12 L15 18 Z";
        public const string Measure = "M2 16 L16 2 L22 8 L8 22 Z M6 12 L8 14 M9 9 L12 12 M12 6 L14 8 M15 3 L17 5";
        public const string Grid = "M12 2 L21 7 L21 17 L12 22 L3 17 L3 7 Z M3 7 L12 12 L21 7 M12 12 L12 22";
        public const string Nudge = "M12 2 V22 M2 12 H22 M9 5 L12 2 L15 5 M9 19 L12 22 L15 19 M5 9 L2 12 L5 15 M19 9 L22 12 L19 15";
        public const string Inspect = "M3 10 A7 7 0 1 0 17 10 A7 7 0 1 0 3 10 M15.5 15.5 L21 21";
public const string Edit = "M4 20 L5 15 L16 4 L20 8 L9 19 Z M13 7 L17 11";
        public const string View = "M2 12 C5 6 19 6 22 12 C19 18 5 18 2 12 Z M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12";
        public const string Lighting = "M9 18 H15 M10 21 H14 M12 3 C8 3 6 6 6 9 C6 12 9 13 9 16 H15 C15 13 18 12 18 9 C18 6 16 3 12 3 Z";
        public const string Settings = "M4 6 H20 M4 12 H20 M4 18 H20 M8 4 V8 M16 10 V14 M10 16 V20";
    }
}
