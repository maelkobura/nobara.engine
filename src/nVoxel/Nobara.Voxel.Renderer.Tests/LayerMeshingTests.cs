// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Numerics;
using Nobara.Core;
using Nobara.Renderer;
using Nobara.Voxel.Renderer.Tests.Samples;
using Nobara.Voxel.Renderer.Tests.Support;

namespace Nobara.Voxel.Renderer.Tests;

/// <summary>The layers that modules draw beside the blocks: here, a triangle in each cell where a channel holds a value.</summary>
public sealed class LayerMeshingTests : IDisposable
{
    private readonly MeshingHarness _harness = new() { FlatTerrain = false };
    private readonly DenseChannelDefinition _channel = new("example.world.mist", DenseChannelBits.Sixteen, 7);
    private readonly Mist _mist;
    private DenseChannelWriter _writer = null!;
    private LayerMesherRegistration _registration = null!;

    public LayerMeshingTests()
    {
        _mist = new Mist(_channel);
        _harness.Configure = probe =>
        {
            IChunkSerialization serialization = probe.Context.Resolve<IChunkSerialization>();
            serialization.Declare(probe.Context, _channel);
            _writer = serialization.ClaimWriter(probe.Context, _channel);
            IVoxelMeshing meshing = probe.Context.Resolve<IVoxelMeshing>();
            Assert.Throws<ArgumentException>(() => meshing.RegisterLayerMesher(probe.Context, new Mist()));
            _registration = meshing.RegisterLayerMesher(probe.Context, _mist);
        };
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void AChunkOfAirIsMeshedForItsLayerAndLosesItsGeometryWithIt()
    {
        Start();
        Assert.Empty(_mist.Copies);
        Assert.Equal(0, _harness.Meshing.Statistics.Sections);

        Write(new BlockCoordinate(5, 6, 7), 9);
        _harness.Settle();

        Assert.Equal(1, _harness.Meshing.Statistics.Sections);
        ChunkVertex[] vertices = Applied(new ChunkCoordinate(0, 0, 0));
        Assert.Equal([new Vector3(5, 6, 7), new Vector3(6, 6, 7), new Vector3(5, 7, 7)], vertices.Select(v => v.Position));

        Write(new BlockCoordinate(5, 6, 7), 7);
        Assert.True(_writer.Release(ChunkAt(new ChunkCoordinate(0, 0, 0))));
        _harness.Settle();
        Assert.Equal(0, _harness.Meshing.Statistics.Sections);
    }

    [Fact]
    public void TheCopyHoldsTheChannelOfTheChunkAndOfItsTwentySixNeighbors()
    {
        Start();
        var random = new Random(3);
        for (int i = 0; i < 4000; i++)
        {
            var position = new BlockCoordinate(random.Next(-2, 34), random.Next(-2, 34), random.Next(-2, 34));
            Set(position, (uint)random.Next(1, 60_000));
        }

        _mist.Copies.Clear();
        _registration.MarkAllChanged();
        _harness.Settle();

        uint[] copy = _mist.Copies[new ChunkCoordinate(0, 0, 0)];
        for (int y = -1; y <= 32; y++)
        {
            for (int z = -1; z <= 32; z++)
            {
                for (int x = -1; x <= 32; x++)
                {
                    var position = new BlockCoordinate(x, y, z);
                    uint expected = ChunkAt(VoxelCoordinates.ToChunk(position)).GetChannel(_channel, VoxelCoordinates.ToIndex(position));
                    Assert.Equal(expected, copy[LayerMeshContext.IndexOf(x, y, z)]);
                }
            }
        }
    }

    [Fact]
    public void AChangeMeshesTheNeighborsThatShowItAndHoldSomethingOfTheLayer()
    {
        Start();
        Write(new BlockCoordinate(31, 5, 5), 9);
        Write(new BlockCoordinate(32, 5, 5), 9);
        Write(new BlockCoordinate(5, 5, -1), 9);
        _harness.Settle();
        _mist.Copies.Clear();

        Write(new BlockCoordinate(31, 6, 5), 9);
        _harness.Settle();
        Assert.Equal([new ChunkCoordinate(0, 0, 0), new ChunkCoordinate(1, 0, 0)], _mist.Copies.Keys.OrderBy(c => c.X));

        _mist.Copies.Clear();
        Write(new BlockCoordinate(20, 6, 5), 9);
        _harness.Settle();
        Assert.Equal([new ChunkCoordinate(0, 0, 0)], _mist.Copies.Keys);
    }

    [Fact]
    public void ABlockThatAPlayerChangesShowsAtTheNextFrameEvenWhenTheLayerChangesMeanwhile()
    {
        Start();
        Write(new BlockCoordinate(5, 5, 5), 9);
        _harness.Settle();

        _harness.Place(_harness.Terrain, (new BlockCoordinate(1, 1, 1), _harness.State("block:example.world.stone")));
        _harness.Frame();
        Write(new BlockCoordinate(6, 5, 5), 9);
        _harness.Frame(2);

        Assert.True(_harness.Meshing.IsMeshed(_harness.Terrain, new ChunkCoordinate(0, 0, 0)));
        Assert.Equal(24 + 6, Applied(new ChunkCoordinate(0, 0, 0)).Length);
    }

    [Fact]
    public void AMesherThatIsDisposedLeavesTheChunks()
    {
        Start();
        Write(new BlockCoordinate(5, 5, 5), 9);
        _harness.Settle();

        _registration.Dispose();
        _registration.Dispose();
        _harness.Settle();

        Assert.False(_registration.IsActive);
        Assert.Equal(0, _harness.Meshing.Statistics.Sections);
        Assert.Throws<InvalidOperationException>(() => _harness.Meshing.RegisterLayerMesher(_harness.Probe.Context, _mist));
    }

    [Fact]
    public void TheFrostOfTheGuideCoversABlockAtTheTopOfItsChunk()
    {
        using var harness = new MeshingHarness();
        var frost = new Frost();
        harness.Configure = probe => frost.Initialize(probe.Context);
        harness.Start();
        frost.Start(harness.Probe.Context);
        ChunkVertex[] vertices = [];
        harness.Remesher.Applied = (_, chunk, output) => vertices = chunk == new ChunkCoordinate(0, -1, 0) ? output.Vertices.ToArray() : vertices;
        harness.Settle();
        int ground = vertices.Length;

        frost.Set(harness.Terrain, new BlockCoordinate(4, -1, 5), 128);
        harness.Settle();
        Assert.Equal(ground + 4, vertices.Length);
        Assert.All(vertices[ground..], v => Assert.Equal(32.125f, v.Position.Y));

        frost.Set(harness.Terrain, new BlockCoordinate(4, -1, 5), 0);
        harness.Settle();
        Assert.Equal(ground, vertices.Length);
    }

    private readonly Dictionary<ChunkCoordinate, ChunkVertex[]> _applied = [];

    private void Start()
    {
        _harness.Start();
        _harness.Remesher.Applied = (_, chunk, output) => _applied[chunk] = output.Vertices.ToArray();
        _harness.Settle();
    }

    private ChunkVertex[] Applied(ChunkCoordinate chunk) => _applied[chunk];

    private Chunk ChunkAt(ChunkCoordinate chunk)
    {
        Assert.True(_harness.Terrain.Storage.TryGetChunk(chunk, out Chunk? found));
        return found!;
    }

    private void Set(BlockCoordinate position, uint value) => _writer.Set(ChunkAt(VoxelCoordinates.ToChunk(position)), VoxelCoordinates.ToIndex(position), value);

    private void Write(BlockCoordinate position, uint value)
    {
        Set(position, value);
        LocalBlockCoordinate local = VoxelCoordinates.ToLocal(position);
        _registration.MarkChanged(_harness.Terrain, VoxelCoordinates.ToChunk(position), local, local);
    }

    /// <summary>Draws a triangle in each cell of the chunk where the channel holds another value than its default.</summary>
    private sealed class Mist(params DenseChannelDefinition[] channels) : ILayerMesher
    {
        public ConcurrentDictionary<ChunkCoordinate, uint[]> Copies { get; } = [];

        public IReadOnlyList<DenseChannelDefinition> Channels => channels;

        public ChunkLayerMesher CreateChunkMesher() => new Work(this);

        private sealed class Work(Mist mist) : ChunkLayerMesher
        {
            private ChunkCoordinate _chunk;

            [HotPath]
            public override bool TryFreeze(Grid grid, ChunkCoordinate chunk)
            {
                _chunk = chunk;
                return true;
            }

            public override void Mesh(in LayerMeshContext chunk, LayerMeshWriter writer)
            {
                ReadOnlySpan<uint> values = chunk.GetChannel(0);
                mist.Copies[_chunk] = values.ToArray();
                for (int i = 0; i < Chunk.Volume; i++)
                {
                    var cell = new LocalBlockCoordinate(i & 31, i >> 10, (i >> 5) & 31);
                    if (values[LayerMeshContext.IndexOf(cell.X, cell.Y, cell.Z)] == mist.Channels[0].DefaultValue) continue;
                    var corner = new Vector3(cell.X, cell.Y, cell.Z);
                    int a = writer.AddVertex(new ChunkVertex(corner, default, default, ChunkNormal.PositiveZ, ChunkLight.Full));
                    int b = writer.AddVertex(new ChunkVertex(corner + Vector3.UnitX, default, default, ChunkNormal.PositiveZ, ChunkLight.Full));
                    int c = writer.AddVertex(new ChunkVertex(corner + Vector3.UnitY, default, default, ChunkNormal.PositiveZ, ChunkLight.Full));
                    writer.AddTriangle(ChunkCategory.Transparent, a, b, c);
                }
            }
        }
    }
}
