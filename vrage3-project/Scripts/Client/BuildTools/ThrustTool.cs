// FNS Build Tools (vanilla mod): thrust balance. Port of the plugin's ClientPlugin/ThrustController.cs: per thrust direction
// (as the game assigns it: block orientation × definition ThrustDirection) the total rated thrust and how far its centre
// of thrust sits off the centre of mass (ThrustBalance, game-free, in Shared/Analysis.cs). This grid only. Read-only.
#nullable enable
using System;
using System.Collections.Generic;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace Farvane.BuildTools.Mod;

/// <summary>Thrust balance report for the target grid.</summary>
internal static class ThrustTool
{
    public static string Report()
    {
        GridRef grid = BtGame.RequireTarget();
        if (grid.Mass() is not { } mass)
            throw new InvalidOperationException("Thrust balance needs a ship (static grids have no center of mass)");

        Type thrusterType = Rf.TypeOf("Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement.ThrusterComponent", BtGame.Sim);
        var thrusters = new List<(int, double, double, double, double)>();
        foreach (object block in grid.Blocks())
        {
            if (Rf.TryGetValue(block, "Entity") is not Entity entity)
                continue;

            object? thruster = Rf.Component(entity, thrusterType);
            object? definition = Rf.TryGetValue(thruster, "Definition");
            if (thruster == null || definition == null || Rf.TryGetValue(definition, "ThrustDirection") is not Base6Directions.Direction local)
                continue;

            object? orientation = Rf.TryGetValue(block, "BlockOrientation");
            if (orientation == null || Rf.Call(orientation, "TransformDirection", local) is not Base6Directions.Direction direction)
                continue;

            double power = Convert.ToDouble(Rf.TryGetValue(definition, "ThrustPower") ?? 0.0);
            BoundingBoxI box = BtGame.Aabb(block);
            thrusters.Add(((int)direction, power, (box.Min.X + box.Max.X) * 0.125, (box.Min.Y + box.Max.Y) * 0.125, (box.Min.Z + box.Max.Z) * 0.125));
        }

        if (thrusters.Count == 0)
            throw new InvalidOperationException("No thrusters on this grid");

        var axes = new (double, double, double)[6];
        var names = new string[6];
        for (int d = 0; d < 6; d++)
        {
            Vector3I v = Base6Directions.GetIntVector((Base6Directions.Direction)d);
            axes[d] = (v.X, v.Y, v.Z);
            names[d] = ((Base6Directions.Direction)d).ToString();
        }

        Vector3 com = mass.CenterOfMass;
        IReadOnlyList<ThrustGroup> groups = ThrustBalance.Compute(thrusters, (com.X, com.Y, com.Z), axes, names);
        var lines = new List<string>();
        foreach (ThrustGroup group in groups)
        {
            lines.Add(group.Direction + ": " + ThrustBalance.Force(group.ForceNewtons) + " from " + group.Count + " thruster" + (group.Count == 1 ? string.Empty : "s") +
                (group.OffsetMeters < 0.05 ? ", balanced" : string.Format(System.Globalization.CultureInfo.InvariantCulture, ", pushes {0:0.00} m beside the center of mass, so the ship turns", group.OffsetMeters)));
        }

        return string.Join(Environment.NewLine, lines);
    }
}
