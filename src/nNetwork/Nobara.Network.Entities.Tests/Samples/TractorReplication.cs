// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities.Tests.Samples;

// The state of a tractor every player near it sees: its fuel and its speed.
[NetSerializable]
internal partial struct TractorEngine
{
    // From 0 to 200 liters, on the 8 bits that range needs.
    [NetRange(0, 200)]
    public int Fuel;

    // From 0 to 40 blocks per second, to 1/10 of a block per second.
    [NetQuantize(0f, 40f, 0.1f)]
    public float Speed;
}

// What the tractor carries, which only its driver sees.
[NetSerializable]
internal partial struct TractorCargo
{
    [NetVarInt]
    public int Bales;
}

// Whether the tractor is parked in a barn: known to the server only.
internal struct Parked
{
    public bool InBarn;
}

/// <summary>The replication of the tractors of a fictional farming game.</summary>
internal sealed class TractorReplication
{
    private INetworkEntities _network = null!;
    private IEntityWorlds _worlds = null!;

    public ComponentType<TractorEngine> Engine { get; private set; }

    public ComponentType<TractorCargo> Cargo { get; private set; }

    public ComponentType<Parked> Parked { get; private set; }

    // Called on both sides, while the module initializes.
    public void Initialize(ModuleContext context)
    {
        _worlds = context.Resolve<IEntityWorlds>();
        _network = context.Resolve<INetworkEntities>();
        Engine = _worlds.RegisterComponent<TractorEngine>(context, "example.game.tractorEngine");
        Cargo = _worlds.RegisterComponent<TractorCargo>(context, "example.game.tractorCargo");
        Parked = _worlds.RegisterComponent<Parked>(context, "example.game.parked");

        // In differences, to everyone who sees the tractor: the default.
        _network.Mark(context, Engine);

        // In full, to its driver only.
        _network.Mark(context, Cargo, new ComponentReplication
        {
            Mode = ReplicationMode.Full,
            Audience = ReplicationAudience.Owner,
        });

        // Parked is not marked: it never leaves the server.
    }

    // On the server: tractors gain priority four times as fast as other entities when the budget of a client is short.
    public void MakeTractorsImportant(string definitionId) => _network.SetImportance(definitionId, 4);

    // On the server, once the context started: a tractor in a barn is hidden from every player but its driver.
    public VisibilityFilterHandle HideParkedTractors(ModuleContext context)
    {
        // The filter reads Parked: it says so, and development mode checks it.
        return _network.AddVisibilityFilter(
            context,
            (client, dimension, entity) =>
                !_worlds.TryGet(dimension, out EntityWorld? world)
                || !world.Has(entity, Parked.Untyped)
                || !world.Read(entity, Parked).InBarn,
            [_worlds.GetComponent(Parked).Data]);
    }

    // On the server: creates a tractor and replicates it, driven by a player.
    public EntityId Spawn(EntityDefinition definition, WorldPosition position, NetworkConnection driver)
    {
        EntityWorld world = _worlds.TryGet(DimensionId.Default, out EntityWorld? found)
            ? found
            : throw new InvalidOperationException("The default dimension has no entity world.");
        EntityId tractor = world.Instantiate(definition);
        world.Set(tractor, _worlds.WorldTransform, WorldTransform.At(position));
        world.Add(tractor, Engine, new TractorEngine { Fuel = 120 });
        world.Add(tractor, Cargo, new TractorCargo());
        world.Add(tractor, Parked, new Parked());

        // The client creates the tractor from the same definition, then adds and fills its marked components.
        _network.Replicate(DimensionId.Default, tractor, definition, driver);
        return tractor;
    }
}
