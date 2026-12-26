# Generate an area before anyone goes there

This guide generates the surroundings of the spawn of a server before it opens, so that the
first players walk through chunks that a save already holds. The code comes from
`src/nWorld/Nobara.World.Tests/Samples/SpawnArea.cs`: the tests compile and run it.

Prerequisites:

- a module that runs on the server, with a dependency on `nobara.world`;
- a dimension with a [generator](../explanation/glossary.md#generator);
- a session that keeps its world with [nSave](../../src/nSave/README.md), as [Save a world
  from a game module](save-a-world-from-a-game-module.md) explains. Without one, the chunks
  would be lost, and the call throws.

## 1. Start the area

Once the session is active, on the server:

```csharp
Pregeneration area = context.Resolve<IPregeneration>().Start(context, DimensionId.Default, new PregenerationArea { CenterX = 0, CenterZ = 0, Radius = 4, ChunksPerSecond = 500 });
```

- `CenterX` and `CenterZ` are in blocks; `Radius` is in chunks around the center.
- `MinY` and `MaxY`, in blocks, limit the height. Without them, the area goes from the
  bottom to the top of the band of the generator.
- `ChunksPerSecond` limits the rate, to leave processor time to something else. Without it,
  the server generates as fast as it can.

The number of chunks grows with the square of the radius: a radius of 64, about 2 km, with a
band of 160 blocks, holds about 64,000 chunks. Try a small radius first, and look at the size
of the world.

## 2. Follow it

The object that `Start` returns gives the progress. Read it now and then, such as every ten
seconds:

```csharp
long percent = area.Total == 0 ? 100 : area.Done * 100 / area.Total;
context.Logger.Info($"{area.State}: {percent} %, {area.Generated} chunks generated, {area.Skipped} already saved, {area.Failed} failed.");
if (area.Problem is { } problem) context.Logger.Warning(problem);
```

By default, the state is `Suspended` while a player is connected: the chunks under way end, and nothing
new starts until the last connection closes. There is nothing to do to resume.

Dispose the object to cancel what remains. The chunks already generated stay.

In development mode, the window [Generation](debug-windows.md#look-at-the-generation-of-a-world)
shows the areas too, to a client that is connected.

## 3. Choose when it goes on

Whoever runs the server chooses, in its `config/settings.xml`:

```xml
<Settings>
  <Setting key="world.pregeneration" value="withPlayers" />
</Settings>
```

| Value | The areas go on |
| --- | --- |
| `off` | Never. |
| `withoutPlayers` | While no player is connected. This is the default. |
| `withPlayers` | All the time. |

A module changes the mode during the session, such as when every player of the game is away
from the keyboard:

```csharp
context.Resolve<IPregeneration>().SetMode(areAllAway ? PregenerationMode.WithPlayers : null);
```

`null` goes back to the choice of the server. `PregenerationMode.Off` suspends the areas, such
as for a command of the game. The end of the session forgets the mode.

To keep the choice of the server whatever the modules do, set
`world.modulesManagePregeneration` to `false` in the same file: `SetMode` then changes nothing,
and returns `false`.

With players, the chunks around them still come first, but an area takes processor time from
the rest of the server: `ChunksPerSecond` limits it.

## 4. Stop and start again

The end of the session cancels the area. To go on after a restart, call `Start` with the same
area: the chunks that the save holds are skipped without being loaded.

nWorld asks nSave for a save point every 8,192 chunks and at the end of the area, so a crash
loses no more than that. These points save the whole world, not only the chunks of the area.

If the module saves the world on its own schedule, set `RequestsSavePoints = false` in the
area. Then call `IWorldSaves.RequestPoint` often enough: until a point, the generated chunks
stay in the cache of nSave, which grows with the area, and a crash loses them.

## 5. Check the result

Go through the area with a player: the chunks come from the save, and
`IWorldGeneration.Statistics.StagesScheduled` stays the same as long as the player sees only
chunks of the area. Under the band of the generator, some stages run again.

To check that a generator gives the same chunk each time, whoever asks for it, generate one
again. It is done apart, and nothing in the world changes:

```csharp
ChunkRegeneration result = await context.Resolve<IWorldGeneration>().RegenerateAsync(DimensionId.Default, chunk);
if (!result.IsIdentical) context.Logger.Warning($"The chunk {chunk} differs: {result.Problem ?? result.DivergentStage ?? $"{result.DifferentBlocks} blocks"}.");
```

`DivergentStage` is the first [stage](../explanation/glossary.md#generation-stage) that gives
two results: look there for a field that it changes, a random number generator that does not
come from its seed, or an order that varies.

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| `Start` throws, because no saved world is open. | The session has no world, or it is called before the session is active. |
| The area stays `Suspended`. | A client is connected, and the mode is `withoutPlayers`: in a solo game, the player is always one. Or the mode is `off`. |
| `SetMode` returns `false`. | The server sets `world.modulesManagePregeneration` to `false`. |
| The state is `GivenUp`. | 64 chunks could not be generated, a save point failed, or a module that takes part in the generation was turned off: `Problem` says why. |
| Nothing is generated, and `Skipped` goes up. | The save holds these chunks. New settings do not change them. |
| `DifferentBlocks` is not 0, and no stage diverges. | The chunk was generated with other settings, or another version of a stage. |
