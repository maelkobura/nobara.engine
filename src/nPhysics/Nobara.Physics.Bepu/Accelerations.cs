// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using BepuPhysics;
using BepuUtilities;
using Nobara.Core;

namespace Nobara.Physics.Bepu;

/// <summary>
/// The accelerations that bodies get on top of the gravity of the world, by
/// the handle of the body. Written between the steps, and read by the threads
/// of the solver as they integrate the velocities, in each substep. While no
/// body has one, the integration does not look here.
/// </summary>
internal sealed class Accelerations
{
    private Vector3[] _linear = new Vector3[16];
    private Vector3[] _angular = new Vector3[16];

    /// <summary>Gets or sets the bodies of the simulation.</summary>
    public Bodies? Bodies { get; set; }

    /// <summary>Gets the number of bodies that have an acceleration.</summary>
    public int Count { get; private set; }

    /// <summary>Sets the acceleration of a body; zero for none.</summary>
    /// <param name="handle">The value of the handle of the body.</param>
    /// <param name="linear">The linear acceleration.</param>
    /// <param name="angular">The angular acceleration.</param>
    [HotPath]
    public void Set(int handle, Vector3 linear, Vector3 angular)
    {
        bool some = linear != Vector3.Zero || angular != Vector3.Zero;
        if (handle >= _linear.Length)
        {
            if (!some)
            {
                return;
            }

            int length = Math.Max(handle + 1, _linear.Length * 2);
            Array.Resize(ref _linear, length);
            Array.Resize(ref _angular, length);
        }

        bool had = _linear[handle] != Vector3.Zero || _angular[handle] != Vector3.Zero;
        Count += (some ? 1 : 0) - (had ? 1 : 0);
        _linear[handle] = linear;
        _angular[handle] = angular;
    }

    /// <summary>Adds the accelerations of a bundle of bodies to their velocities, over a substep.</summary>
    /// <param name="indices">The indices of the bodies in the active set; negative for an empty lane.</param>
    /// <param name="dt">The duration of the substep.</param>
    /// <param name="velocity">The velocities.</param>
    [HotPath]
    public void Integrate(Vector<int> indices, Vector<float> dt, ref BodyVelocityWide velocity)
    {
        ref BodySet active = ref Bodies!.ActiveSet;
        Vector3Wide linear = default;
        Vector3Wide angular = default;
        for (int lane = 0; lane < Vector<int>.Count; lane++)
        {
            int index = indices[lane];
            if ((uint)index >= (uint)active.Count)
            {
                continue;
            }

            int handle = active.IndexToHandle[index].Value;
            if (handle < _linear.Length)
            {
                Vector3Wide.WriteSlot(_linear[handle], lane, ref linear);
                Vector3Wide.WriteSlot(_angular[handle], lane, ref angular);
            }
        }

        velocity.Linear += linear * dt;
        velocity.Angular += angular * dt;
    }
}
