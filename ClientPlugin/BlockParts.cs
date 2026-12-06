using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;

namespace Farvane.BuildTools;

/// <summary>
/// A block entity's components and their definitions, read by scanning <c>Entity.Components</c> (TryGet&lt;T&gt; asserts
/// on tagged components such as inventories). Many gameplay components (auto-targeting, item converters, solar) are
/// server-only: <see cref="ServerTwins"/> pairs client blocks with the in-process server entities in single-player
/// or a hosted game, so their definitions can be read too.
/// </summary>
internal static class BlockParts
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly FieldInfo? ComponentsField = typeof(Entity).GetField("Components", Instance);
    private static readonly ConcurrentDictionary<Type, MemberInfo?> DefinitionMembers = new();

    public static IEnumerable<Component> Components(Entity entity)
    {
        if (ComponentsField?.GetValue(entity) is not ImmutableArray<Component> components || components.IsDefault) yield break;
        foreach (var component in components)
            if (component is not null) yield return component;
    }

    /// <summary>Every component's definition (its <c>Definition</c> or <c>_definition</c> member), most-derived first.</summary>
    public static IEnumerable<object> Definitions(Entity entity)
    {
        foreach (var component in Components(entity))
            if (DefinitionOf(component) is { } definition) yield return definition;
    }

    public static IEnumerable<object> Definitions(Entity client, Entity? server)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var d in Definitions(client))
            if (seen.Add(d)) yield return d;
        if (server is null) yield break;
        foreach (var d in Definitions(server))
            if (seen.Add(d)) yield return d;
    }

    private static object? DefinitionOf(Component component)
    {
        var member = DefinitionMembers.GetOrAdd(component.GetType(), FindDefinitionMember);
        try
        {
            return member switch
            {
                FieldInfo f => f.GetValue(component),
                PropertyInfo p => p.GetValue(component),
                _ => null,
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static MemberInfo? FindDefinitionMember(Type type)
    {
        // Walk up so a "new Definition" on the derived class wins over the base's.
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            foreach (var name in new[] { "Definition", "_definition" })
            {
                if (t.GetField(name, Instance | BindingFlags.DeclaredOnly) is { } f) return f;
                if (t.GetProperty(name, Instance | BindingFlags.DeclaredOnly) is { GetMethod: not null } p && p.GetIndexParameters().Length == 0) return p;
            }
        }
        return null;
    }

    /// <summary>
    /// The server entity of each client block, or null for all when there is no in-process server (joined game,
    /// dedicated server). Unpaired blocks map to null.
    /// </summary>
    public static Func<Entity, Entity?>? ServerTwins(CubeGridComponent grid, string feature)
    {
        object replay;
        try
        {
            (_, replay) = ServerRename.ClientReplication(grid.Entity.GetSession(), feature);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        return client =>
        {
            try
            {
                return ServerRename.ServerEntityOf(replay, client);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        };
    }
}
