# Export and place a structure

This guide turns something built in the game into a file, then places it in the generated
world, and fills a chest in it from code. It needs no external editor. The resource and the
code come from `src/nWorld/Nobara.World.Tests/Samples`: the tests compile and run both.

Prerequisites:

- a distribution in development mode with nWorld, nNetwork, nRenderer, and nDebug;
- a module with a dependency on `nobara.world`, here `example.ruins`;
- a [generator](../explanation/glossary.md#generator) with a stage for structures, such as
  those of the type `nobara.heightmap.terrain`: here `example.worlds`.

## 1. Build it

Build the ruin in any world of the game. Dig its floor one block into the ground, so that it
does not stand on a slope by a corner.

Decide what each empty cell does when the structure is placed:

- **air** digs: it empties the rooms of a buried ruin;
- a cell that **leaves the world as it is** keeps the grass, the hill, or the water that is
  there. To have both, fill those cells with a block that the ruin does not use, such as a
  colored one, and name it at the export.

## 2. Export it

1. Press F1, and open the window **Structure export** in the `Windows` menu.
2. Look at a corner of the ruin, and select **Block in view** under `First corner`. Do the
   same with the opposite one. The box is drawn in the world: adjust the numbers until it
   holds the ruin.
3. Write a name, and, if needed, the block that leaves the world as it is.
4. Select **Export**.

The server writes the file, since it alone has the whole data of the blocks. The window
shows its path, `exports/structures/<name>.nbst` in the data folder of the server, which is
that of the game for a solo game. An export with the same name replaces the file.

A problem names the block at fault, and no file is written. A warning names what the file
leaves out, such as the fluids.

## 3. Write the resource

Copy the file into the `resources` folder of the module, and name it in a
[`Structure`](../reference/formats/structure.md):

```xml
<Structure>
  <Name>Ruin</Name>
  <Content>
    <Placement spacing="384" separation="96" chance="0.5"/>
    <Surface offset="-1"/>
    <Piece x="-8" z="-6">
      <Template file="Structures/ruin.nbst">
        <Marker name="example.ruins.chest" x="3" y="1" z="2"/>
      </Template>
    </Piece>
    <Generator>generator:example.worlds.hills</Generator>
  </Content>
</Structure>
```

- `x` and `z` put the middle of a ruin of 16 × 12 blocks at the origin, so that it turns
  around it.
- `offset="-1"` puts the floor in the ground.
- A second `<Template>` in the piece is a variant; a second `<Piece>` is another building.

## 4. Fill the chest

The marker is a cell of the file, counted from its lowest corner before any turn. Handle its
name while the module initializes, on the server. Here, the chest holds a number of coins,
the block data `Coins`:

```csharp
context.Resolve<IStructures>().SubscribeMarker(context, "example.ruins.chest", marker =>
{
    DerivedRandom random = marker.Seed.CreateRandom();
    if (!marker.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(marker.Block), out Chunk? chunk) || chunk is null) return;
    chunk.AttachBlockData(Coins, VoxelCoordinates.ToIndex(marker.Block), random.NextInt32(5, 20));
});
```

The handler is called once for each chest in the life of a saved world, and always with the
same `marker.Seed` for the same world. Export the chest empty: `AttachBlockData` adds nothing to
a block that has this data already.

## 5. Check the result

Start a new world: a saved one keeps the chunks that it has. Ask for the nearest ruin instead
of looking for it:

```csharp
StructureLocation? ruin = await context.Resolve<IStructures>().FindNearestAsync(DimensionId.Default, "structure:example.ruins.ruin", position, radius: 5000);
```

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| The window says that there is no answer. | The server does not run in development mode. |
| The export says that a chunk is not in memory. | The box goes farther than the chunks loaded around the player. |
| The export says that a block is without all its cells. | A corner of the box cuts a block of several cells, such as a door. |
| The game does not start, because of the separation. | Two neighbors could meet: raise `separation`, or put the origin in the middle. |
| The structure is nowhere, without a warning. | Its biome is not at its origin, its `min` and `max` leave no room, or a piece would go out of the band. |
| It is cut at a border. | One side was generated before the structure was added. |
