namespace Farvane.BuildTools;

/// <summary>How an overlay wants a block model or armour sector drawn.</summary>
internal enum Look
{
    Normal,
    /// <summary>See-through at the overlay opacity.</summary>
    Ghost,
    /// <summary>Not drawn at all (section view).</summary>
    Hidden,
}
