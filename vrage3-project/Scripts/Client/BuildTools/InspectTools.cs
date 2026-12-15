// FNS Build Tools (vanilla mod): the Inspect commands. Port of the plugin's InspectTools partial class (InspectTools.cs,
// PreflightTools.cs, StatsTools.cs, PowerTools.cs and the command halves of the overlay files): find, trace, snapshot,
// repaint, stats, resource budget and the preflight check.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>One line of the preflight check. Issues: problems found, 0 = fine, null = informational or not checked.</summary>
internal sealed class PreflightRow
{
    public PreflightRow(string check, int? issues, string detail, Func<string>? show)
    {
        Check = check;
        Issues = issues;
        Detail = detail;
        Show = show;
    }

    public string Check { get; }

    public int? Issues { get; }

    public string Detail { get; }

    /// <summary>Starts the matching overlay; null when there is nothing to show.</summary>
    public Func<string>? Show { get; }
}

/// <summary>Inspect commands (UI thread).</summary>
internal sealed class InspectTools
{
    private const long MaxPreflightVolume = 4_000_000;
    private const int MaxRepaint = 5000;

    private readonly Overlays _overlays;
    private object? _traceA;
    private GridRef? _traceGrid;
    private List<(Entity Server, ColorHSV? Color)>? _lastRepaint;

    public InspectTools(Overlays overlays) => _overlays = overlays;

    /// <summary>The palette of the last off-palette find (a preset name or #RRGGBB list), for preflight and snap.</summary>
    public string LastPalette { get; set; } = string.Empty;

    /// <summary>Saves the last palette in the settings.</summary>
    public Action<string>? PaletteUsed { get; set; }

    public List<PreflightRow> LastPreflight { get; private set; } = new List<PreflightRow>();

    public bool CanUndoRepaint => _lastRepaint != null;

    /// <summary>A new world: nothing held from the last one is valid.</summary>
    public void Reset()
    {
        _traceA = null;
        _traceGrid = null;
        _lastRepaint = null;
        LastPreflight = new List<PreflightRow>();
    }

    // ---- Overlays ----

    public string ToggleConveyor() => _overlays.Toggle(() => new ConveyorOverlay(BtGame.RequireTarget()));

    public string ToggleSection() => _overlays.Toggle(() => new SectionOverlay(BtGame.RequireTarget()));

    public string ToggleAsymmetry() => _overlays.Toggle(() => new AsymmetryOverlay(BtGame.RequireTarget()));

    public string ToggleWeakPoints() => _overlays.Toggle(() => new WeakPointsOverlay(BtGame.RequireTarget()));

    public string ToggleConstruction() => _overlays.Toggle(() => new ConstructionOverlay(BtGame.RequireTarget()));

    public string ToggleExhaust() => _overlays.Toggle(() => new ExhaustOverlay(BtGame.RequireTarget()));

    public string ToggleTurrets() => _overlays.Toggle(() => new TurretOverlay(BtGame.RequireTarget()));

    public string ToggleRooms() => _overlays.Toggle(() => new RoomsOverlay(BtGame.RequireTarget()));

    public string ToggleLeak() => _overlays.Toggle(() => FromHere((grid, cell) => new LeakOverlay(grid, cell)));

    public string ToggleAccess() => _overlays.Toggle(() => FromHere((grid, cell) => new AccessOverlay(grid, cell)));

    /// <summary>Live split preview: follows your aim.</summary>
    public string ToggleSplit() => _overlays.Toggle(() =>
    {
        (GridRef grid, object block) = BtGame.AimedBlock();
        return new SplitOverlay(grid, block, follow: true);
    });

    /// <summary>Changes the running section view.</summary>
    public string Section(Action<SectionOverlay> change)
    {
        if (_overlays.Current is not SectionOverlay section)
            throw new InvalidOperationException("Section view is off. Turn it on first");

        change(section);
        return _overlays.Refresh();
    }

    /// <summary>First call marks A, the second marks B and traces; a third starts over with a new A.</summary>
    public string MarkTrace()
    {
        (GridRef grid, object block) = BtGame.AimedBlock();
        if (_traceA is not { } a || _traceGrid is not { Closing: false } from || _overlays.Current is TraceOverlay)
        {
            if (_overlays.Current is TraceOverlay)
                _overlays.Stop();

            _traceA = block;
            _traceGrid = grid;
            return "Trace starts at " + BlockInfo.TypeName(block) + ". Aim at the other end and pick Conveyor trace again";
        }

        if (ReferenceEquals(a, block))
            throw new InvalidOperationException("A and B are the same block; aim at another block for B");

        _traceA = null;
        return _overlays.Start(new TraceOverlay(from, a, block));
    }

    private static T FromHere<T>(Func<GridRef, Vector3I, T> create)
    {
        GridRef grid = BtGame.RequireTarget();
        return create(grid, BtGame.PlayerCell(grid));
    }

    // ---- Find ----

    public string Find(FindMode mode, string query) => Find(BtGame.RequireTarget(), mode, query);

    private string Find(GridRef grid, FindMode mode, string query)
    {
        query = query.Trim();
        if (query.Length == 0)
            throw new InvalidOperationException(mode == FindMode.Colour ? "Type a color, for example #3584C4"
                : mode == FindMode.OffPalette ? "Type a Paint Gun Color Picker preset name, or colors like #3584C4 #E96512" : "Type what to look for");

        var palette = new List<(byte R, byte G, byte B)>();
        if (mode == FindMode.Colour)
        {
            palette.Add(BlockFilter.TryParseHex(query, out (byte R, byte G, byte B) c) ? c : throw new InvalidOperationException("That is not a color. Type it like #3584C4"));
        }
        else if (mode == FindMode.OffPalette)
        {
            palette = ResolvePalette(query);
            UsePalette(query);
        }

        return _overlays.Start(new FindOverlay(grid, mode, query, palette));
    }

    private void UsePalette(string query)
    {
        if (query == LastPalette)
            return;

        LastPalette = query;
        PaletteUsed?.Invoke(query);
    }

    /// <summary>A list of #RRGGBB colours, or else the colours of the Paint Color Picker preset of that name.</summary>
    private static List<(byte R, byte G, byte B)> ResolvePalette(string query)
    {
        List<(byte R, byte G, byte B)> typed = BlockFilter.ParseHexList(query);
        if (typed.Count > 0)
            return typed;

        // FNS Paint Gun Color Picker (the vanilla mod) keeps its presets here: "Presets": name → ["#RRGGBB", ...].
        string file = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(BtSettings.DefaultFile()))!, "PaintGunColorPicker", "settings.json");
        if (!File.Exists(file))
            throw new InvalidOperationException("No FNS Paint Gun Color Picker presets found; type the palette as colors instead, like #3584C4 #E96512");

        if (MiniJson.Parse(File.ReadAllText(file)) is not Dictionary<string, object?> root || MiniJson.Member(root, "Presets") is not Dictionary<string, object?> presets)
            throw new InvalidOperationException("No Paint Color Picker presets saved");

        if (MiniJson.Member(presets, query.Trim()) is not List<object?> values)
            throw new InvalidOperationException("No Paint Color Picker preset named " + query + ". Saved: " + string.Join(", ", presets.Keys));

        var colors = new List<(byte R, byte G, byte B)>();
        foreach (object? value in values)
            if (value is string hex && BlockFilter.TryParseHex(hex, out (byte R, byte G, byte B) c))
                colors.Add(c);

        return colors.Count > 0 ? colors : throw new InvalidOperationException("Preset " + query + " has no colors");
    }

    // ---- Repaint (in-process server; your own grids, painting allowed) ----

    /// <summary>Repaints every block Find blocks matched.</summary>
    public void RepaintFound(string hex, Action<string> report)
    {
        if (_overlays.Current is not FindOverlay find)
            throw new InvalidOperationException("Find the blocks to repaint first");

        if (!BlockFilter.TryParseHex(hex, out (byte R, byte G, byte B) rgb))
            throw new InvalidOperationException("Choose the new color first: type it like #3584C4, or pick one below");

        ColorHSV color = PaintMath.Session.ToHsv(rgb);
        var paints = new List<(object, ColorHSV)>();
        foreach ((GridRef _, object block) in find.Matched)
            paints.Add((block, color));

        Repaint(paints, n => "Repainted " + BtUi.Blocks(n) + " " + BlockFilter.Hex(rgb), null, report);
    }

    /// <summary>Snaps every off-palette block of the looked-at ship to its nearest palette colour (empty: the last off-palette find's).</summary>
    public void SnapToPalette(string query, Action<string> report)
    {
        query = query.Trim().Length == 0 ? LastPalette : query.Trim();
        if (query.Length == 0)
            throw new InvalidOperationException("Type a Paint Gun Color Picker preset name, or colors like #3584C4 #E96512");

        GridRef root = BtGame.RequireTarget();
        List<(byte R, byte G, byte B)> palette = ResolvePalette(query);
        List<(object Block, (byte R, byte G, byte B) Paint)> off = OffPalette(root, palette);
        if (off.Count == 0)
            throw new InvalidOperationException("Every painted block is already on the palette");

        UsePalette(query);
        var paints = new List<(object, ColorHSV)>();
        foreach ((object block, (byte R, byte G, byte B) paint) in off)
            paints.Add((block, PaintMath.Session.ToHsv(BlockFilter.Nearest(paint, palette))));

        Repaint(paints, n => "Matched " + BtUi.Blocks(n) + " to the palette", () =>
        {
            int still = root.Closing ? 0 : OffPalette(root, palette).Count;
            return still == 0 ? "; check: no block left off the palette" : "; check: " + still + " still off the palette";
        }, report);
    }

    /// <summary>Puts back the paint the last repaint changed.</summary>
    public void UndoRepaint(Action<string> report)
    {
        if (_lastRepaint is not { } last)
            throw new InvalidOperationException("No repaint to undo");

        (object replication, _) = ServerGate.ClientReplication("Undo repaint");
        var job = new PaintJob(last);
        ServerJob.Post(replication, job, "Undo repaint", () =>
        {
            _lastRepaint = null;
            return "Put back the paint of " + BtUi.Blocks(job.Changed);
        }, report);
    }

    private static List<(object Block, (byte R, byte G, byte B) Paint)> OffPalette(GridRef root, List<(byte R, byte G, byte B)> palette)
    {
        var off = new List<(object, (byte, byte, byte))>();
        foreach (GridRef grid in root.Ship())
            foreach (object block in grid.Blocks())
                if (PaintMath.Session.Of(block) is { } paint && !BlockFilter.NearAny(paint, palette))
                    off.Add((block, paint));

        return off;
    }

    private void Repaint(List<(object Block, ColorHSV Color)> paints, Func<int, string> done, Func<string>? check, Action<string> report)
    {
        if (paints.Count == 0)
            throw new InvalidOperationException("Nothing to repaint");

        if (paints.Count > MaxRepaint)
            throw new InvalidOperationException(paints.Count + " blocks is more than one repaint changes (" + MaxRepaint + ")");

        (object replication, object replay) = ServerGate.ClientReplication("Repaint");
        var changes = new List<(Entity, ColorHSV?)>();
        var undo = new List<(Entity, ColorHSV?)>();
        foreach ((object block, ColorHSV color) in paints)
        {
            Entity server = ServerGate.ServerEntityOf(replay, BlockInfo.EntityOf(block));
            changes.Add((server, color));
            undo.Add((server, Rf.Get(block, "Color") is ColorHSV before ? before : null));
        }

        var job = new PaintJob(changes);
        ServerJob.Post(replication, job, "Repaint", () => done(job.Changed) + ". Undo repaint is available", message =>
        {
            if (job.Changed == 0)
            {
                report(message);
                return;
            }

            _lastRepaint = undo;

            // The client sees the new paint once it replicates: wait a moment before refreshing and checking.
            DateTime at = DateTime.UtcNow + TimeSpan.FromSeconds(1.5);
            BtTasks.Session.Every(TimeSpan.FromMilliseconds(100), () =>
            {
                if (DateTime.UtcNow < at)
                    return false;

                try
                {
                    if (_overlays.Current is FindOverlay)
                        _overlays.Refresh();

                    message += check?.Invoke();
                }
                catch (Exception error)
                {
                    message += "; check failed (" + error.GetType().Name + ")";
                }

                report(message);
                return true;
            });
        });
    }

    // ---- Snapshot ----

    /// <summary>Saves the looked-at grid's blocks under its name (replacing an older snapshot of that name).</summary>
    public string TakeSnapshot()
    {
        GridRef grid = BtGame.RequireTarget();
        string name = grid.Name.Trim();
        var blocks = new List<SnapBlock>();
        foreach (object block in grid.Blocks())
            blocks.Add(SnapshotOverlay.Snap(block));

        string path = SnapshotPath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bool replaced = File.Exists(path);
        File.WriteAllText(path, SnapshotDiff.Serialize(new SnapshotFile(1, name, DateTime.UtcNow, blocks)));
        int others = 0;
        foreach (GridRef other in BtGame.AllGrids())
            if (!other.Equals(grid) && other.Name.Trim() == name)
                others++;

        return "Snapshot of \"" + name + "\" saved (" + blocks.Count + " blocks)" + (replaced ? ", replacing the older one" : string.Empty) +
            (others > 0 ? ". Warning: " + others + (others == 1 ? " other grid nearby shares this name" : " other grids nearby share this name") + "; rename the grid to keep snapshots apart" : string.Empty);
    }

    public string ToggleSnapshotDiff() => _overlays.Toggle(() =>
    {
        GridRef grid = BtGame.RequireTarget();
        string name = grid.Name.Trim(), path = SnapshotPath(name);
        if (!File.Exists(path))
            throw new InvalidOperationException("No snapshot of \"" + name + "\" yet. Take one first");

        return new SnapshotOverlay(grid, SnapshotDiff.Deserialize(File.ReadAllText(path))
            ?? throw new InvalidOperationException("The snapshot of \"" + name + "\" could not be read"));
    });

    internal static string SnapshotPath(string grid) =>
        Path.Combine(Path.GetDirectoryName(BtSettings.DefaultFile())!, "snapshots", SnapshotDiff.FileName(grid));

    // ---- Stats and resource budget ----

    /// <summary>Stats of the looked-at grid alone, or of its whole ship group.</summary>
    public string Stats(bool ship)
    {
        GridRef root = BtGame.RequireTarget();
        List<GridRef> grids = ship ? root.Ship() : new List<GridRef> { root };
        var types = new List<(string, double)>();
        var components = new List<(string, double)>();
        long pcu = 0;
        double definitionMass = 0, physicsMass = 0;
        bool allPhysics = true;
        int blocks = 0;
        foreach (GridRef grid in grids)
        {
            if (grid.Mass() is { } mass)
                physicsMass += mass.Mass;
            else
                allPhysics = false;

            foreach (object block in grid.Blocks())
            {
                object definition = BlockInfo.DefinitionOf(block);
                blocks++;
                types.Add((BlockInfo.TypeName(block), 1));
                pcu += (long)Rf.Num(Rf.Get(definition, "PCU"));
                definitionMass += Rf.Num(Rf.Get(definition, "Mass"));
                components.AddRange(ConstructionOverlay.Items(definition));
            }
        }

        GridSpans spans = root.Bounds();
        var data = new GridStatsData(root.Name, grids.Count, blocks, pcu, allPhysics ? physicsMass : definitionMass,
            (spans.X.Meters, spans.Y.Meters, spans.Z.Meters), GridStats.Totals(types).Select(t => (t.Key, (int)t.Amount)).ToList(), GridStats.Totals(components));
        return GridStats.Format(data) + Environment.NewLine + Power(grids, out _, out bool serverRead) +
            (serverRead ? string.Empty : Environment.NewLine + "  (joined game: generators and solar are server-side and not counted)");
    }

    private static string Power(List<GridRef> grids, out int shortfalls, out bool serverRead)
    {
        List<PowerBudget.Pool> pools = PowerBudget.Pools(PowerLines(grids, out serverRead));
        shortfalls = PowerBudget.Shortfalls(pools);
        return PowerBudget.Format(pools);
    }

    /// <summary>
    /// Every block's rated supply and draw per resource, from its component definitions (client entity plus the in-process
    /// server entity, where generators and solar live).
    /// </summary>
    private static List<PowerLine> PowerLines(List<GridRef> grids, out bool serverRead)
    {
        var lines = new List<PowerLine>();
        Func<Entity, Entity?>? twins = ServerGate.ServerTwins("The resource budget");
        serverRead = twins != null;
        foreach (GridRef grid in grids)
        {
            foreach (object block in grid.Blocks())
            {
                if (!BlockInfo.IsFunctional(block))
                    continue; // structure and armour neither make nor use resources

                string name = BlockInfo.TypeName(block);
                Entity entity = BlockInfo.EntityOf(block);
                List<object> definitions = BlockInfo.Definitions(entity, twins?.Invoke(entity));
                object? consumed = Rf.TryGetValue(BlockInfo.Find(definitions, "PowerableBlockDefinition"), "ConsumedResource");
                object? consumedType = Rf.TryGetValue(consumed, "Type");
                bool thrusts = false;
                foreach (object d in definitions)
                {
                    if (Rf.IsKind(d, "ThrusterDefinition"))
                    {
                        thrusts = true;
                        if (Rf.TryGetValue(d, "ResourcesRequiredToThrust") is { } need)
                            lines.Add(new PowerLine(Resource(consumedType), PowerRole.Thrust, name, Rf.Num(need)));
                    }
                    else if (Rf.IsKind(d, "ItemToResourceConverterDefinition"))
                    {
                        Converter(d, name, lines);
                    }
                    else if (Rf.IsKind(d, "SolarGeneratorDefinition"))
                    {
                        lines.Add(new PowerLine(Resource(Rf.TryGetValue(d, "ResourceType")), PowerRole.Peak, name, Rf.Num(Rf.Get(d, "MaxOutput"))));
                    }
                    else if (Rf.IsKind(d, "ResourceContainerDefinition"))
                    {
                        lines.Add(new PowerLine(Resource(Rf.TryGetValue(d, "ResourceType")), PowerRole.Storage, name, Rf.Num(Rf.Get(d, "MaxDischargeRate"))));
                    }
                }

                // A thruster's ConsumedResource amount is 0: its draw is ResourcesRequiredToThrust (above).
                double use = Rf.Num(Rf.TryGetValue(consumed, "Amount"));
                if (use > 0 && !thrusts)
                    lines.Add(new PowerLine(Resource(consumedType), PowerRole.Use, name, use));
            }
        }

        return lines;
    }

    private static void Converter(object definition, string name, List<PowerLine> lines)
    {
        int before = lines.Count;
        double perSecond = Rf.Num(Rf.Get(definition, "MaxItemsPerSecondConsumed"));
        try
        {
            if (Rf.Get(definition, "ResourcesProduced") is IEnumerable produced)
                foreach (object? p in produced)
                    if (p != null)
                        lines.Add(new PowerLine(Resource(Rf.Get(p, "Resource")), PowerRole.Generator, name, perSecond * Rf.Num(Rf.Get(p, "ConversionRate"))));
        }
        catch (InvalidOperationException)
        {
            // A default ImmutableArray: one resource only.
        }

        if (lines.Count == before)
            lines.Add(new PowerLine(Resource(Rf.TryGetValue(definition, "ResourceProduced")), PowerRole.Generator, name, Rf.Num(Rf.Get(definition, "MaxResourceProduction"))));
    }

    private static string Resource(object? type)
    {
        if (type is not Definition definition)
            return "Electricity"; // a null type is the engine default (no ResourceType set in the definition)

        switch (definition.Guid.ToString())
        {
            case "bcded093-f5c0-4997-af3a-a6fbd853ad66": return "Electricity";
            case "a0e12811-7f81-4735-aef4-b74ef0c2d395": return "Hydrogen";
            case "d129d38e-116d-4424-a1a8-bbb298ac9dba": return "Oxygen";
            case "aae86c3c-0405-47c7-acf2-b4d9baf9a182": return "Water";
            default: return BlockInfo.ItemName(definition);
        }
    }

    // ---- Preflight ----

    /// <summary>The resource report without its heading, one left-aligned line each.</summary>
    private static string ResourceLines(string report)
    {
        string[] lines = report.Split('\n');
        var kept = new List<string>();
        for (int i = lines.Length > 1 ? 1 : 0; i < lines.Length; i++)
            if (lines[i].Trim() is { Length: > 0 } line)
                kept.Add(line);

        return string.Join(Environment.NewLine, kept);
    }

    /// <summary>Runs every check on the looked-at ship and returns a one-line verdict (the rows are in LastPreflight).</summary>
    public string Preflight()
    {
        GridRef grid = BtGame.RequireTarget();
        Vector3I? player = null;
        try
        {
            player = BtGame.PlayerCell(grid);
        }
        catch (InvalidOperationException)
        {
            // No character (spectator): the two checks from your position are left out.
        }

        var rows = new List<PreflightRow>();

        // Rooms, access and turret rays scale with the grid's bounding volume: above the limit they are left out, so
        // preflight never stalls the game.
        GridSpans spans = grid.Bounds();
        long volume = (long)spans.X.Count * spans.Y.Count * spans.Z.Count;
        DateTime started = DateTime.UtcNow;
        void Run(string check, Func<Overlay> create, bool heavy = false, Func<string>? show = null)
        {
            show ??= () => _overlays.Start(create());
            if (heavy && volume > MaxPreflightVolume)
            {
                rows.Add(new PreflightRow(check, null, "not checked, the grid is too large for preflight (" + volume.ToString("N0", CultureInfo.InvariantCulture) +
                    " cells in its bounds); Show runs it on its own", show));
                return;
            }

            try
            {
                OverlayFrame frame = Overlays.Evaluate(create());
                rows.Add(new PreflightRow(check, frame.Issues, frame.Summary, show));
            }
            catch (InvalidOperationException error)
            {
                rows.Add(new PreflightRow(check, null, error.Message, null));
            }
            catch (Exception error)
            {
                BtLog.Info("Preflight " + check + " failed: " + error);
                rows.Add(new PreflightRow(check, null, "check failed (" + error.GetType().Name + "); see the SE2 log", null));
            }
        }

        Run("Conveyors", () => new ConveyorOverlay(grid));
        Run("Symmetry", () => new AsymmetryOverlay(grid));
        Run("Weak points", () => new WeakPointsOverlay(grid));
        Run("Construction", () => new ConstructionOverlay(grid));
        Run("Exhaust", () => new ExhaustOverlay(grid));
        Run("Turrets", () => new TurretOverlay(grid), heavy: true);
        try
        {
            string text = Power(grid.Ship(), out int shortfalls, out bool serverRead);
            rows.Add(new PreflightRow("Resources", serverRead ? shortfalls : null,
                ResourceLines(text) + (serverRead ? string.Empty : " (joined game: generators not counted)"), null));
        }
        catch (Exception error)
        {
            BtLog.Info("Preflight resources failed: " + error);
            rows.Add(new PreflightRow("Resources", null, "check failed (" + error.GetType().Name + "); see the SE2 log", null));
        }

        if (player is { } start)
        {
            Run("Air leaks (from you)", () => new LeakOverlay(grid, start));
            Run("Engineer access (from you)", () => new AccessOverlay(grid, start), heavy: true);
        }

        if (LastPalette.Length > 0)
            Run("Paint palette", () => new FindOverlay(grid, FindMode.OffPalette, LastPalette, ResolvePalette(LastPalette)), show: () => Find(grid, FindMode.OffPalette, LastPalette));
        else
            rows.Add(new PreflightRow("Paint palette", null, "not checked; type your palette in Find blocks (Edit window, Off-palette) once", null));

        Run("Rooms", () => new RoomsOverlay(grid), heavy: true);
        LastPreflight = rows;
        BtLog.Info("Preflight: " + rows.Count + " checks in " + Math.Round((DateTime.UtcNow - started).TotalMilliseconds) + " ms");

        var flagged = new List<string>();
        int passed = 0, skipped = 0;
        foreach (PreflightRow row in rows)
        {
            if (row.Issues > 0)
                flagged.Add(row.Check + " " + row.Issues);
            else if (row.Issues == 0)
                passed++;
            else if (row.Check != "Rooms")
                skipped++;
        }

        return (flagged.Count == 0 ? "Preflight: all " + passed + " checks pass" : "Preflight: " + flagged.Count + " flag issues: " + string.Join(", ", flagged)) +
            (skipped > 0 ? " (" + skipped + " not checked)" : string.Empty);
    }
}
