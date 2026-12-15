// FNS mod UI kit: shared pieces (tokens, the app contract). Master copy: FNS-Dev-MCP kits/mod-ui/src.
// mod_ui_kit copies this folder into a mod's Scripts/Client/FnsModUi; never edit a mod's copy, edit the master.
// Builder-safe: compile-time references only to VRage and CoreLib (Keen's SDK Builder compiles Scripts/ without
// Game2); Game2, VRage.UI, VRage.Input and Avalonia are reached by reflection. Standard: docs/UI_STANDARDS.md.
#nullable enable
namespace Fns.ModUi;

/// <summary>
/// A scripted mod's UI entry point. The kit finds the one non-abstract implementation in the mod's Client assembly,
/// creates it with its parameterless constructor on the first client frame, calls <see cref="Start"/> once and then
/// <see cref="Tick"/> every client frame (on the UI thread).
/// </summary>
public interface IFnsModUiApp
{
    /// <summary>The tool's name as players know it (screen titles, toasts): "Build Tools".</summary>
    string Name { get; }

    /// <summary>Log prefix with a trailing space: "[FNS Build Tools] ".</summary>
    string LogPrefix { get; }

    /// <summary>Called once, on the first client frame with a session.</summary>
    void Start(FnsUi ui);

    /// <summary>Called every client frame after <see cref="Start"/>.</summary>
    void Tick(FnsUi ui);
}

/// <summary>Colours and sizes from docs/UI_STANDARDS.md (colour master: the FNS palette, Interfaces row).</summary>
public static class FnsTokens
{
    /// <summary>Full-screen dimming behind a screen or the radial.</summary>
    public const string Backdrop = "#A0000000";

    /// <summary>Screen and hub background.</summary>
    public const string Panel = "#171F27";

    /// <summary>1 px panel and wedge outlines.</summary>
    public const string PanelBorder = "#42525F";

    /// <summary>Radial wedge fill.</summary>
    public const string Wedge = "#23323E";

    /// <summary>Body text and icon strokes.</summary>
    public const string TextPrimary = "#C4D6E2";

    /// <summary>Hints (TextPrimary at 70 %).</summary>
    public const string TextSecondary = "#B3C4D6E2";

    /// <summary>Typed text in a text box: clearly brighter than the example text (the theme's own colours are nearly equal).</summary>
    public const string InputText = "#FFFFFF";

    /// <summary>The FNS accent (OPC Orange): the 2 px rule under a title, nothing else.</summary>
    public const string Accent = "#B54617";

    /// <summary>Navigation and sensor information; hover and focus.</summary>
    public const string Info = "#3584C4";

    /// <summary>Normal state; toggle ON dot.</summary>
    public const string Ok = "#42B77B";

    /// <summary>Caution.</summary>
    public const string Caution = "#E9BE42";

    /// <summary>Warning, refused or failed actions.</summary>
    public const string Warning = "#D84B42";

    /// <summary>Toggle OFF dot, disabled items.</summary>
    public const string Off = "#465664";

    /// <summary>Title text size.</summary>
    public const double TitleSize = 25;

    /// <summary>Section heading size.</summary>
    public const double HeadingSize = 21;

    /// <summary>Body text size.</summary>
    public const double BodySize = 19;

    /// <summary>Panel padding.</summary>
    public const double Padding = 30;

    /// <summary>Row spacing.</summary>
    public const double Spacing = 10;

    /// <summary>Panel corner radius.</summary>
    public const double CornerRadius = 6;

    /// <summary>Toast timeout in seconds.</summary>
    public const double ToastSeconds = 4;
}
