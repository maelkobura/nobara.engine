// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Entity;
using Nobara.Save.Tests.Schemas;

namespace Nobara.Save.Tests.Samples;

// The sample of the guide on persistent components that references another
// entity: the leash of an animal, tied to a fence post.

/// <summary>The entity that holds an animal on a leash.</summary>
public struct Leash
{
    /// <summary>The entity the leash is tied to, or the null entity.</summary>
    public EntityId Target;
}

/// <summary>Converts <see cref="Leash"/> to its message, <c>LeashRecord</c>, and back.</summary>
public sealed class LeashConverter : IComponentConverter<Leash, LeashRecord>
{
    /// <inheritdoc/>
    public LeashRecord Write(in Leash value, PersistentReferences references) =>
        new() { Target = references.GetId(value.Target) };

    /// <inheritdoc/>
    public Leash Read(LeashRecord message, in Leash current, uint version, PersistentReferences references) =>
        new() { Target = references.Resolve(message.Target) };
}
