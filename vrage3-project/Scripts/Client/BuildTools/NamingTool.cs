// FNS Build Tools (vanilla mod): batch naming. Port of the plugin's WorldSelection.cs, SelectionBridge.cs and the naming
// half of Plugin.cs. The plugin selected with F, which needs a Harmony patch to keep F from also using the block; the mod
// uses its own key (Settings, "SelectKey") that only works while selection mode is on, and the block under the crosshair
// with or without a block equipped. The plugin learned of the Control Panel's selection through a patch; the mod reads the
// open panel twice a second. Renames run on the in-process server (RenameJob), only on grids you own.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fns.ModUi;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;

namespace Farvane.BuildTools.Mod;

/// <summary>The naming window's fields, kept while the world is open.</summary>
internal sealed class NamingDraft
{
    public string Location { get; set; } = string.Empty;

    public string System { get; set; } = string.Empty;

    public string Function { get; set; } = string.Empty;

    public int Start { get; set; } = 1;

    public int Width { get; set; } = 2;
}

/// <summary>A block selected in the vanilla Control Panel, resolved to its server entity while the panel is open.</summary>
internal sealed class PanelBlock
{
    private volatile Entity? _server;

    public PanelBlock(string name, object id)
    {
        Name = name;
        Id = id;
    }

    public string Name { get; }

    /// <summary>The panel's secure entity id: the server forgets it when the panel closes.</summary>
    public object Id { get; }

    /// <summary>Set on the server thread; null until then, or when the block was not found.</summary>
    public Entity? Server
    {
        get => _server;
        set => _server = value;
    }
}

/// <summary>Selection and renaming (UI thread).</summary>
internal sealed class NamingTool
{
    private const string PanelNamespace = "Keen.Game2.Client.UI.TerminalScreen";
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private readonly List<(GridRef Grid, object Block)> _selected = new List<(GridRef, object)>();
    private List<PanelBlock> _panel = new List<PanelBlock>();
    private FnsChord? _key;
    private DateTime _nextPanelRead;
    private bool _panelFailed;

    public NamingTool()
    {
        Ui3dDraw.Session.Add(Draw);
    }

    public NamingDraft Draft { get; } = new NamingDraft();

    /// <summary>First-person selection mode.</summary>
    public bool Selecting { get; private set; }

    public int Count => _selected.Count > 0 ? _selected.Count : _panel.Count;

    public void SetKey(FnsChord? key) => _key = key;

    public bool HasKey => _key != null;

    public string KeyText => _key?.Text ?? "off";

    public void Reset()
    {
        Selecting = false;
        _selected.Clear();
        _panel.Clear();
        _panelFailed = false;
    }

    public string ToggleSelecting()
    {
        if (!Selecting && _key == null)
            throw new InvalidOperationException("Selection mode needs a key: set one in Settings (Naming selection key), or use Select aimed block on the radial");

        Selecting = !Selecting;
        return !Selecting ? "Selection mode off, " + BtUi.Blocks(_selected.Count) + " selected"
            : "Selection mode on: aim at a functional block and press " + _key!.Text + " to add or remove it";
    }

    /// <summary>Adds the aimed functional block to the selection, or removes it.</summary>
    public string ToggleAimed()
    {
        (GridRef grid, object block) = BtGame.AimedBlock();
        if (!BlockInfo.IsFunctional(block))
            throw new InvalidOperationException(BlockInfo.TypeName(block) + " has no name of its own (only functional blocks do)");

        for (int i = 0; i < _selected.Count; i++)
        {
            if (!ReferenceEquals(_selected[i].Block, block))
                continue;

            _selected.RemoveAt(i);
            return "Removed " + CurrentName(block) + "; " + _selected.Count + " selected";
        }

        _selected.Add((grid, block));
        return "Selected " + CurrentName(block) + "; " + _selected.Count + " selected";
    }

    /// <summary>Adds the functional blocks among find results.</summary>
    public string Add(List<(GridRef Grid, object Block)> blocks)
    {
        var known = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach ((GridRef _, object block) in _selected)
            known.Add(block);

        int added = 0, functional = 0;
        foreach ((GridRef grid, object block) in blocks)
        {
            if (!BlockInfo.IsFunctional(block))
                continue;

            functional++;
            if (!known.Add(block))
                continue;

            _selected.Add((grid, block));
            added++;
        }

        if (functional == 0)
            throw new InvalidOperationException("No functional blocks among the matches (only those can be named)");

        return BtUi.Blocks(added) + " added to the naming selection. Open the naming window to name them";
    }

    public string Clear()
    {
        _selected.Clear();
        _panel.Clear();
        return "Naming selection cleared";
    }

    /// <summary>The renames the draft gives the selection: blocks picked in the world, else the Control Panel's.</summary>
    public IReadOnlyList<RenamePlan> Plan()
    {
        _selected.RemoveAll(s => s.Grid.Closing || Rf.TryGetValue(s.Block, "IsDestroyed") is true);
        var blocks = new List<(string Name, object Target)>();
        foreach ((GridRef _, object block) in _selected)
            blocks.Add((CurrentName(block), block));

        if (blocks.Count == 0)
            foreach (PanelBlock block in _panel)
                blocks.Add((block.Name, block));

        return NamingEngine.Plan(blocks, new NamingRequest(Draft.Location, Draft.System, Draft.Function, Draft.Start, Draft.Width));
    }

    /// <summary>Renames on the in-process server; all or nothing when a grid is not yours.</summary>
    public void Apply(IReadOnlyList<RenamePlan> plans, Action<string> report)
    {
        if (plans.Count == 0)
            throw new InvalidOperationException("Select blocks first, then refresh the preview");

        (object replication, object replay) = ServerGate.ClientReplication("Renaming");
        var names = new List<(Entity, string)>();
        foreach (RenamePlan plan in plans)
        {
            Entity server = plan.Target is PanelBlock panel
                ? panel.Server ?? throw new InvalidOperationException("\"" + panel.Name + "\" could not be found on the server. Select it again in the Control Panel")
                : ServerGate.ServerEntityOf(replay, BlockInfo.EntityOf(plan.Target));
            names.Add((server, plan.Proposed));
        }

        var job = new RenameJob(names);
        ServerJob.Post(replication, job, "Rename", () =>
        {
            Selecting = false;
            Clear();
            return "Renamed " + job.Changed + " of " + BtUi.Blocks(names.Count);
        }, report);
    }

    public void Tick(FnsUi ui)
    {
        if (Selecting && !ui.AnyOpen && _key != null && _key.Pressed(ui))
            BuildToolsApp.Toast(ToggleAimed);

        if (_panelFailed || DateTime.UtcNow < _nextPanelRead)
            return;

        _nextPanelRead = DateTime.UtcNow + TimeSpan.FromMilliseconds(500);
        try
        {
            ReadPanel(ui);
        }
        catch (Exception error)
        {
            _panelFailed = true;
            BtLog.Info("Control Panel selection unavailable in this game build: " + error);
        }
    }

    private static string CurrentName(object block) =>
        BlockInfo.ShownName(block) is { } name && !string.IsNullOrWhiteSpace(name) && name[0] != '{' ? name : BlockInfo.TypeName(block);

    // ---- Control Panel ----

    private void ReadPanel(FnsUi ui)
    {
        object? shared = ui.SharedUi();
        object? top = shared == null ? null : FnsReflect.Call(shared, "TryGetTopScreen");
        if (top?.GetType().Namespace?.StartsWith(PanelNamespace, StringComparison.Ordinal) != true)
            return;

        var blocks = new List<PanelBlock>();
        foreach (object item in PanelItems(Rf.TryGetValue(top, "DataContext")))
        {
            string name = Rf.TryGetValue(item, "DisplayName") as string ?? string.Empty;
            if (Rf.TryGetValue(item, "IsSelected") is true && Rf.TryGetValue(item, "IsGroup") is not true && !string.IsNullOrWhiteSpace(name)
                && Rf.TryGetValue(Rf.TryGetValue(item, "Model"), "EntityId") is { } id)
                blocks.Add(new PanelBlock(name, id));
        }

        // An empty panel selection keeps the last one, so deselecting on the way out does not lose it.
        if (blocks.Count == 0 || Same(blocks, _panel))
            return;

        _panel = blocks;
        (object replication, _) = ServerGate.ClientReplication("Naming from the Control Panel");
        ServerGate.Post(replication, new PanelLookup(blocks));
    }

    private static bool Same(List<PanelBlock> a, List<PanelBlock> b)
    {
        if (a.Count != b.Count)
            return false;

        for (int i = 0; i < a.Count; i++)
            if (!a[i].Id.Equals(b[i].Id))
                return false;

        return true;
    }

    /// <summary>The panel's block rows: a bounded walk over the terminal's own view models (fields and their lists).</summary>
    private static List<object> PanelItems(object? root)
    {
        var items = new List<object>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<(object Value, int Depth)>();
        if (root != null)
            pending.Enqueue((root, 0));

        while (pending.Count > 0)
        {
            (object value, int depth) = pending.Dequeue();
            if (value is string || !seen.Add(value) || depth > 8 || seen.Count > 50_000)
                continue;

            if (value is IEnumerable list)
            {
                foreach (object? child in list)
                    if (child != null && !child.GetType().IsValueType)
                        pending.Enqueue((child, depth + 1));

                continue;
            }

            Type type = value.GetType();
            if (type.Namespace?.StartsWith(PanelNamespace, StringComparison.Ordinal) != true)
                continue;

            if (type.Name == "ControlPanelEntityViewModel")
            {
                items.Add(value);
                continue;
            }

            for (Type? t = type; t != null && t != typeof(object); t = t.BaseType)
                foreach (FieldInfo field in t.GetFields(Fields))
                    if (!field.FieldType.IsValueType && field.GetValue(value) is { } child)
                        pending.Enqueue((child, depth + 1));
        }

        return items;
    }

    private void Draw(Ui3dDraw draw)
    {
        foreach ((GridRef grid, object block) in _selected)
            if (!grid.Closing && Rf.TryGetValue(block, "IsDestroyed") is not true)
                draw.Box(BtGame.CellBoxWorld(BlockInfo.Box(block), grid.Transform), Palette.Cyan, 3f, Palette.Behind);
    }

    /// <summary>Runs on the in-process server: turns the panel's secure ids into server entities.</summary>
    private sealed class PanelLookup
    {
        private readonly List<PanelBlock> _blocks;

        public PanelLookup(List<PanelBlock> blocks) => _blocks = blocks;

        /// <summary>Called on the server thread through ServerGate.Post.</summary>
        public void Run<TContext>(TContext context)
        {
            try
            {
                Session? server = BtGame.Server;
                object? ids = BtGame.SessionTryGet(server, Rf.TypeOf("Keen.VRage.Multiplayer.SecureIds.ISecureEntityIds", "VRage.Multiplayer"));
                if (ids == null)
                    return;

                foreach (PanelBlock block in _blocks)
                    block.Server = Rf.Call(ids, "TryGetEntity", block.Id, null, null) as Entity;
            }
            catch (Exception error)
            {
                BtLog.Info("Control Panel lookup failed: " + error);
            }
        }
    }
}
