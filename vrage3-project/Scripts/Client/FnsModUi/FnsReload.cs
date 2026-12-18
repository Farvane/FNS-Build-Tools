// FNS mod UI kit: lets the game load this mod's scripts again after a world change.
// SE2 4.1.1.97 keeps every compiled mod script in GameScriptCodeProvider._results and never removes it. A world
// with a different mod list reloads the mods, and compiling this mod again then fails with "An item with the same
// key has already been added. Key: Client" ("World could not be loaded"); until then the old assembly's jobs are
// also added to every new session, even one without the mod. When the game unloads this mod's project, the kit
// takes the mod's own entry out of that table. Engine internals, reached by reflection; failures only log.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace Fns.ModUi;

/// <summary>Removes this mod's compiled scripts from the game's table when its project is unloaded.</summary>
public sealed class FnsReload
{
    private static readonly FnsReload Instance = new FnsReload();

    private bool _installed;
    private object? _manager;
    private EventInfo? _event;
    private Delegate? _handler;

    private FnsReload()
    {
    }

    /// <summary>Hooks the project manager's BeforeProjectsUnloaded once (from the first frame).</summary>
    internal static void Install(FnsUi ui) => Instance.TryInstall(ui);

    private void TryInstall(FnsUi ui)
    {
        if (_installed)
            return;

        _installed = true;
        try
        {
            object engine = Engine();
            _manager = FnsReflect.CallGeneric(engine, "Get", FnsReflect.Type("Keen.VRage.Core.EngineComponents.ProjectManagerEngineComponent", "VRage.Core"))
                ?? throw new MissingMemberException("Engine", "ProjectManagerEngineComponent");
            _event = _manager.GetType().GetEvent("BeforeProjectsUnloaded")
                ?? throw new MissingMemberException(_manager.GetType().Name, "BeforeProjectsUnloaded");
            MethodInfo method = typeof(FnsReload).GetMethod(nameof(OnUnloading), BindingFlags.Instance | BindingFlags.NonPublic)!;
            _handler = Delegate.CreateDelegate(_event.EventHandlerType!, this, method);
            _event.AddEventHandler(_manager, _handler);
        }
        catch (Exception ex)
        {
            ui.LogOnce("reload-hook", "reload hook not installed (" + ex.GetType().Name + ": " + ex.Message
                + "); after a world with a different mod list, restart the game");
        }
    }

    // Bound to Action<IEnumerable<VRageProject>>: VRageProject is a class, so IEnumerable<object> accepts it.
    private void OnUnloading(IEnumerable<object> projects)
    {
        try
        {
            IDictionary? table = Table();
            object? mine = table == null ? null : OwnKey(table);
            if (table == null || mine == null)
                return;

            foreach (object project in projects)
            {
                object? data = FnsReflect.Get(project, "Data");
                if (data != null && mine.Equals(FnsReflect.Get(data, "ProjectID")))
                {
                    table.Remove(mine);
                    if (_manager != null && _event != null && _handler != null)
                        _event.RemoveEventHandler(_manager, _handler);

                    FnsUi.Session.Log("scripts released for reloading");
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            FnsUi.Session.LogOnce("reload:" + ex.GetType().Name, "reload fault " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static object Engine()
    {
        Type core = FnsReflect.Type("Keen.VRage.Core.VRageCore", "VRage.Core");
        Type singleton = FnsReflect.Type("Keen.VRage.Library.Utils.Singleton`1", "VRage.Library").MakeGenericType(core);
        PropertyInfo instance = singleton.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMemberException(singleton.Name, "Instance");
        object vrage = instance.GetValue(null) ?? throw new MissingMemberException("VRageCore", "Instance");
        return FnsReflect.Get(vrage, "Engine") ?? throw new MissingMemberException("VRageCore", "Engine");
    }

    private static IDictionary? Table()
    {
        object? provider = FnsReflect.CallGeneric(Engine(), "Get", FnsReflect.Type("Keen.Game2.LoadedScriptsProviderComponent", "SpaceEngineers2"));
        object? scripts = provider == null ? null : FnsReflect.Get(provider, "Provider");
        for (Type? t = scripts?.GetType(); t != null; t = t.BaseType)
        {
            FieldInfo? f = t.GetField("_results", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (f != null)
                return f.GetValue(scripts) as IDictionary;
        }

        return null;
    }

    // The table key whose compiled assemblies include this mod's Client assembly.
    private static object? OwnKey(IDictionary table)
    {
        Assembly own = typeof(FnsReload).Assembly;
        foreach (DictionaryEntry entry in table)
        {
            if (entry.Value is not IDictionary perPart)
                continue;

            foreach (object? result in perPart.Values)
            {
                FieldInfo? item2 = result?.GetType().GetField("Item2");
                if (result != null && ReferenceEquals(item2?.GetValue(result), own))
                    return entry.Key;
            }
        }

        return null;
    }
}
