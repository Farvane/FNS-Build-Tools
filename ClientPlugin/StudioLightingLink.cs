using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace Farvane.BuildTools;

/// <summary>
/// Optional link to FNS Studio Lighting. Found by type name at runtime, so this plugin
/// has no assembly reference to it and works when it is not installed.
/// </summary>
internal static class StudioLightingLink
{
    private const string TypeName = "Farvane.StudioLighting.StudioLightingBridge";

    private static Type? BridgeType => AccessTools.TypeByName(TypeName);

    internal static bool Installed =>
        BridgeType is { } type && AccessTools.Property(type, "Enabled") is not null && AccessTools.Method(type, "Toggle") is not null;

    internal static bool Enabled =>
        (bool)(AccessTools.Property(BridgeType!, "Enabled")!.GetValue(null) ?? false);

    /// <summary>Studio Lighting 1.1+ exposes presets; 1.0 has only the on/off switch.</summary>
    internal static bool PresetsAvailable =>
        Installed && AccessTools.Property(BridgeType!, "PresetNames") is not null && AccessTools.Method(BridgeType!, "ApplyPreset") is not null;

    /// <summary>Built-in presets first, then the player's saved ones. Empty without preset support.</summary>
    internal static IReadOnlyList<string> PresetNames =>
        PresetsAvailable ? (string[]?)AccessTools.Property(BridgeType!, "PresetNames")!.GetValue(null) ?? Array.Empty<string>() : Array.Empty<string>();

    /// <summary>Name of the preset in use, or null (custom values, or Studio Lighting 1.0).</summary>
    internal static string? ActivePreset =>
        Installed && AccessTools.Property(BridgeType!, "ActivePreset") is { } property ? property.GetValue(null) as string : null;

    /// <summary>Studio Lighting 1.2+ flips between two chosen presets.</summary>
    internal static bool CompareAvailable => Installed && AccessTools.Method(BridgeType!, "ToggleCompare") is not null;

    internal static string ToggleCompare()
    {
        if (!CompareAvailable) throw new InvalidOperationException("This FNS Studio Lighting version has no A/B compare.");
        return Call("ToggleCompare", null) ?? "Compare toggled.";
    }

    /// <summary>Loads a preset and turns studio lighting on; returns its status text.</summary>
    internal static string ApplyPreset(string name)
    {
        if (!PresetsAvailable) throw new InvalidOperationException("This FNS Studio Lighting version has no presets.");
        return Call("ApplyPreset", new object[] { name }) ?? name;
    }

    /// <summary>Toggles studio lighting; returns its status text. Failures become InvalidOperationException for the UI.</summary>
    internal static string Toggle()
    {
        if (!Installed) throw new InvalidOperationException("FNS Studio Lighting is not installed.");
        return Call("Toggle", null) ?? "Studio lighting toggled.";
    }

    private static string? Call(string method, object[]? args)
    {
        try
        {
            return (string?)AccessTools.Method(BridgeType!, method)!.Invoke(null, args);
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
