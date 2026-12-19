// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Motion.Schemas;
using Nobara.Save;
using Nobara.Voxel;

namespace Nobara.Motion;

/// <summary>Saves the motion of each grid with it, and makes the grid a body again when it loads. Used only when nSave is active.</summary>
[UsesOptionalDependency(SaveModuleId)]
internal static class SavedMotion
{
    /// <summary>The identifier of nSave, an optional dependency.</summary>
    public const string SaveModuleId = "nobara.save";

    /// <summary>Registers the motion of the grids of a context in its saves.</summary>
    /// <param name="context">The context of Motion, which initializes.</param>
    /// <param name="motion">The grids that Motion moves.</param>
    public static void Add(ModuleContext context, MotionSystem motion) =>
        context.Resolve<ISaveParticipants>().AddToGrids(context, "motion", new Contributor(motion));

    private sealed class Contributor(MotionSystem motion) : IGridContributor<MotionRecord>
    {
        public MotionRecord? Capture(Grid grid)
        {
            if (!motion.TryGetSavedState(grid, out GridMotionState state, out float gravityScale)) return null;
            var record = new MotionRecord
            {
                Mode = state.Mode == GridMotionMode.Kinematic ? MotionMode.Kinematic : MotionMode.Dynamic,
                Frozen = state.IsFrozen,
                LinearX = state.LinearVelocity.X,
                LinearY = state.LinearVelocity.Y,
                LinearZ = state.LinearVelocity.Z,
                AngularX = state.AngularVelocity.X,
                AngularY = state.AngularVelocity.Y,
                AngularZ = state.AngularVelocity.Z,
            };
            if (gravityScale != 1) record.GravityScale = gravityScale;
            return record;
        }

        public void Load(Grid grid, MotionRecord message, uint version)
        {
            motion.Add(grid, message.Mode == MotionMode.Kinematic ? GridMotionMode.Kinematic : GridMotionMode.Dynamic);
            if (message.HasGravityScale && float.IsFinite(message.GravityScale)) motion.SetGravityScale(grid, message.GravityScale);
            if (message.Frozen)
            {
                motion.Freeze(grid);
                return;
            }

            motion.SetVelocity(grid, Finite(message.LinearX, message.LinearY, message.LinearZ), Finite(message.AngularX, message.AngularY, message.AngularZ));
        }

        // A save is data from outside: a velocity that is not finite is none.
        private static Vector3 Finite(float x, float y, float z)
        {
            var vector = new Vector3(x, y, z);
            return float.IsFinite(vector.LengthSquared()) ? vector : Vector3.Zero;
        }
    }
}
