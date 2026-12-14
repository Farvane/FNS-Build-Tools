// FNS mod UI kit: screens. The game's ScreenView and InputExclusiveScreenViewModel (VRage.UI) are abstract with no
// abstract members; empty subclasses are emitted at run time (once per mod) and opened with
// SharedUIComponent.CreateScreen<T>(viewModel, showCursor: true, layer). FnsScreen fills the view with the standard FNS
// layout (docs/UI_STANDARDS.md section 3): backdrop, panel, title with the accent rule, body, feedback line, Close.
#nullable enable
using System;
using System.Reflection;
using System.Reflection.Emit;

namespace Fns.ModUi;

/// <summary>Opens game screens whose content the kit builds.</summary>
public sealed class FnsScreenHost
{
    /// <summary>This mod's screen host.</summary>
    public static readonly FnsScreenHost Session = new FnsScreenHost();

    private Type? _viewType;
    private Type? _modelType;

    private FnsScreenHost()
    {
    }

    /// <summary>
    /// Opens an empty game screen (input exclusive, cursor on) and returns its view and handle. <paramref name="top"/>
    /// opens it on the game's Top layer, above the stock quick menus (they open there too); default Normal.
    /// </summary>
    public (object View, IDisposable Handle)? Open(FnsUi ui, bool top = false)
    {
        object? shared = ui.SharedUi();
        if (shared == null)
        {
            ui.LogOnce("screen-ui", "screen: SharedUIComponent not reachable");
            return null;
        }

        EnsureTypes();
        object model = Activator.CreateInstance(_modelType!)!;
        MethodInfo? generic = null;
        foreach (MethodInfo m in shared.GetType().GetMethods())
            if (m.Name == "CreateScreen" && m.IsGenericMethodDefinition)
                generic = m;

        if (generic == null)
            throw new MissingMemberException("SharedUIComponent", "CreateScreen<T>");

        MethodInfo create = generic.MakeGenericMethod(_viewType!);
        object? handle = top
            ? FnsReflect.Invoke(create, shared, model, true, Layer("Top"))
            : FnsReflect.Invoke(create, shared, model, true);
        object? view = FindView(handle) ?? FnsReflect.Call(shared, "TryGetTopScreen");
        if (handle is not IDisposable disposable || view == null || view.GetType() != _viewType)
        {
            ui.LogOnce("screen-view", "screen: opened, but its view was not found");
            (handle as IDisposable)?.Dispose();
            return null;
        }

        return (view, disposable);
    }

    private static object Layer(string name) =>
        System.Enum.Parse(FnsReflect.Type("Keen.VRage.UI.Screens.ScreenLayer", "VRage.UI"), name);

    private void EnsureTypes()
    {
        if (_viewType != null)
            return;

        string name = typeof(FnsScreenHost).Assembly.GetName().Name + ".FnsModUiDynamic";
        ModuleBuilder module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name.Replace(' ', '_')), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("FnsModUiDynamic");

        TypeBuilder view = module.DefineType("FnsScreenView", TypeAttributes.Public | TypeAttributes.Class,
            FnsReflect.Type("Keen.VRage.UI.Screens.ScreenView", "VRage.UI"));
        view.DefineDefaultConstructor(MethodAttributes.Public);

        Type modelBase = FnsReflect.Type("Keen.VRage.UI.Screens.InputExclusiveScreenViewModel", "VRage.UI");
        ConstructorInfo? baseCtor = null;
        foreach (ConstructorInfo c in modelBase.GetConstructors(FnsReflect.Any))
            if (baseCtor == null || c.GetParameters().Length < baseCtor.GetParameters().Length)
                baseCtor = c;

        if (baseCtor == null)
            throw new MissingMemberException(modelBase.Name, ".ctor");
        TypeBuilder model = module.DefineType("FnsScreenViewModel", TypeAttributes.Public | TypeAttributes.Class, modelBase);
        ILGenerator il = model.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        foreach (ParameterInfo _ in baseCtor.GetParameters())
            il.Emit(OpCodes.Ldnull); // IViewModelFactory? factory = null

        il.Emit(OpCodes.Call, baseCtor);
        il.Emit(OpCodes.Ret);

        _viewType = view.CreateType();
        _modelType = model.CreateType();
    }

    private static object? FindView(object? handle)
    {
        if (handle == null)
            return null;

        Type viewType = FnsReflect.Type("Keen.VRage.UI.Screens.ScreenView", "VRage.UI");
        foreach (PropertyInfo p in handle.GetType().GetProperties(FnsReflect.Any))
            if (viewType.IsAssignableFrom(p.PropertyType) && p.GetIndexParameters().Length == 0 && p.GetValue(handle) is { } v)
                return v;

        foreach (FieldInfo f in handle.GetType().GetFields(FnsReflect.Any))
            if (viewType.IsAssignableFrom(f.FieldType) && f.GetValue(handle) is { } v)
                return v;

        return null;
    }
}

/// <summary>A standard FNS screen: title, accent rule, body, feedback line and Close; Esc closes it.</summary>
public sealed class FnsScreen : IFnsClosable
{
    private readonly FnsUi _ui;
    private readonly object _body;
    private readonly object _feedback;
    private IDisposable? _handle;

    private FnsScreen(FnsUi ui, object body, object feedback)
    {
        _ui = ui;
        _body = body;
        _feedback = feedback;
    }

    /// <summary>True until closed.</summary>
    public bool IsOpen => _handle != null;

    /// <summary>The body stack: add controls with FnsAvalonia.Add.</summary>
    public object Body => _body;

    /// <summary>
    /// Opens a screen titled "<c>tool</c> - <paramref name="screen"/>" (or just the tool name). <paramref name="top"/>
    /// puts it on the Top layer, for a screen opened from a stock quick menu that stays open behind it.
    /// </summary>
    public static FnsScreen? Open(FnsUi ui, string? screen, Action<FnsScreen> build, bool top = false)
    {
        (object View, IDisposable Handle)? opened = FnsScreenHost.Session.Open(ui, top);
        if (opened == null)
            return null;

        string title = (ui.App?.Name ?? "FNS") + (string.IsNullOrEmpty(screen) ? string.Empty : " - " + screen);
        object body = FnsAvalonia.Stack();
        object feedback = FnsAvalonia.Hint(string.Empty);
        var result = new FnsScreen(ui, body, feedback) { _handle = opened.Value.Handle };

        object close = FnsAvalonia.Button("Close", result.Close, 120);
        object buttons = FnsAvalonia.Row(close);
        FnsAvalonia.Align(buttons, "Right");

        object rule = FnsAvalonia.Control("Controls.Border");
        FnsReflect.Set(rule, "Height", 2.0);
        FnsReflect.Set(rule, "Background", FnsAvalonia.Brush(FnsTokens.Accent));
        FnsReflect.Set(rule, "Margin", FnsAvalonia.Thickness(0, 0, 0, FnsTokens.Spacing));

        object stack = FnsAvalonia.Stack(FnsAvalonia.Text(title, FnsTokens.TitleSize), rule, body, feedback, buttons);
        FnsReflect.Set(stack, "MinWidth", 420.0);

        object panel = FnsAvalonia.Control("Controls.Border");
        FnsReflect.Set(panel, "Background", FnsAvalonia.Brush(FnsTokens.Panel));
        FnsReflect.Set(panel, "BorderBrush", FnsAvalonia.Brush(FnsTokens.PanelBorder));
        FnsReflect.Set(panel, "BorderThickness", FnsAvalonia.Thickness(1));
        FnsReflect.Set(panel, "CornerRadius", FnsReflect.New(FnsReflect.Avalonia("Avalonia.CornerRadius"), FnsTokens.CornerRadius));
        FnsReflect.Set(panel, "Padding", FnsAvalonia.Thickness(FnsTokens.Padding));
        FnsAvalonia.Align(panel, "Center", "Center");
        FnsReflect.Set(panel, "Child", stack);

        object backdrop = FnsAvalonia.Control("Controls.Grid");
        FnsReflect.Set(backdrop, "Background", FnsAvalonia.Brush(FnsTokens.Backdrop));
        FnsAvalonia.Add(backdrop, panel);
        FnsReflect.Set(opened.Value.View, "Content", backdrop);

        ui.Opened(result);
        build(result);
        return result;
    }

    /// <summary>Sets the feedback line ("Working…", then the result).</summary>
    public void Feedback(string text, string color = FnsTokens.TextSecondary)
    {
        FnsReflect.Set(_feedback, "Text", text);
        FnsReflect.Set(_feedback, "Foreground", FnsAvalonia.Brush(color));
    }

    /// <inheritdoc/>
    public void Close()
    {
        IDisposable? handle = _handle;
        _handle = null;
        _ui.Closed(this);
        handle?.Dispose();
    }
}
