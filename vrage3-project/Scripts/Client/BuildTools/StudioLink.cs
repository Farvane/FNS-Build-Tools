// FNS Build Tools (vanilla mod): the optional link to FNS Studio Lighting for the radial's Lighting sector. Port of the
// plugin's ClientPlugin/StudioLightingLink.cs. Looks for the Studio Lighting mod's bridge first, then the Pulsar plugin's,
// by type name at run time (no reference); absent means no Lighting sector.
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Farvane.BuildTools.Mod;

/// <summary>Studio Lighting's public bridge, found by name.</summary>
internal static class StudioLink
{
    private static readonly string[] BridgeNames =
    {
        "Farvane.StudioLighting.Mod.StudioLightingBridge",
        "Farvane.StudioLighting.StudioLightingBridge",
    };

    private static Type? Bridge()
    {
        foreach (string name in BridgeNames)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? type = assembly.GetType(name, false);
                // The mod's bridge says whether it runs (it stands down for the plugin); the plugin's always runs.
                if (type != null && (type.GetProperty("Running")?.GetValue(null) as bool? ?? true))
                    return type;
            }
        }

        return null;
    }

    public static bool Installed => Bridge() is { } t && t.GetProperty("Enabled") != null && t.GetMethod("Toggle") != null;

    public static bool Enabled => Bridge()?.GetProperty("Enabled")?.GetValue(null) is true;

    public static string? ActivePreset => Bridge()?.GetProperty("ActivePreset")?.GetValue(null) as string;

    public static bool CompareAvailable => Bridge()?.GetMethod("ToggleCompare") != null;

    public static IReadOnlyList<string> PresetNames =>
        Bridge()?.GetProperty("PresetNames")?.GetValue(null) as string[] ?? Array.Empty<string>();

    public static string Toggle() => Call("Toggle", null) ?? "Studio lighting toggled.";

    public static string ToggleCompare() => Call("ToggleCompare", null) ?? "Compare toggled.";

    public static string ApplyPreset(string name) => Call("ApplyPreset", new object[] { name }) ?? name;

    private static string? Call(string method, object[]? args)
    {
        Type bridge = Bridge() ?? throw new InvalidOperationException("FNS Studio Lighting is not running.");
        MethodInfo m = bridge.GetMethod(method) ?? throw new InvalidOperationException("This FNS Studio Lighting version has no " + method + ".");
        try
        {
            return m.Invoke(null, args) as string;
        }
        catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException inner)
        {
            throw new InvalidOperationException(inner.Message);
        }
        catch (TargetInvocationException error)
        {
            throw new InvalidOperationException("Studio lighting failed (" + (error.InnerException?.GetType().Name ?? "unknown") + ")");
        }
    }
}
