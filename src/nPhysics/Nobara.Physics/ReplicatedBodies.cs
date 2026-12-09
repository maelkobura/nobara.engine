// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;
using Nobara.Network.Entities;

namespace Nobara.Physics;

/// <summary>
/// The link to the replication of entities, an optional dependency: on a
/// client, the entities a server replicates carry a component, and nPhysics
/// makes their bodies kinematic, following the transform the replication
/// writes. Only this class names the types of the replication, so that they
/// load only when the dependency is there.
/// </summary>
[UsesOptionalDependency(ModuleId)]
internal static class ReplicatedBodies
{
    /// <summary>The identifier of the module that replicates entities.</summary>
    public const string ModuleId = "nobara.network.entities";

    /// <summary>Gets the component that marks a replicated entity.</summary>
    /// <param name="context">The context of nPhysics, once the replication initialized.</param>
    /// <returns>The component, untyped.</returns>
    public static ComponentType ResolveMarker(ModuleContext context) => context.Resolve<INetworkEntities>().Replicated.Untyped;
}
