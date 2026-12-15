// FNS mod UI kit: Avalonia control builders by reflection, with the FNS tokens applied. Every method returns the
// control as object; pass those objects back into these helpers. UI thread only.
#nullable enable
using System;

namespace Fns.ModUi;

/// <summary>Builds Avalonia controls without a compile-time reference to Avalonia.</summary>
public static class FnsAvalonia
{
    /// <summary>A brush from "#RRGGBB" or "#AARRGGBB".</summary>
    public static object Brush(string color) =>
        FnsReflect.CallStatic(FnsReflect.Avalonia("Avalonia.Media.Brush"), "Parse", color)!;

    /// <summary>A uniform Thickness.</summary>
    public static object Thickness(double all) => FnsReflect.New(FnsReflect.Avalonia("Avalonia.Thickness"), all);

    /// <summary>A Thickness per side.</summary>
    public static object Thickness(double left, double top, double right, double bottom) =>
        FnsReflect.New(FnsReflect.Avalonia("Avalonia.Thickness"), left, top, right, bottom);

    /// <summary>An Avalonia enum value: Enum("Layout.HorizontalAlignment", "Center").</summary>
    public static object Enum(string type, string value) =>
        System.Enum.Parse(FnsReflect.Avalonia("Avalonia." + type), value);

    /// <summary>A new control of an Avalonia type: Control("Controls.StackPanel").</summary>
    public static object Control(string type) => FnsReflect.New(FnsReflect.Avalonia("Avalonia." + type));

    /// <summary>Text in the body style (or the given size and colour).</summary>
    public static object Text(string text, double size = FnsTokens.BodySize, string color = FnsTokens.TextPrimary)
    {
        object block = Control("Controls.TextBlock");
        FnsReflect.Set(block, "Text", text);
        FnsReflect.Set(block, "FontSize", size);
        FnsReflect.Set(block, "Foreground", Brush(color));
        FnsReflect.Set(block, "TextWrapping", Enum("Media.TextWrapping", "Wrap"));
        return block;
    }

    /// <summary>A section heading (21 px).</summary>
    public static object Heading(string text) => Text(text, FnsTokens.HeadingSize);

    /// <summary>A hint line (secondary text).</summary>
    public static object Hint(string text) => Text(text, FnsTokens.BodySize, FnsTokens.TextSecondary);

    /// <summary>A button that runs <paramref name="run"/> (sentence-case label).</summary>
    public static object Button(string label, Action run, double minWidth = 0)
    {
        object button = Control("Controls.Button");
        FnsReflect.Set(button, "Content", label);
        FnsReflect.Set(button, "FontSize", FnsTokens.BodySize);
        if (minWidth > 0)
            FnsReflect.Set(button, "MinWidth", minWidth);

        FnsReflect.On(button, "Click", (_, _) => run());
        return button;
    }

    /// <summary>Enables or disables a control (the theme dims it); say why next to it.</summary>
    public static void SetEnabled(object control, bool enabled) => FnsReflect.Set(control, "IsEnabled", enabled);

    /// <summary>A text box in the body style; <paramref name="hint"/> shows while it is empty.</summary>
    public static object Input(string hint = "", int maxLength = 0, double width = 0)
    {
        object box = Control("Controls.TextBox");
        FnsReflect.Set(box, "FontSize", FnsTokens.BodySize);
        FnsReflect.Set(box, "Foreground", Brush(FnsTokens.InputText));
        if (hint.Length > 0)
        {
            string property = box.GetType().GetProperty("PlaceholderText") != null ? "PlaceholderText" : "Watermark";
            FnsReflect.Set(box, property, hint);
        }

        if (maxLength > 0)
            FnsReflect.Set(box, "MaxLength", maxLength);

        if (width > 0)
            FnsReflect.Set(box, "Width", width);

        return box;
    }

    /// <summary>The text of a text box or text block ("" when empty).</summary>
    public static string TextOf(object control) => FnsReflect.Get(control, "Text") as string ?? string.Empty;

    /// <summary>Sets the text of a text box or text block.</summary>
    public static void SetText(object control, string text) => FnsReflect.Set(control, "Text", text);

    /// <summary>Runs <paramref name="run"/> whenever a text box's text changes (typing or SetText).</summary>
    public static void OnTextChanged(object box, Action run) => FnsReflect.On(box, "TextChanged", (_, _) => run());

    /// <summary>Runs <paramref name="run"/> when Enter is pressed in <paramref name="control"/> (the key is consumed).</summary>
    public static void OnEnter(object control, Action run)
    {
        object enter = Enum("Input.Key", "Enter");
        FnsReflect.On(control, "KeyDown", (_, e) =>
        {
            if (!Equals(FnsReflect.Get(e, "Key"), enter))
                return;

            FnsReflect.Set(e, "Handled", true);
            run();
        });
    }

    /// <summary>
    /// Gives <paramref name="control"/> keyboard focus once it is on screen (posted to the UI thread, after layout),
    /// selecting a text box's text so typing replaces it.
    /// </summary>
    public static void FocusWhenShown(object control) =>
        FnsReflect.On(control, "AttachedToVisualTree", (_, _) => Post(() =>
        {
            FnsReflect.Call(control, "Focus");
            if (control.GetType().GetMethod("SelectAll", Type.EmptyTypes) is { } selectAll)
                selectAll.Invoke(control, null);
        }));

    /// <summary>Runs <paramref name="run"/> later on the UI thread (Dispatcher.UIThread.Post, Normal priority).</summary>
    public static void Post(Action run)
    {
        Type dispatcherType = FnsReflect.Avalonia("Avalonia.Threading.Dispatcher");
        object dispatcher = dispatcherType.GetProperty("UIThread")?.GetValue(null)
            ?? throw new MissingMemberException(dispatcherType.Name, "UIThread");
        Type priorityType = FnsReflect.Avalonia("Avalonia.Threading.DispatcherPriority");
        object priority = priorityType.IsEnum
            ? System.Enum.Parse(priorityType, "Normal")
            : (priorityType.GetField("Normal")?.GetValue(null) ?? priorityType.GetProperty("Normal")?.GetValue(null)
               ?? throw new MissingMemberException(priorityType.Name, "Normal"));
        Action guarded = () =>
        {
            try
            {
                run();
            }
            catch (Exception ex)
            {
                FnsUi.Session.LogOnce("post:" + ex.GetType().Name, "posted UI action failed " + ex.GetType().Name + ": " + ex.Message);
            }
        };

        FnsReflect.Call(dispatcher, "Post", guarded, priority);
    }

    /// <summary>A vertical stack with the standard spacing.</summary>
    public static object Stack(params object[] children) => Panel("Controls.StackPanel", false, children);

    /// <summary>A horizontal row with the standard spacing.</summary>
    public static object Row(params object[] children) => Panel("Controls.StackPanel", true, children);

    /// <summary>Adds <paramref name="child"/> to a panel's Children.</summary>
    public static void Add(object panel, object child)
    {
        object children = FnsReflect.Get(panel, "Children")!;
        foreach (System.Reflection.MethodInfo m in children.GetType().GetMethods())
        {
            if (m.Name == "Add" && m.GetParameters().Length == 1)
            {
                m.Invoke(children, new[] { child });
                return;
            }
        }

        throw new MissingMemberException(children.GetType().Name, "Add");
    }

    /// <summary>Removes every child of a panel.</summary>
    public static void Clear(object panel) => FnsReflect.Call(FnsReflect.Get(panel, "Children")!, "Clear");

    /// <summary>Sets a control's alignment ("Left", "Center", "Right", "Stretch"; "Top", "Bottom").</summary>
    public static void Align(object control, string? horizontal, string? vertical = null)
    {
        if (horizontal != null)
            FnsReflect.Set(control, "HorizontalAlignment", Enum("Layout.HorizontalAlignment", horizontal));

        if (vertical != null)
            FnsReflect.Set(control, "VerticalAlignment", Enum("Layout.VerticalAlignment", vertical));
    }

    private static object Panel(string type, bool horizontal, object[] children)
    {
        object panel = Control(type);
        FnsReflect.Set(panel, "Spacing", FnsTokens.Spacing);
        if (horizontal)
            FnsReflect.Set(panel, "Orientation", Enum("Layout.Orientation", "Horizontal"));

        foreach (object child in children)
            Add(panel, child);

        return panel;
    }
}
