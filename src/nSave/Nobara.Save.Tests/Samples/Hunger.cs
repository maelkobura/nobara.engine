// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;
using Nobara.Save.Tests.Schemas;

namespace Nobara.Save.Tests.Samples;

// The sample of the guide on persistent components: a module of a farming
// game saves the hunger of its animals.

/// <summary>How hungry an animal is.</summary>
public struct Hunger
{
    /// <summary>From 0, fed, to 1, starving.</summary>
    public float Level;

    /// <summary>The meals eaten since it was born.</summary>
    public uint Meals;
}

/// <summary>Converts <see cref="Hunger"/> to its message, <c>HungerRecord</c>, and back.</summary>
public sealed class HungerConverter : IComponentConverter<Hunger, HungerRecord>
{
    /// <inheritdoc/>
    public HungerRecord Write(in Hunger value, PersistentReferences references) =>
        new() { Level = value.Level, Meals = value.Meals };

    /// <inheritdoc/>
    public Hunger Read(HungerRecord message, in Hunger current, uint version, PersistentReferences references) =>
        new() { Level = Math.Clamp(message.Level, 0, 1), Meals = message.Meals };
}

/// <summary>The part of the module of the sample that uses nSave, its optional dependency.</summary>
[UsesOptionalDependency("nobara.save")]
public sealed class FarmAnimals
{
    /// <summary>Gets the component, once the module initialized.</summary>
    public ComponentType<Hunger> Hunger { get; private set; }

    /// <summary>Registers the component, and marks it persistent on the server.</summary>
    /// <param name="context">The context of the module.</param>
    public void Initialize(ModuleContext context)
    {
        IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
        Hunger = worlds.RegisterComponent<Hunger>(context, "example.save.hunger");

        // nSave runs on servers only: a module that runs on both sides marks its components where nSave is.
        if (context.TryResolve(out IPersistentComponents? persistent))
        {
            persistent.Mark(context, Hunger, new HungerConverter());
        }
    }
}
