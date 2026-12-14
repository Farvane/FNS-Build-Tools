// FNS mod UI kit: reflection helpers for the assemblies a scripted mod cannot reference (Game2, VRage.UI,
// VRage.Input, Avalonia). Every lookup throws a clear MissingMemberException when a game update moved something.
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Fns.ModUi;

/// <summary>Type, member and call helpers by name.</summary>
public static class FnsReflect
{
    /// <summary>Instance members of any visibility.</summary>
    public const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>The type <paramref name="fullName"/> from <paramref name="assembly"/> (simple name).</summary>
    public static Type Type(string fullName, string assembly) =>
        System.Type.GetType(fullName + ", " + assembly, false)
        ?? throw new MissingMemberException(assembly, fullName);

    /// <summary>An Avalonia type: "Controls.Button" resolves Avalonia.Controls.Button from the right assembly.</summary>
    public static Type Avalonia(string fullName)
    {
        string assembly = fullName.StartsWith("Avalonia.Controls", StringComparison.Ordinal) ? "Avalonia.Controls" : "Avalonia.Base";
        return Type(fullName, assembly);
    }

    /// <summary>A new instance of <paramref name="type"/> with <paramref name="args"/>.</summary>
    public static object New(Type type, params object?[] args) =>
        Activator.CreateInstance(type, args) ?? throw new MissingMemberException(type.Name, ".ctor");

    /// <summary>Property <paramref name="name"/> of <paramref name="target"/> (any visibility, base types too).</summary>
    public static object? Get(object target, string name)
    {
        for (Type? t = target.GetType(); t != null; t = t.BaseType)
        {
            PropertyInfo? p = t.GetProperty(name, Any | BindingFlags.DeclaredOnly);
            if (p != null)
                return p.GetValue(target);

            FieldInfo? f = t.GetField(name, Any | BindingFlags.DeclaredOnly);
            if (f != null)
                return f.GetValue(target);
        }

        throw new MissingMemberException(target.GetType().Name, name);
    }

    /// <summary>Sets public property <paramref name="name"/> of <paramref name="target"/>.</summary>
    public static void Set(object target, string name, object? value)
    {
        PropertyInfo p = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(target.GetType().Name, name);
        p.SetValue(target, value);
    }

    /// <summary>Calls instance method <paramref name="name"/> with <paramref name="args"/> (rest at defaults).</summary>
    public static object? Call(object target, string name, params object?[] args)
    {
        MethodInfo m = Pick(target.GetType().GetMethods(Any), false, args, target.GetType(), name);
        return Invoke(m, target, args);
    }

    /// <summary>Calls static method <paramref name="name"/> of <paramref name="type"/>.</summary>
    public static object? CallStatic(Type type, string name, params object?[] args)
    {
        MethodInfo m = Pick(type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic), false, args, type, name);
        return Invoke(m, null, args);
    }

    /// <summary>Calls generic instance method <paramref name="name"/>&lt;<paramref name="typeArg"/>&gt;.</summary>
    public static object? CallGeneric(object target, string name, Type typeArg, params object?[] args)
    {
        MethodInfo m = Pick(target.GetType().GetMethods(Any), true, args, target.GetType(), name + "<T>");
        return Invoke(m.MakeGenericMethod(typeArg), target, args);
    }

    /// <summary>Invokes <paramref name="method"/>; parameters beyond <paramref name="given"/> take their defaults.</summary>
    public static object? Invoke(MethodBase method, object? target, params object?[] given)
    {
        ParameterInfo[] ps = method.GetParameters();
        var args = new object?[ps.Length];
        for (int i = 0; i < ps.Length; i++)
            args[i] = i < given.Length ? given[i] : Default(ps[i]);

        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            throw e.InnerException;
        }
    }

    /// <summary>Adds <paramref name="handler"/> to event <paramref name="name"/> (any EventHandler-shaped event).</summary>
    public static void On(object target, string name, Action<object?, EventArgs> handler)
    {
        EventInfo e = target.GetType().GetEvent(name) ?? throw new MissingMemberException(target.GetType().Name, name);
        var relay = new FnsEventRelay(handler);
        e.AddEventHandler(target, Delegate.CreateDelegate(e.EventHandlerType!, relay, typeof(FnsEventRelay).GetMethod(nameof(FnsEventRelay.Handle))!));
    }

    /// <summary>The overload of <paramref name="name"/> with the fewest parameters that accepts <paramref name="args"/>.</summary>
    private static MethodInfo Pick(MethodInfo[] candidates, bool generic, object?[] args, Type owner, string name)
    {
        string plain = generic ? name.Substring(0, name.Length - 3) : name;
        MethodInfo? best = null;
        foreach (MethodInfo m in candidates)
        {
            if (m.Name != plain || m.IsGenericMethodDefinition != generic || (generic && m.GetGenericArguments().Length != 1))
                continue;

            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length < args.Length || (best != null && ps.Length >= best.GetParameters().Length))
                continue;

            bool fits = true;
            for (int i = 0; i < ps.Length && fits; i++)
                fits = i < args.Length ? Accepts(ps[i].ParameterType, args[i]) || (generic && ps[i].ParameterType.ContainsGenericParameters) : ps[i].HasDefaultValue;

            if (fits)
                best = m;
        }

        return best ?? throw new MissingMemberException(owner.Name, name);
    }

    private static bool Accepts(Type parameter, object? arg)
    {
        Type? inner = Nullable.GetUnderlyingType(parameter);
        if (arg == null)
            return !parameter.IsValueType || inner != null;

        return parameter.IsInstanceOfType(arg) || (inner != null && inner.IsInstanceOfType(arg));
    }

    private static object? Default(ParameterInfo p)
    {
        object? raw = p.HasDefaultValue ? p.RawDefaultValue : null;
        if (p.ParameterType.IsEnum)
            return Enum.ToObject(p.ParameterType, raw ?? 0);

        if (raw == null && p.ParameterType.IsValueType && Nullable.GetUnderlyingType(p.ParameterType) == null)
            return Activator.CreateInstance(p.ParameterType);

        return raw;
    }
}

/// <summary>Turns an EventHandler-shaped event into an Action (bound with relaxed parameter types).</summary>
public sealed class FnsEventRelay
{
    private readonly Action<object?, EventArgs> _handler;

    /// <summary>A relay to <paramref name="handler"/>.</summary>
    public FnsEventRelay(Action<object?, EventArgs> handler)
    {
        _handler = handler;
    }

    /// <summary>The bound handler.</summary>
    public void Handle(object? sender, EventArgs e)
    {
        try
        {
            _handler(sender, e);
        }
        catch (Exception ex)
        {
            FnsUi.Session.LogOnce("event:" + ex.GetType().Name, "UI event fault " + ex.GetType().Name + ": " + ex.Message);
        }
    }
}
