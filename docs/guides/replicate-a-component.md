# Replicate a component

This guide replicates the tractors of a fictional farming game: every player
near a tractor sees it move and sees its fuel, only its driver sees its cargo,
and a tractor parked in a barn is hidden from the other players. The code
excerpts come from
`src/nNetwork/Nobara.Network.Entities.Tests/Samples/TractorReplication.cs`,
which the tests of nNetwork.Entities compile and run with a server and two
clients.

Prerequisites:

- a module with a dependency on `nobara.network.entities`, declared on both
  sides, so that client and server mark the same components;
- an entity definition the client knows, since it creates its copy of the
  entity from it;
- the components as [serializable structs](make-a-type-serializable.md).

## 1. Write the components that travel

A component that travels is a serializable struct. Its encodings bound what
it costs on the wire:

```csharp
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
```

The position of the tractor needs nothing: nNetwork.Entities replicates the
`WorldTransform` of nEntity itself.

## 2. Mark them on both sides

Register the components with nEntity, then mark those that travel, while the
module initializes, on the client and on the server alike:

```csharp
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
```

`ReplicationMode.Delta` sends only the fields that changed since the state
the client acknowledged; `ReplicationMode.Full` sends the whole component
whenever a field changes, which suits a small component. A component that is
not marked stays on its side.

## 3. Replicate an entity

On the server, create the entity as usual, then replicate it with the
definition the client creates it from and, if a player controls it, their
connection:

```csharp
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
```

From then on, the server writes the components as usual: each tick, the
extension sends what changed to every client whose area of interest holds the
tractor. A client creates the tractor when it comes into its area and destroys
it when it leaves; the driver sees it wherever its area is in the same
dimension. On a client, `ReplicatedEntity.OwnedLocally` tells the driver's
copy apart, and `TryGetEntity` finds the copy of a `NetworkEntityId`.

When the budget of a client is short, the entities that matter more can go
first:

```csharp
// On the server: tractors gain priority four times as fast as other entities when the budget of a client is short.
public void MakeTractorsImportant(string definitionId) => _network.SetImportance(definitionId, 4);
```

## 4. Hide an entity from some players

A visibility filter hides entities from clients that would otherwise see
them. It declares the components it reads, which development mode checks:

```csharp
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
```

A filter runs each tick for each entity and each client that would see it:
keep it to a few reads. The driver sees their tractor whatever the filters
say. Dispose the handle to remove the filter.

## 5. Check what travels

`TryGetStatistics` gives, on the server, what each client received: the bytes
of the snapshots, the states sent and those that waited for lack of budget,
and how far behind the client is. On the client, `TryGetReceiveStatistics`
gives what arrived. `networkentities.budget` sets the budget of each client,
and `networkentities.interpolationDelay` how far in the past a client shows
the entities it does not drive; see [the nNetwork module
sheet](../../src/nNetwork/README.md#entity-replication).
