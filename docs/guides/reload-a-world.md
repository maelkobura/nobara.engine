# Reload a world

This guide gets back what a [save
point](../explanation/glossary.md#save-point) holds: the chunks, the entities,
and the players of the server of a fictional farming game. nSave does most of
the work; the guide says what is left to the game, and what to expect. The code
excerpts come from `src/nSave/Nobara.Save.Tests/Samples/FarmPlayers.cs`, which
the tests of nSave compile and run.

Prerequisites:

- a world that the game opens and saves: see [Save a world from a game
  module](save-a-world-from-a-game-module.md);
- a dependency on `nobara.save` in the module that creates the entities of
  players, optional or not, so that it hears of a player after nSave.

## 1. Load chunks as usual

Nothing changes for the code that holds [chunk
tickets](../explanation/glossary.md#chunk-ticket). nSave is the first [chunk
provider](../explanation/glossary.md#chunk-provider) that nVoxel asks for a
chunk of the terrain. A chunk that the save holds comes back with its blocks,
its metadata, and its scheduled ticks. The generator makes the others, once:
each is saved as it was made, even if nothing changes in it. The persistent
entities of a chunk are created at the start of the frame that follows the
loading of the chunk.

When the generator or a biome changed since the world was last open, the chunks
of the save stay as they are, and the new ones follow the new settings. nWorld
tells the game, which may warn the player: see [Tell the player that the
generation changed](write-a-generator.md#tell-the-player-that-the-generation-changed).

Hold a ticket on a chunk before you write in it. A batch that writes in a chunk
that nothing loaded makes an empty one: when the save holds other blocks for
it, nSave keeps its own and logs an error.

## 2. Give an entity to new players only

A player enters the world where they left it, and their entity is bound to them
before the modules that depend on nSave hear of the connection. The game creates
an entity only for a player without one:

```csharp
private void OnConnectionChanged(NetworkConnection connection)
{
    if (connection.State != ConnectionState.Connected || connection.Player is not { } player) return;

    // The save gave this player their entity back, or it never left.
    if (_entities.TryGetEntity(player, out _, out _)) return;

    Newcomers++;
    if (!_worlds.TryGet(player.Entry.Dimension, out EntityWorld? world)) return;
    EntityId entity = world.Instantiate(_worlds.GetDefinition(_farmer));
    world.Add(entity, _worlds.WorldTransform, new WorldTransform(player.Entry.Position, Quaternion.Identity, Vector3.One));
    _entities.Bind(player, player.Entry.Dimension, entity);
}
```

An `IWorldEntryProvider` still chooses where a new player enters: nNetwork asks
it only when the save does not know the place.

## 3. Load the data of your module

A [save participant](write-a-save-participant.md) of the domain `Player` receives
`Load` when the player connects, and `Capture` when they leave. A player that the
save does not know triggers no `Load`: start them with the initial data of the
module.

## 4. Let chunks and players leave between two points

A chunk that changed and that no ticket holds leaves memory with its entities,
and so does the data of a player who disconnects. Both go to the [save
cache](../explanation/glossary.md#save-cache): read again before the next point,
they are as they left. The cache is not a save. Only the next point commits it,
and a crash before that leaves the world of the last point, whole.

Save often enough for what your players would accept to lose.

## When something does not load

- **The record of a chunk is damaged.** The chunk fails to load, the log names
  the reason, and the save keeps the record as it is.
- **A chunk names a block that the game no longer has.** The chunk loads, with a
  placeholder in place of the block: see [Remove a module from an existing
  world](remove-a-module-from-a-world.md).
- **The data of a player cannot be read, or a participant throws in `Load`.**
  The player does not enter, and nothing is written over their data.
- **The generator is gone**, because its module was removed. The chunks of the
  save load, and the others fail to load with the name of the generator, until
  the module comes back.
- **A module is gone.** The log names each module that saved the world and is
  absent. What it wrote stays in the save, and is there again when the module
  comes back.

## Go further

- What the cache guarantees, and its limits: [the nSave module
  sheet](../../src/nSave/README.md#loading).
- Keep the entity of a player who is cut off for a while: [the nNetwork module
  sheet](../../src/nNetwork/README.md).
