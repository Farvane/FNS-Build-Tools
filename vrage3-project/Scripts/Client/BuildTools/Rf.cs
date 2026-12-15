// FNS Build Tools (vanilla mod): cached reflection for game types a mod script cannot name (Game2, VRage.Render).
// Keen's SDK Builder compiles Scripts/ against VRage and CoreLib only, so every Game2 or render type goes through here.
// The caches are locked: server jobs use them on the server thread while the UI thread does.
// Lookups throw MissingMemberException naming the member when a game update moved it; callers turn that into a status.
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Fns.ModUi;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace Farvane.BuildTools.Mod;

/// <summary>Reflection helpers with per-member caches (one instance; the KN023 singleton).</summary>
internal sealed class Rf
{
    public const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    public const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;

    private static readonly Rf Cache = new Rf();

    private readonly Dictionary<string, Type?> _types = new Dictionary<string, Type?>(StringComparer.Ordinal);
    private readonly Dictionary<(Type, string), MemberInfo?> _members = new Dictionary<(Type, string), MemberInfo?>();
    private readonly Dictionary<string, MethodInfo> _calls = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
    private readonly Dictionary<Type, MethodInfo?> _toDouble = new Dictionary<Type, MethodInfo?>();
    private readonly Dictionary<Type, MethodInfo> _entityTryGet = new Dictionary<Type, MethodInfo>();
    private MethodInfo? _entityTryGetOpen;

    private Rf()
    {
    }

    /// <summary>A type by full name in a simple-named assembly, or null.</summary>
    public static Type? TypeOrNull(string fullName, string assembly)
    {
        string key = fullName + ", " + assembly;
        lock (Cache)
        {
            if (!Cache._types.TryGetValue(key, out Type? type))
            {
                type = Type.GetType(key, false);
                Cache._types[key] = type;
            }

            return type;
        }
    }

    /// <summary>A type by full name in a simple-named assembly.</summary>
    public static Type TypeOf(string fullName, string assembly) =>
        TypeOrNull(fullName, assembly) ?? throw new MissingMemberException(assembly, fullName);

    /// <summary>Property or field <paramref name="name"/> (any visibility, base types too), or null if missing.</summary>
    public static MemberInfo? Member(Type type, string name)
    {
        lock (Cache)
        {
            if (Cache._members.TryGetValue((type, name), out MemberInfo? cached))
                return cached;

            MemberInfo? found = null;
            for (Type? t = type; t != null && found == null; t = t.BaseType)
            {
                found = (MemberInfo?)t.GetProperty(name, Any | BindingFlags.DeclaredOnly) ?? t.GetField(name, Any | BindingFlags.DeclaredOnly);
            }

            Cache._members[(type, name)] = found;
            return found;
        }
    }

    /// <summary>The value of member <paramref name="name"/> of <paramref name="target"/>; throws when it is missing.</summary>
    public static object? Get(object target, string name)
    {
        MemberInfo m = Member(target.GetType(), name) ?? throw new MissingMemberException(target.GetType().Name, name);
        return m is PropertyInfo p ? p.GetValue(target) : ((FieldInfo)m).GetValue(target);
    }

    /// <summary>The value of member <paramref name="name"/>, or null when the target or member is missing.</summary>
    public static object? TryGetValue(object? target, string name)
    {
        if (target == null)
            return null;

        MemberInfo? m = Member(target.GetType(), name);
        if (m == null)
            return null;

        return m is PropertyInfo p ? p.GetValue(target) : ((FieldInfo)m).GetValue(target);
    }

    /// <summary>A static property or field value.</summary>
    public static object? GetStatic(Type type, string name)
    {
        PropertyInfo? p = type.GetProperty(name, AnyStatic);
        if (p != null)
            return p.GetValue(null);

        FieldInfo? f = type.GetField(name, AnyStatic);
        if (f != null)
            return f.GetValue(null);

        throw new MissingMemberException(type.Name, name);
    }

    /// <summary>Sets a writable property or field; throws when it is missing or read-only.</summary>
    public static void Set(object target, string name, object? value)
    {
        MemberInfo m = Member(target.GetType(), name) ?? throw new MissingMemberException(target.GetType().Name, name);
        if (m is PropertyInfo p && p.CanWrite)
        {
            p.SetValue(target, value);
            return;
        }

        if (m is FieldInfo f && !f.IsInitOnly)
        {
            f.SetValue(target, value);
            return;
        }

        throw new MissingMemberException(target.GetType().Name, name + " (writable)");
    }

    /// <summary>
    /// Calls the instance method <paramref name="name"/> overload with the fewest parameters that accepts
    /// <paramref name="args"/> (in/ref parameters match their element type); later parameters take their defaults.
    /// </summary>
    public static object? Call(object target, string name, params object?[] args)
    {
        string key = target.GetType().AssemblyQualifiedName + "::" + name;
        foreach (object? arg in args)
            key += "|" + (arg == null ? "null" : arg.GetType().FullName);

        MethodInfo? best;
        lock (Cache)
            Cache._calls.TryGetValue(key, out best);

        if (best != null)
            return FnsReflect.Invoke(best, target, args);

        // Interface methods too: explicit implementations (IGameServer.StopEntityMovement) are not found by name on the type.
        var candidates = new List<MethodInfo>(target.GetType().GetMethods(Any));
        foreach (Type iface in target.GetType().GetInterfaces())
            candidates.AddRange(iface.GetMethods());

        foreach (MethodInfo m in candidates)
        {
            if (m.Name != name || m.IsGenericMethodDefinition)
                continue;

            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length < args.Length || (best != null && ps.Length >= best.GetParameters().Length))
                continue;

            bool fits = true;
            for (int i = 0; i < ps.Length && fits; i++)
                fits = i < args.Length ? Accepts(ps[i].ParameterType, args[i]) : ps[i].HasDefaultValue;

            if (fits)
                best = m;
        }

        if (best == null)
            throw new MissingMemberException(target.GetType().Name, name);

        lock (Cache)
            Cache._calls[key] = best;

        return FnsReflect.Invoke(best, target, args);
    }

    /// <summary>True when the object's type, or a base type, has this simple name.</summary>
    public static bool IsKind(object? value, string typeName)
    {
        for (Type? t = value?.GetType(); t != null; t = t.BaseType)
            if (t.Name == typeName)
                return true;

        return false;
    }

    /// <summary>A game number (float, int, or an engine struct such as FixedPoint with a conversion to double or float) as double; 0 if none.</summary>
    public static double Num(object? value)
    {
        switch (value)
        {
            case null: return 0;
            case double d: return d;
            case float f: return f;
            case int i: return i;
            case long l: return l;
            case byte b: return b;
            case sbyte sb: return sb;
            case short s: return s;
            case ushort us: return us;
            case uint u: return u;
            case ulong ul: return ul;
        }

        Type type = value.GetType();
        MethodInfo? convert;
        lock (Cache)
        {
            if (!Cache._toDouble.TryGetValue(type, out convert))
            {
                foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if ((m.Name == "op_Explicit" || m.Name == "op_Implicit") && m.GetParameters()[0].ParameterType == type
                        && (m.ReturnType == typeof(double) || (m.ReturnType == typeof(float) && convert == null)))
                        convert = m;
                }

                Cache._toDouble[type] = convert;
            }
        }

        return convert?.Invoke(null, new[] { value }) is { } number ? (number is float single ? single : (double)number) : 0;
    }

    private static bool Accepts(Type parameter, object? arg)
    {
        if (parameter.IsByRef)
            parameter = parameter.GetElementType()!;

        Type? inner = Nullable.GetUnderlyingType(parameter);
        if (arg == null)
            return !parameter.IsValueType || inner != null;

        return parameter.IsInstanceOfType(arg) || (inner != null && inner.IsInstanceOfType(arg));
    }

    /// <summary>The entity's component of runtime type <paramref name="type"/> (Entity.TryGet&lt;T&gt;), or null.</summary>
    public static object? Component(Entity? entity, Type type)
    {
        if (entity == null)
            return null;

        MethodInfo? method;
        lock (Cache)
        {
            if (!Cache._entityTryGet.TryGetValue(type, out method))
            {
                if (Cache._entityTryGetOpen == null)
                {
                    foreach (MethodInfo m in typeof(Entity).GetMethods(BindingFlags.Instance | BindingFlags.Public))
                    {
                        if (m.Name == "TryGet" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1)
                            Cache._entityTryGetOpen = m;
                    }
                }

                MethodInfo open = Cache._entityTryGetOpen ?? throw new MissingMemberException("Entity", "TryGet<T>(StringId)");
                method = open.MakeGenericMethod(type);
                Cache._entityTryGet[type] = method;
            }
        }

        return method.Invoke(entity, new object[] { default(StringId) });
    }

    /// <summary>The session's component of runtime type <paramref name="type"/> (SessionComponents.TryGet&lt;T&gt;), or null.</summary>
    public static object? SessionComponent(Session? session, Type type) =>
        session == null ? null : FnsReflect.CallGeneric(session.SessionComponents, "TryGet", type);

    /// <summary>Calls a public or private parameterless instance method; throws when it is missing.</summary>
    public static object? Invoke0(object target, string name)
    {
        MethodInfo m = target.GetType().GetMethod(name, Any, null, Type.EmptyTypes, null)
            ?? throw new MissingMemberException(target.GetType().Name, name + "()");
        try
        {
            return m.Invoke(target, null);
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            throw e.InnerException;
        }
    }

    /// <summary>A shallow copy (Object.MemberwiseClone) of a reference object.</summary>
    public static object ShallowClone(object original) =>
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(original, null)!;
}
