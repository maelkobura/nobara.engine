# Draw a layer of the chunks

This guide draws what a module keeps in the cells of the chunks beside their blocks: here,
frost that covers the top of some blocks. The code comes from
`src/nVoxel/Nobara.Voxel.Renderer.Tests/Samples/Frost.cs`, which the tests compile and run.

To give a look to a shape of blocks instead, register an `IBlockMesher`. [The meshing of
chunks](../explanation/chunk-meshing.md#a-mesher-per-layer) explains the difference.

Prerequisites:

- a dependency of the module, on its client side, on `nobara.voxel`,
  `nobara.voxel.renderer`, and `nobara.renderer`;
- a [dense channel](../explanation/glossary.md#dense-channel) of the module, or of a module
  that it depends on.

## 1. Name the channels

```csharp
public sealed class Frost : ILayerMesher
{
    private readonly DenseChannelDefinition _thickness = new("example.world.frost", DenseChannelBits.Eight);

    public IReadOnlyList<DenseChannelDefinition> Channels => [_thickness];

    public ChunkLayerMesher CreateChunkMesher() => new FrostMesher(this);
```

nVoxel.Renderer meshes several chunks at once, in background jobs. It asks for one
`ChunkLayerMesher` for each, and uses it again for other chunks: keep scratch memory there,
not in the `ILayerMesher`.

## 2. Register the mesher

Register it while the module registers or initializes: once nVoxel.Renderer started, it is
refused.

```csharp
public void Initialize(ModuleContext context)
{
    IChunkSerialization channels = context.Resolve<IChunkSerialization>();
    channels.Declare(context, _thickness);
    _writer = channels.ClaimWriter(context, _thickness);
    _registration = context.Resolve<IVoxelMeshing>().RegisterLayerMesher(context, this);
}

public void Start(ModuleContext context) =>
    Texture = context.Resolve<IRenderResources>().GetTexture("texture://Example/World/Glass").Location;
```

## 3. Mesh a chunk

`Mesh` receives a copy of the chunk with a border of one cell: coordinates go from -1 to
32. Draw the cells from 0 to 31 alone; the neighbor draws its own.

```csharp
[HotPath]
public override void Mesh(in LayerMeshContext chunk, LayerMeshWriter writer)
{
    ReadOnlySpan<uint> thickness = chunk.GetChannel(0);
    for (int y = 0; y < 32; y++)
    {
        for (int z = 0; z < 32; z++)
        {
            for (int x = 0; x < 32; x++)
            {
                // The cell above the block may be in the next chunk: the copy has it.
                int cell = LayerMeshContext.IndexOf(x, y, z);
                int above = LayerMeshContext.IndexOf(x, y + 1, z);
                if (thickness[cell] == 0 || chunk.Hides(above, BlockFace.Down)) continue;

                float top = y + 1 + (thickness[cell] / 1024f);
                ChunkLight light = chunk.GetLight(above);
                int a = AddCorner(writer, x, top, z + 1, light);
                int b = AddCorner(writer, x + 1, top, z + 1, light);
                int c = AddCorner(writer, x + 1, top, z, light);
                int d = AddCorner(writer, x, top, z, light);
                writer.AddTriangle(ChunkCategory.Transparent, a, b, c);
                writer.AddTriangle(ChunkCategory.Transparent, a, c, d);
            }
        }
    }
}

[HotPath]
private int AddCorner(LayerMeshWriter writer, int x, float y, int z, ChunkLight light) =>
    writer.AddVertex(new ChunkVertex(new Vector3(x, y, z), new Vector2(x, z), frost.Texture, ChunkNormal.PositiveY, light));
```

- The method runs in a job: read nothing that changes, and allocate nothing. What it needs
  besides the copy, such as the biomes of the chunk, is taken in `TryFreeze`, which runs on
  the loop thread as the copy is made.
- Triangles are counterclockwise seen from the front. The back is not drawn for the
  categories `Opaque` and `Transparent`: add the triangle a second time, the other way
  round, for a surface seen from both sides.
- Two chunks that share an edge must compute it from the same cells, with whole numbers, to
  meet without a gap.
- `ChunkVertex.Flowing` makes the texture move with the time, without a remesh.
- For a color, ask for its index in the [palette of
  tints](../explanation/glossary.md#palette-of-tints) with `IVoxelMeshing.RegisterTints`.

## 4. Tell the changes

A write to a channel does not mesh the chunk again: the module says so, once for the
changes of a tick, with the box that holds them.

```csharp
public void Set(Grid grid, BlockCoordinate position, byte thickness)
{
    if (!grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(position), out Chunk? chunk)) return;
    if (!_writer!.Set(chunk!, VoxelCoordinates.ToIndex(position), thickness)) return;
    if (thickness == 0) _writer.Release(chunk!);
    LocalBlockCoordinate cell = VoxelCoordinates.ToLocal(position);
    _registration!.MarkChanged(grid, chunk!.Coordinate, cell, cell);
}
```

Release a channel that is empty again: a chunk that holds one is meshed for its layer, even
if it draws nothing. A chunk that loads, or whose blocks change, is meshed with its layers
without a call.
