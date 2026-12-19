# Reference a saved entity

This guide makes the rider of a fictional farming game remember their horse,
from one session to the next, and call it back from a chunk that is not
loaded. The code excerpts come from
`src/nSave/Nobara.Save.Tests/Samples/Riders.cs`, and the message from
`Schemas/example.proto` of the same project, which the tests of nSave compile
and run.

Prerequisites:

- a module with a dependency on `nobara.save`;
- a [persistent component](make-a-component-persistent.md) that names another
  entity.

An `EntityId` is good for as long as the entity is in memory: the entity has
another one each time it loads. A [lazy
reference](../explanation/glossary.md#lazy-reference), `EntityReference`, holds
its [persistent id](../explanation/glossary.md#persistent-id) instead, and stays
good while the entity is away.

## 1. Hold a reference in the component

```csharp
public struct Rider
{
    public EntityReference Horse;
    public ChunkCoordinate Stable;
}
```

An `EntityReference` tells who the entity is, not where. nSave does not load
an entity because something names it: keep its place next to the reference
when the module must be able to load it.

## 2. Save it

The converter writes the persistent id, and reads it back with the
constructor:

```csharp
public RiderRecord Write(in Rider value, PersistentReferences references) =>
    new() { Horse = references.GetId(value.Horse), X = value.Stable.X, Y = value.Stable.Y, Z = value.Stable.Z };

public Rider Read(RiderRecord message, in Rider current, uint version, PersistentReferences references) =>
    new() { Horse = new EntityReference(message.Horse), Stable = new ChunkCoordinate(message.X, message.Y, message.Z) };
```

The message holds the id as a `uint64`. `GetId` gives the id whether the horse
is in memory or not, and 0 once it was destroyed.

## 3. Make a reference

`IEntityReferences.Of` makes the reference of an entity that is in memory. The
entity receives a persistent id if it has none:

```csharp
world.Set(rider, Rider, new Rider { Horse = _references!.Of(world, horse), Stable = stable });
```

An entity that no save holds, because it has no persistent component, gives
`EntityReference.None`.

## 4. Follow it

`Resolve` finds the entity, or tells why it is not there:

| State | Meaning | What to do |
| --- | --- | --- |
| `Loaded` | The entity is in memory. | Use it now; resolve again at the next tick. |
| `NotLoaded` | Its chunk, its grid, or its player is not in memory. | Wait, or load it. |
| `Destroyed` | It was destroyed since the world opened. | Forget the reference. |
| `None` | The reference names no entity. | Nothing. |

`WhenLoaded` calls a handler once, when the entity is in memory. The module
decides whether to place a [chunk
ticket](../explanation/glossary.md#chunk-ticket) to bring it, or only to wait
until something else does:

```csharp
case EntityReferenceState.NotLoaded:
    ChunkTicket ticket = _context!.Resolve<IChunkLoading>().AddTicket(_context, terrain, value.Stable, TicketLevel.Loaded);
    _references.WhenLoaded(_context, world, value.Horse, found =>
    {
        come(found);
        ticket.Dispose();
    });
    break;
```

Dispose what `WhenLoaded` returns to stop waiting. The end of the session stops
it too.

An entity destroyed in an earlier session, by something that did not know of
the rider, stays `NotLoaded`: the save keeps no list of the dead. Give up when
the chunk is loaded and the entity is not there.

## Entities attached to another one

The [parent link](../explanation/glossary.md#parent-link) of a persistent entity
needs no component: nSave saves the parent and the place of the entity there.
When one of them is not in memory, the other waits, detached, and is attached
again where it was once both are. If the game attached it to something else
meanwhile, nSave leaves it alone.

A parent may be a grid, such as the ship that carries a chest. See [the grids of
a save](../../src/nSave/README.md#grids).
