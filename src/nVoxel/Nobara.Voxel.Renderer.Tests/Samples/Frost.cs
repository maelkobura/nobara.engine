// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Renderer;

namespace Nobara.Voxel.Renderer.Tests.Samples;

/// <summary>The sample of the guide on the meshers of layers: frost that covers the top of blocks, 0 to 255 thick.</summary>
public sealed class Frost : ILayerMesher
{
    private readonly DenseChannelDefinition _thickness = new("example.world.frost", DenseChannelBits.Eight);
    private DenseChannelWriter? _writer;
    private LayerMesherRegistration? _registration;

    /// <summary>Gets the texture of the frost, once the renderer has its textures.</summary>
    public TextureLocation Texture { [HotPath] get; private set; }

    public IReadOnlyList<DenseChannelDefinition> Channels => [_thickness];

    public ChunkLayerMesher CreateChunkMesher() => new FrostMesher(this);

    public void Initialize(ModuleContext context)
    {
        IChunkSerialization channels = context.Resolve<IChunkSerialization>();
        channels.Declare(context, _thickness);
        _writer = channels.ClaimWriter(context, _thickness);
        _registration = context.Resolve<IVoxelMeshing>().RegisterLayerMesher(context, this);
    }

    public void Start(ModuleContext context) =>
        Texture = context.Resolve<IRenderResources>().GetTexture("texture://Example/World/Glass").Location;

    /// <summary>Changes the frost over a block, and what is drawn.</summary>
    public void Set(Grid grid, BlockCoordinate position, byte thickness)
    {
        if (!grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(position), out Chunk? chunk)) return;
        if (!_writer!.Set(chunk!, VoxelCoordinates.ToIndex(position), thickness)) return;
        if (thickness == 0) _writer.Release(chunk!);
        LocalBlockCoordinate cell = VoxelCoordinates.ToLocal(position);
        _registration!.MarkChanged(grid, chunk!.Coordinate, cell, cell);
    }
}

/// <summary>Meshes the frost of one chunk at a time, in a job.</summary>
public sealed class FrostMesher(Frost frost) : ChunkLayerMesher
{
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
}
