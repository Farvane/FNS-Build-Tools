// FNS Build Tools (vanilla mod): symmetry planes. Port of the plugin's ClientPlugin/SymmetryController.cs actions: planes to
// the Center of Grid (CoG), to the Center of Room (CoR) around you, nudge, clear, plane presets and grid info. Planes are
// set with GridPlacementTarget.AddSymmetryPlane, the same replicated call vanilla's symmetry setup uses.
#nullable enable
using System;
using System.Globalization;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Symmetry plane actions on the target grid (UI thread).</summary>
internal static class SymmetryTools
{
    private const int MaxRoomCells = 4_000_000; // 0.25 m cells: ~62,500 m³

    public static readonly int[] All = { 0, 1, 2 };

    /// <summary>"Target grid: X 12.50 m ... · planes ..." or why there is no target.</summary>
    public static string Status()
    {
        try
        {
            GridRef grid = BtGame.RequireTarget();
            GridSpans spans = grid.Bounds();
            int?[] planes = grid.Planes();
            return grid.Name + "\n  " + GridMath.Describe('X', spans.X) + "\n  " + GridMath.Describe('Y', spans.Y) +
                   "\n  " + GridMath.Describe('Z', spans.Z) +
                   "\nCurrent planes: " + Plane('X', planes[0]) + " · " + Plane('Y', planes[1]) + " · " + Plane('Z', planes[2]);
        }
        catch (InvalidOperationException error)
        {
            return error.Message;
        }
    }

    /// <summary>Sets the requested axes (0 = X, 1 = Y, 2 = Z) to the Center of Grid.</summary>
    public static string ToCenterOfGrid(params int[] axes)
    {
        GridRef grid = BtGame.RequireTarget();
        GridSpans spans = grid.Bounds();
        foreach (int axis in axes)
            grid.SetPlane(axis, spans.Get(axis).PlaneDistance);

        return "Symmetry set to the grid center on " + Names(axes) + ". Turn on symmetry mode in the block placer to see the planes.";
    }

    /// <summary>
    /// Sets symmetry to the Center of Room: the bounding box of the empty space (6-connected, 0.25 m cells) around you
    /// inside the target grid. <paramref name="corridor"/> sets only the axes across the room's longest span.
    /// </summary>
    public static string ToCenterOfRoom(bool corridor)
    {
        GridRef grid = BtGame.RequireTarget();
        Vector3I cell = BtGame.PlayerCell(grid);
        GridSpans bounds = grid.Bounds();
        Func<int, int, int, bool> empty = grid.EmptyTest();
        RoomResult room = RoomFill.Fill((cell.X, cell.Y, cell.Z), (bounds.X.Min, bounds.Y.Min, bounds.Z.Min),
            (bounds.X.Max, bounds.Y.Max, bounds.Z.Max), (x, y, z) => empty(x, y, z), MaxRoomCells);
        switch (room.Status)
        {
            case RoomStatus.Open:
                throw new InvalidOperationException("Not inside an enclosed room: the space around you connects to the outside of the grid");

            case RoomStatus.TooLarge:
                throw new InvalidOperationException("The room is too large to measure (over " + MaxRoomCells.ToString("N0", CultureInfo.InvariantCulture) + " cells)");

            case RoomStatus.StartBlocked:
                throw new InvalidOperationException("You appear to be inside blocks; step into the room and try again");
        }

        var spans = new GridSpans(room.X, room.Y, room.Z);
        int[] axes = corridor ? RoomFill.CorridorAxes(room) : All;
        foreach (int axis in axes)
            grid.SetPlane(axis, spans.Get(axis).PlaneDistance);

        return string.Format(CultureInfo.InvariantCulture, "Symmetry set to the room center on {0}. Room {1:0.00} × {2:0.00} × {3:0.00} m",
            Names(axes), room.X.Meters, room.Y.Meters, room.Z.Meters);
    }

    /// <summary>Moves the plane of the grid axis you look along by <paramref name="halfCells"/> half-cells (+ = away).</summary>
    public static string NudgeFacing(int halfCells)
    {
        GridRef grid = BtGame.RequireTarget();
        WorldTransform camera = BtGame.Camera() ?? throw new InvalidOperationException("Camera direction is unavailable");
        Vector3D forward = new Vector3D(Vector3.Transform(new Vector3(0, 0, -1), camera.Orientation));
        Vector3D local = WorldTransform.TransformDirectionInv(forward, grid.Transform);
        (int axis, int sign) = Nudge.FacingAxis(local.X, local.Y, local.Z);
        int? current = grid.Planes()[axis];
        if (current == null)
            throw new InvalidOperationException("You are facing along " + "XYZ"[axis] + ", which has no symmetry plane to nudge");

        int next = Nudge.Step(current.Value, sign * halfCells);
        grid.SetPlane(axis, next);
        return string.Format(CultureInfo.InvariantCulture, "{0} plane moved {1:+0.000;-0.000} m ({2})",
            "XYZ"[axis], halfCells * GridMath.CellSize / 2, GridMath.DescribePlane("XYZ"[axis], next));
    }

    public static string Clear(params int[] axes)
    {
        GridRef grid = BtGame.RequireTarget();
        foreach (int axis in axes)
            grid.ClearPlane(axis);

        return "Symmetry cleared on " + Names(axes) + ".";
    }

    /// <summary>Active plane distances per axis for the target grid (null = off).</summary>
    public static int?[] CurrentPlanes() => BtGame.RequireTarget().Planes();

    /// <summary>Sets every axis to the given plane (or removes it when null).</summary>
    public static void ApplyPlanes(int?[] planes)
    {
        GridRef grid = BtGame.RequireTarget();
        for (int axis = 0; axis < 3; axis++)
        {
            if (planes[axis] is { } d)
                grid.SetPlane(axis, d);
            else
                grid.ClearPlane(axis);
        }
    }

    /// <summary>Size, block count, attached grids, mass and the CoM offset from the CoG.</summary>
    public static string Info()
    {
        GridRef grid = BtGame.RequireTarget();
        GridSpans spans = grid.Bounds();
        int ship = grid.Ship().Count;
        string text = string.Format(CultureInfo.InvariantCulture, "{0}: {1:0.00} × {2:0.00} × {3:0.00} m, {4:N0} blocks{5}",
            grid.Name, spans.X.Meters, spans.Y.Meters, spans.Z.Meters, grid.BlockCount,
            ship > 1 ? ", " + (ship - 1) + " attached grid" + (ship == 2 ? string.Empty : "s") : string.Empty);
        if (grid.Mass() is { } mass)
        {
            Vector3 com = mass.CenterOfMass;
            double dx = com.X - spans.X.PlaneDistance * 0.125, dy = com.Y - spans.Y.PlaneDistance * 0.125, dz = com.Z - spans.Z.PlaneDistance * 0.125;
            text += string.Format(CultureInfo.InvariantCulture,
                "\nMass {0:N0} kg · CoM offset from CoG X {1:+0.00;-0.00;0.00} Y {2:+0.00;-0.00;0.00} Z {3:+0.00;-0.00;0.00} m",
                mass.Mass, dx, dy, dz);
        }
        else
        {
            text += "\nStatic grid: no mass data";
        }

        return text;
    }

    public static string Names(int[] axes)
    {
        var names = new string[axes.Length];
        for (int i = 0; i < axes.Length; i++)
            names[i] = "XYZ"[axes[i]].ToString();

        return string.Join("/", names);
    }

    private static string Plane(char axis, int? distance) => GridMath.DescribePlane(axis, distance ?? GridMath.DisabledPlane);
}
