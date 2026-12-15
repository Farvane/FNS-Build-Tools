// FNS Build Tools (vanilla mod): reads of one block. Port of the plugin's BlockCatalog (FixAsymmetry.cs) and
// BlockParts.cs: block names, prefabs and definitions by name, left/right counterparts, components and their definitions,
// paint. VRage types (definitions, orientations) are typed; Game2 ones go through Rf.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fns.ModUi;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools.Mod;

/// <summary>Block reads shared by the overlays and tools (UI thread unless noted).</summary>
internal static class BlockInfo
{
    /// <summary>Block's entity.</summary>
    public static Entity EntityOf(object block) =>
        Rf.Get(block, "Entity") as Entity ?? throw new InvalidOperationException("Block entity unavailable");

    public static CellBox Box(object block) => BtGame.ToCellBox(BtGame.Aabb(block));

    public static BoundingBoxI ToBox(CellBox b) => new BoundingBoxI(new Vector3I(b.MinX, b.MinY, b.MinZ), new Vector3I(b.MaxX, b.MaxY, b.MaxZ));

    public static object DefinitionOf(object block) => Rf.Get(block, "Definition") ?? throw new InvalidOperationException("Block definition unavailable");

    public static IntegerOrientation Orientation(object block) =>
        Rf.Get(block, "BlockOrientation") is IntegerOrientation o ? o : throw new InvalidOperationException("Block orientation unavailable");

    public static float Float(object block, string member) => (float)Rf.Num(Rf.Get(block, member));

    public static bool IsFunctional(object block) => BtGame.TypeFunctional.IsInstanceOfType(block);

    /// <summary>The block has a render model of its own (armour has none: it is meshed by sector).</summary>
    public static bool HasModel(object block) => Rf.Component(EntityOf(block), BtGame.TypeRender) != null;

    /// <summary>A functional block's custom name ("" when none).</summary>
    public static string CustomName(object? functional) => Rf.TryGetValue(Rf.TryGetValue(functional, "DisplayName"), "RawText") as string ?? string.Empty;

    /// <summary>The name as the game shows it: an unnamed block's raw name is a localization key.</summary>
    public static string ShownName(object functional) => Rf.TryGetValue(functional, "DisplayName")?.ToString() ?? string.Empty;

    /// <summary>The block type's internal name ("HydrogenThruster250"): for matching and saved files.</summary>
    public static string NameOf(object block) => BlockCatalog.Session.NameOf(block);

    /// <summary>The block type as the game shows it ("Hydrogen Thruster 2.5 m"): for anything the player reads.</summary>
    public static string TypeName(object block) => BlockCatalog.Session.Shown(Rf.TryGetValue(block, "Definition")) ?? NameOf(block);

    // ---- Components and their definitions ----

    /// <summary>Every component of an entity (Entity.Components; TryGet&lt;T&gt; asserts on tagged ones such as inventories).</summary>
    public static List<object> Components(Entity entity)
    {
        var list = new List<object>();
        try
        {
            if (Rf.TryGetValue(entity, "Components") is IEnumerable components)
                foreach (object? component in components)
                    if (component != null)
                        list.Add(component);
        }
        catch (InvalidOperationException)
        {
            // A default ImmutableArray: an entity without components yet.
        }

        return list;
    }

    /// <summary>The definitions of the components of a client block entity and, when given, its server twin.</summary>
    public static List<object> Definitions(Entity client, Entity? server = null)
    {
        var list = new List<object>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Collect(client);
        if (server != null)
            Collect(server);

        return list;

        void Collect(Entity entity)
        {
            foreach (object component in Components(entity))
            {
                object? definition;
                try
                {
                    definition = Rf.TryGetValue(component, "Definition") ?? Rf.TryGetValue(component, "_definition");
                }
                catch (TargetInvocationException)
                {
                    continue;
                }

                if (definition != null && seen.Add(definition))
                    list.Add(definition);
            }
        }
    }

    /// <summary>The first definition of a kind (simple type name, derived types too), or null.</summary>
    public static object? Find(List<object> definitions, string kind)
    {
        foreach (object d in definitions)
            if (Rf.IsKind(d, kind))
                return d;

        return null;
    }

    /// <summary>"Steel Plate"; without a display name, its file: "… : …\SteelPlate_ItemDefinition.def" → "SteelPlate".</summary>
    public static string ItemName(object? item)
    {
        string shown = Rf.TryGetValue(item, "DisplayName")?.ToString() ?? string.Empty;
        if (shown.Trim().Length > 0 && shown.IndexOf('{') < 0)
            return shown.Trim();

        string s = item?.ToString() ?? "?";
        s = s.Substring(s.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        if (s.IndexOf(' ') > 0)
            s = s.Substring(0, s.IndexOf(' '));

        if (s.EndsWith(".def", StringComparison.OrdinalIgnoreCase))
            s = s.Substring(0, s.Length - 4);

        int cut = s.LastIndexOf('_');
        if (cut > 0 && s.EndsWith("Definition", StringComparison.Ordinal))
            s = s.Substring(0, cut);

        return s.Length == 0 ? "?" : s;
    }
}

/// <summary>
/// Block prefabs and definitions by block name ("CargoContainer150"), read from the loaded definitions' file names
/// ("…\Name_Server.def", "…\Name_StructuralCubeBlockDefinition.def" and the like), and left/right counterparts: a block
/// whose name has Left/Right or LH/RH and whose swapped name is also loaded.
/// </summary>
internal sealed class BlockCatalog
{
    public static readonly BlockCatalog Session = new BlockCatalog();

    private readonly Dictionary<string, (string Name, int Axis, bool Guessed)?> _counterparts = new Dictionary<string, (string, int, bool)?>(StringComparer.Ordinal);
    private readonly Dictionary<object, string?> _shown = new Dictionary<object, string?>(ReferenceEqualityComparer.Instance);
    private Dictionary<string, PrefabDefinition>? _prefabs;
    private Dictionary<string, object>? _definitions;
    private Dictionary<object, string>? _names;

    private BlockCatalog()
    {
    }

    /// <summary>Forgets everything; called when a world loads (its mods may differ).</summary>
    public void Reset()
    {
        _prefabs = null;
        _definitions = null;
        _names = null;
        _counterparts.Clear();
        _shown.Clear();
    }

    /// <summary>Names known, for the self-test.</summary>
    public (int Prefabs, int Definitions) Counts()
    {
        Load();
        return (_prefabs!.Count, _definitions!.Count);
    }

    public PrefabDefinition? Prefab(string name)
    {
        Load();
        return _prefabs!.TryGetValue(name, out PrefabDefinition? p) ? p : null;
    }

    public object? Definition(string name)
    {
        Load();
        return _definitions!.TryGetValue(name, out object? d) ? d : null;
    }

    /// <summary>
    /// The block's type name from its definition's file. Blocks spawned from prefabs or blueprints carry the debug name
    /// "Root Entity", so the entity name is only the fallback.
    /// </summary>
    public string NameOf(object block)
    {
        Load();
        if (Rf.TryGetValue(block, "Definition") is { } definition && _names!.TryGetValue(definition, out string? name))
            return name;

        return BlockFilter.BlockName((Rf.TryGetValue(block, "Entity") as Entity)?.DebugName);
    }

    /// <summary>The type name the game shows for a block definition, or null when it has none.</summary>
    public string? Shown(object? definition)
    {
        if (definition == null)
            return null;

        if (!_shown.TryGetValue(definition, out string? text))
        {
            text = Rf.TryGetValue(definition, "LocalizableBlockTypeDisplayName")?.ToString();
            _shown[definition] = text = string.IsNullOrWhiteSpace(text) || text!.IndexOf('{') >= 0 ? null : text.Trim();
        }

        return text;
    }

    /// <summary>The definition expected in a block's mirror: its counterpart's, or null for its own.</summary>
    public object? MirrorDefinition(object block) => Counterpart(NameOf(block)) is { } c ? Definition(c.Name) : null;

    /// <summary>
    /// The block's left/right counterpart name and chirality axis, or null. Guessed: the shapes did not single out one axis
    /// (symmetric occupancy or no fit), so X (left/right) was assumed.
    /// </summary>
    public (string Name, int Axis, bool Guessed)? Counterpart(string name)
    {
        if (_counterparts.TryGetValue(name, out (string Name, int Axis, bool Guessed)? known))
            return known;

        (string, int, bool)? result = null;
        if (MirrorMath.CounterpartName(name) is { } other && Prefab(other) != null && Definition(name) is { } left && Definition(other) is { } right)
        {
            List<int> axes = MirrorMath.ChiralAxes(Cells(left), Bounds(left), Cells(right), Bounds(right));
            result = (other, axes.Contains(0) || axes.Count == 0 ? 0 : axes[0], axes.Count != 1);
        }

        _counterparts[name] = result;
        return result;
    }

    /// <summary>A block definition's local cell box.</summary>
    public static CellBox Bounds(object definition) =>
        Rf.Get(definition, "BoundingBox") is BoundingBoxI box ? BtGame.ToCellBox(box) : throw new InvalidOperationException("Block bounds unavailable");

    /// <summary>A block definition's occupied cell groups (local), or its bounding box when it lists none.</summary>
    public static List<CellBox> Cells(object definition)
    {
        var list = new List<CellBox>();
        try
        {
            if (Rf.Get(definition, "OccupiedGridCellsGroups") is IEnumerable groups)
                foreach (object? group in groups)
                    if (group is BoundingBoxI box)
                        list.Add(BtGame.ToCellBox(box));
        }
        catch (InvalidOperationException)
        {
            // A default ImmutableArray: no groups.
        }

        if (list.Count == 0)
            list.Add(Bounds(definition));

        return list;
    }

    private void Load()
    {
        if (_names != null)
            return;

        DefinitionManager manager = Singleton<DefinitionManager>.Instance;
        var prefabs = new Dictionary<string, PrefabDefinition>(StringComparer.Ordinal);
        var prefabTwice = new HashSet<string>(StringComparer.Ordinal);
        foreach (PrefabDefinition prefab in manager.GetDefinitionsOfTypeAndDescendants<PrefabDefinition>())
        {
            string file = FileOf(prefab);
            if (!file.EndsWith("_Server.def", StringComparison.Ordinal))
                continue;

            // Trim: Keen ships "ConveyorCrossJunction50 _Server.def". A name in two mods is ambiguous: left out.
            string name = file.Substring(0, file.Length - "_Server.def".Length).Trim();
            if (name.Length > 0 && !prefabs.TryAdd(name, prefab))
                prefabTwice.Add(name);
        }

        Type blockType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDefinition", BtGame.Sim);
        var definitions = new Dictionary<string, object>(StringComparer.Ordinal);
        var definitionTwice = new HashSet<string>(StringComparer.Ordinal);
        var names = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        foreach (Definition definition in manager.GetDefinitionsOfTypeAndDescendants<Definition>())
        {
            if (!blockType.IsInstanceOfType(definition))
                continue;

            string file = FileOf(definition);
            int cut = file.LastIndexOf('_');
            if (cut <= 0 || !file.EndsWith("Definition.def", StringComparison.Ordinal))
                continue;

            string name = file.Substring(0, cut).Trim();
            if (name.Length == 0)
                continue;

            names[definition] = name;
            if (!definitions.TryAdd(name, definition))
                definitionTwice.Add(name);
        }

        foreach (string name in prefabTwice)
            prefabs.Remove(name);

        foreach (string name in definitionTwice)
            definitions.Remove(name);

        _prefabs = prefabs;
        _definitions = definitions;
        _names = names;
    }

    private static string FileOf(Definition definition)
    {
        string text = definition.ToString() ?? string.Empty;
        return text.Substring(text.LastIndexOfAny(new[] { '\\', '/' }) + 1);
    }
}

/// <summary>Paint as sRGB bytes, converted by the game's own UI maths (AvaloniaMathExtensions), as FNS Paint Color Picker does.</summary>
internal sealed class PaintMath
{
    public static readonly PaintMath Session = new PaintMath();

    private readonly Dictionary<ColorHSV, (byte R, byte G, byte B)> _rgb = new Dictionary<ColorHSV, (byte, byte, byte)>();
    private MethodInfo? _toAvalonia;
    private MethodInfo? _toHsv;

    private PaintMath()
    {
    }

    /// <summary>The block's paint, or null when it is unpainted.</summary>
    public (byte R, byte G, byte B)? Of(object block) => Rf.Get(block, "Color") is ColorHSV hsv ? ToRgb(hsv) : null;

    public (byte R, byte G, byte B) ToRgb(ColorHSV hsv)
    {
        if (_rgb.TryGetValue(hsv, out (byte R, byte G, byte B) known))
            return known;

        Resolve();
        object color = _toAvalonia!.Invoke(null, new object[] { hsv }) ?? throw new InvalidOperationException("Paint conversion failed");
        (byte, byte, byte) rgb = ((byte)Rf.Get(color, "R")!, (byte)Rf.Get(color, "G")!, (byte)Rf.Get(color, "B")!);
        if (_rgb.Count > 4096)
            _rgb.Clear();

        _rgb[hsv] = rgb;
        return rgb;
    }

    public ColorHSV ToHsv((byte R, byte G, byte B) c)
    {
        Resolve();
        Type colorType = _toHsv!.GetParameters()[0].ParameterType;
        MethodInfo fromRgb = colorType.GetMethod("FromRgb", new[] { typeof(byte), typeof(byte), typeof(byte) })
            ?? throw new MissingMemberException(colorType.Name, "FromRgb");
        object color = fromRgb.Invoke(null, new object[] { c.R, c.G, c.B })!;
        return _toHsv.Invoke(null, new[] { color }) is ColorHSV hsv ? hsv : throw new InvalidOperationException("Paint conversion failed");
    }

    private void Resolve()
    {
        if (_toAvalonia != null && _toHsv != null)
            return;

        Type? math = null;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            math ??= assembly.GetType("Keen.VRage.UI.Shared.Extensions.AvaloniaMathExtensions", false);

        if (math == null)
            throw new MissingMemberException("VRage.UI.Shared", "AvaloniaMathExtensions");

        Type color = FnsReflect.Avalonia("Avalonia.Media.Color");
        foreach (MethodInfo m in math.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length != 1)
                continue;

            if (m.ReturnType == color && ps[0].ParameterType == typeof(ColorHSV))
                _toAvalonia = m;
            else if (m.ReturnType == typeof(ColorHSV) && ps[0].ParameterType == color)
                _toHsv = m;
        }

        if (_toAvalonia == null || _toHsv == null)
            throw new MissingMemberException(math.Name, "ColorHSV conversions");
    }
}
