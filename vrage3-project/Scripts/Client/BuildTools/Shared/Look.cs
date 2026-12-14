// Copied from the plugin's ClientPlugin/Look.cs (the master; game-free). Keep in sync: change the plugin first, then copy.
#nullable enable
namespace Farvane.BuildTools.Mod;

/// <summary>How an overlay wants a block model or armour sector drawn.</summary>
internal enum Look
{
    Normal,
    /// <summary>See-through at the overlay opacity.</summary>
    Ghost,
    /// <summary>Not drawn at all (section view).</summary>
    Hidden,
}
