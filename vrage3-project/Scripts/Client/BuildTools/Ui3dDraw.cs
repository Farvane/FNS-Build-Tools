// FNS Build Tools (vanilla mod): world-space lines, boxes and labels through the game's UI3D session component
// (Game2.Client, reached by reflection). The plugin drew from a Harmony postfix on the block placer's per-frame draw, so
// its outlines showed only while a block was equipped. UI3D accepts draws only between its UpdateJob (after the camera
// update) and its RenderJob (after RenderSubmissionBegin): the component's _readyForDrawing flag marks that window, and
// drawing outside it asserts. A mod cannot order a job after a Game2 group. Measured in SE2 4.1.1.97 (2026-12-14): a job
// after RenderSubmissionBegin is inside the window on every frame (458 of 458), while the kit tick and a job before
// RenderSubmissionBegin never are. So the draw job runs after RenderSubmissionBegin and checks the flag each frame; the
// kit tick only counts frames.
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Fns.ModUi;
using Keen.VRage.Core.Game.GameSystems.ManagedWorldAreas;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Systems;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Job group just after render submission begins.</summary>
[After(typeof(RenderSubmissionBegin))]
public class BtDrawAfter : JobGroup
{
}

/// <summary>The draw job (once per client frame, main thread).</summary>
public static partial class BtDrawHook
{
    [BtDrawAfter]
    [MustHave(typeof(ClientManagedWorldAreaSessionComponent))]
    private static void After(ClientManagedWorldAreaSessionComponent area) => Ui3dDraw.Session.FromHook(2);
}

/// <summary>The draw service (one per mod session; the KN023 singleton).</summary>
internal sealed class Ui3dDraw
{
    public static readonly Ui3dDraw Session = new Ui3dDraw();

    private static readonly string[] HookNames = { "kit tick", "unused", "after submission" };

    private readonly long[] _seen = new long[3];
    private readonly long[] _ready = new long[3];
    private readonly List<Action<Ui3dDraw>> _drawers = new List<Action<Ui3dDraw>>();
    private object? _ui3d;
    private Session? _session;
    private FieldInfo? _readyField;
    private MethodInfo? _line;
    private MethodInfo? _outline;
    private MethodInfo? _text;
    private object? _depthBoth;
    private long _frame;
    private long _drawnFrame = -1;
    private string? _failure;

    private Ui3dDraw()
    {
    }

    /// <summary>Why drawing is off, or null.</summary>
    public string? Failure => _failure;

    /// <summary>Frames drawn so far (self-test).</summary>
    public long FramesDrawn { get; private set; }

    /// <summary>Adds a per-frame drawer; it runs only inside UI3D's draw window and must never throw.</summary>
    public void Add(Action<Ui3dDraw> drawer)
    {
        if (!_drawers.Contains(drawer))
            _drawers.Add(drawer);
    }

    public void Remove(Action<Ui3dDraw> drawer) => _drawers.Remove(drawer);

    /// <summary>Readiness per hook point ("kit tick 0/500, ..."), for the log and the self-test.</summary>
    public string Stats()
    {
        var parts = new List<string>();
        for (int i = 0; i < 3; i++)
            if (_seen[i] > 0)
                parts.Add(HookNames[i] + " " + _ready[i] + "/" + _seen[i]);

        return string.Join(", ", parts);
    }

    /// <summary>Called by the app's kit tick, once per frame.</summary>
    public void FromKitTick()
    {
        _frame++;
        FromHook(0);
    }

    internal void FromHook(int hook)
    {
        try
        {
            Session? session = FnsUi.Session.GameSession;
            if (session == null)
                return;

            if (!ReferenceEquals(session, _session))
            {
                _session = session;
                _ui3d = null;
            }

            if (_ui3d == null && !Resolve(session))
                return;

            _seen[hook]++;
            if (_readyField!.GetValue(_ui3d) is not true)
                return;

            _ready[hook]++;
            if (_drawnFrame == _frame || _drawers.Count == 0 || _failure != null)
                return;

            _drawnFrame = _frame;
            FramesDrawn++;
            for (int i = _drawers.Count - 1; i >= 0; i--)
            {
                try
                {
                    _drawers[i](this);
                }
                catch (Exception error)
                {
                    // One broken overlay stops alone; the others keep drawing.
                    FnsUi.Session.LogOnce("ui3d-drawer:" + _drawers[i].Method.DeclaringType?.Name, "overlay drawing stopped: " + error);
                    _drawers.RemoveAt(i);
                }
            }
        }
        catch (Exception error)
        {
            _failure ??= "Outlines unavailable (" + error.GetType().Name + ": " + error.Message + ")";
            FnsUi.Session.LogOnce("ui3d-draw", _failure + " " + error);
        }
    }

    /// <summary>A line between two world points.</summary>
    public void Line(Vector3D a, Vector3D b, ColorSRGB color, float thickness = 2f) =>
        _line!.Invoke(null, new object?[] { _ui3d, a, color, b, color, thickness, _depthBoth });

    /// <summary>A box outline (world-oriented box) with a fainter part behind geometry.</summary>
    public void Box(OrientedBoundingBoxD box, ColorSRGB color, float thickness, ColorSRGB behind) =>
        _outline!.Invoke(null, new object?[] { _ui3d, box, color, thickness, behind, 1f, 0.2f });

    /// <summary>A text label at a world point.</summary>
    public void Text(Vector3D at, string text, ColorSRGB color, float scale = 1f)
    {
        object?[] args = DefaultArgs(_text!);
        args[0] = at;
        args[1] = text;
        args[2] = color;
        args[3] = null;
        args[4] = scale;
        _text!.Invoke(_ui3d, args);
    }

    private bool Resolve(Session session)
    {
        Type uiType = Rf.TypeOf("Keen.Game2.Client.GameSystems.UI3D.UI3DSessionComponent", "Game2.Client");
        Type renderingType = Rf.TypeOf("Keen.Game2.Client.GameSystems.UI3D.UI3DDefaultRendering", "Game2.Client");
        _ui3d = Rf.SessionComponent(session, uiType);
        if (_ui3d == null)
            return false;

        _readyField = uiType.GetField("_readyForDrawing", Rf.Any) ?? throw new MissingMemberException(uiType.Name, "_readyForDrawing");
        Type depthType = uiType.GetNestedType("DepthBehavior") ?? throw new MissingMemberException(uiType.Name, "DepthBehavior");
        _depthBoth = Enum.Parse(depthType, "Both");
        foreach (MethodInfo m in renderingType.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            ParameterInfo[] ps = m.GetParameters();
            if (m.Name == "DrawLine" && ps.Length == 7 && ps[1].ParameterType == typeof(Vector3D) && ps[5].ParameterType == typeof(float))
                _line = m;
            else if (m.Name == "DrawSelectionOutline" && ps.Length == 7)
                _outline = m;
        }

        foreach (MethodInfo m in uiType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            if (m.Name == "AddText" && m.GetParameters().Length >= 5)
                _text = m;

        if (_line == null || _outline == null || _text == null)
            throw new MissingMemberException("UI3D", "DrawLine/DrawSelectionOutline/AddText");

        return true;
    }

    private static object?[] DefaultArgs(MethodInfo m)
    {
        ParameterInfo[] ps = m.GetParameters();
        var args = new object?[ps.Length];
        for (int i = 0; i < ps.Length; i++)
        {
            Type t = ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType()! : ps[i].ParameterType;
            if (ps[i].HasDefaultValue && ps[i].RawDefaultValue != null && ps[i].RawDefaultValue is not DBNull)
                args[i] = t.IsEnum ? Enum.ToObject(t, ps[i].RawDefaultValue!) : ps[i].RawDefaultValue;
            else
                args[i] = t.IsValueType && Nullable.GetUnderlyingType(t) == null ? Activator.CreateInstance(t) : null;
        }

        return args;
    }
}
