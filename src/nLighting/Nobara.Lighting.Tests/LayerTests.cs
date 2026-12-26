// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Lighting.Tests;

/// <summary>The light of what a module keeps beside the blocks.</summary>
public sealed class LayerTests
{
    private const byte Glow = 1;
    private const byte Murk = 2;
    private const byte Ember = 3;
    private const byte Inert = 4;

    private static readonly LightEffect[] Effects =
    [
        default,
        new(new LightColor(12, 6, 0), LightColor.None),
        new(LightColor.None, new LightColor(3, 1, 1)),
        new(new LightColor(9, 2, 0), new LightColor(2, 2, 2)),
        default,
    ];

    [Fact]
    public void ACellEmitsTheBrightestOfItsBlockAndItsLayersComponentByComponent()
    {
        using var world = new World(colored: true);
        Grid grid = world.Probe.CreateGrid();
        world.Probe.Set(grid, (16, 16, 16, world.Probe.State("torch")), (4, 4, 4, world.Probe.State("bluelamp")));
        world.Set(0, grid, (4, 4, 4, Glow), (24, 16, 16, Glow));
        world.Tick();

        // The lamp is opaque: it is not above its own height.
        Assert.Equal(new LightLevel(14, 12, 6, 10), world.Probe.Light(grid, 4, 4, 4));
        Assert.Equal(new LightLevel(15, 11, 5, 9), world.Probe.Light(grid, 5, 4, 4));
        Assert.Equal(new LightLevel(15, 14, 14, 14), world.Probe.Light(grid, 16, 16, 16));
        Assert.Equal(new LightLevel(15, 11, 7, 7), world.Probe.Light(grid, 23, 16, 16));

        world.Set(0, grid, (4, 4, 4, 0), (24, 16, 16, 0));
        world.Tick();
        Assert.Equal(new LightLevel(14, 0, 0, 10), world.Probe.Light(grid, 4, 4, 4));
        Assert.Equal(new LightLevel(15, 7, 7, 7), world.Probe.Light(grid, 23, 16, 16));
    }

    [Fact]
    public void TheFiltersOfABlockAndOfItsLayersAddUp()
    {
        using var world = new World(colored: false);
        Grid grid = world.Probe.CreateGrid();
        world.Probe.Set(grid, [.. PropagationTests.Wall(15, world.Probe.State("stone"), world.Probe.State("mist"))]);
        world.Probe.Set(grid, (13, 16, 16, world.Probe.State("torch")));
        world.Tick();
        Assert.Equal(10, world.Probe.Block(grid, 15, 16, 16));

        world.Set(0, grid, (15, 16, 16, Murk));
        world.Tick();
        Assert.Equal(9, world.Probe.Block(grid, 15, 16, 16));
        Assert.Equal(8, world.Probe.Block(grid, 16, 16, 16));

        world.Set(1, grid, (15, 16, 16, Ember));
        world.Tick();
        Assert.Equal(9, world.Probe.Block(grid, 15, 16, 16));
        Assert.Equal(8, world.Probe.Block(grid, 16, 16, 16));

        world.Set(0, grid, (15, 16, 16, 0));
        world.Set(1, grid, (15, 16, 16, 0));
        world.Tick();
        Assert.Equal(10, world.Probe.Block(grid, 15, 16, 16));
        Assert.Equal(9, world.Probe.Block(grid, 16, 16, 16));
    }

    [Fact]
    public void TheSkyFadesUnderACellThatFiltersItAndComesBack()
    {
        using var world = new World(colored: false);
        Grid grid = world.Probe.CreateGrid();

        // A shaft of one block, open at the top, so that light comes from above only.
        uint stone = world.Probe.State("stone");
        world.Probe.Set(grid, [.. from y in Enumerable.Range(0, 20) from x in Enumerable.Range(9, 3) from z in Enumerable.Range(9, 3) where y == 0 || x != 10 || z != 10 select (x, y, z, stone)]);
        world.Tick();
        Assert.Equal(15, world.Probe.Light(grid, 10, 1, 10).Sky);
        SortedDictionary<(int, int, int), ushort[]> clear = world.Probe.Dump(grid);

        // One level per block, and one for the filter.
        world.Set(0, grid, [.. Enumerable.Range(1, 9).Select(y => (10, y, 10, Murk))]);
        world.Tick();
        Assert.Equal(15, world.Probe.Light(grid, 10, 10, 10).Sky);
        Assert.Equal([13, 11, 9, 7, 5, 3, 1, 0, 0], Enumerable.Range(1, 9).Reverse().Select(y => world.Probe.Light(grid, 10, y, 10).Sky));

        // Light that emits without a filter covers nothing.
        world.Set(0, grid, [.. Enumerable.Range(1, 9).Select(y => (10, y, 10, y > 4 ? Glow : Murk))]);
        world.Tick();
        Assert.Equal(15, world.Probe.Light(grid, 10, 5, 10).Sky);
        Assert.Equal(13, world.Probe.Light(grid, 10, 4, 10).Sky);

        world.Set(0, grid, [.. Enumerable.Range(1, 9).Select(y => (10, y, 10, (byte)0))]);
        world.Tick();
        PropagationTests.AssertSame(clear, world.Probe.Dump(grid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSameCellsGiveTheSameLightWhateverTheOrderAndTheBudget(bool colored)
    {
        SortedDictionary<(int, int, int), ushort[]> expected = Scatter(colored, int.MaxValue, steps: 1);
        PropagationTests.AssertSame(expected, Scatter(colored, int.MaxValue, steps: 12));
        PropagationTests.AssertSame(expected, Scatter(colored, 4_096, steps: 12));
    }

    [Fact]
    public void OnlyACellWhoseEffectChangesStartsTheLightAgain()
    {
        using var world = new World(colored: false);
        Grid grid = world.Probe.CreateGrid();
        world.Set(0, grid, (16, 16, 16, Glow));
        world.Tick(2);
        Assert.Equal(0, world.Probe.Lighting.Backlog.LastTickOperations);

        world.Set(0, grid, (16, 16, 16, Glow), (17, 16, 16, Inert), (18, 16, 16, 0));
        world.Tick();
        Assert.Equal(0, world.Probe.Lighting.Backlog.LastTickOperations);

        world.Set(0, grid, (18, 16, 16, Glow));
        world.Tick();
        Assert.NotEqual(0, world.Probe.Lighting.Backlog.LastTickOperations);
    }

    [Fact]
    public void AChunkWithoutAnEffectKeepsNothing()
    {
        using var world = new World(colored: false);
        Grid grid = world.Probe.CreateGrid();
        world.Probe.Set(grid, (1, 1, 1, world.Probe.State("stone")));
        world.Tick();
        Assert.True(world.Probe.Internal.TryGetChunk(grid, default, out LightChunk? chunk));
        Assert.Null(chunk!.Layers);

        world.Set(0, grid, (16, 16, 16, Glow));
        world.Set(1, grid, (16, 16, 16, Murk));
        world.Tick();
        Assert.NotNull(chunk.Layers?.Next);

        world.Set(0, grid, (16, 16, 16, 0));
        world.Tick();
        Assert.Null(chunk.Layers?.Next);
        Assert.Equal(1, chunk.Layers!.Count);
        world.Set(1, grid, (16, 16, 16, 0));
        world.Tick();
        Assert.Null(chunk.Layers);
    }

    [Fact]
    public void AChunkThatLoadsBringsItsLayersAndTakesThemAway()
    {
        using var world = new World(colored: false, terrain: true);
        Probe probe = world.Probe;
        Grid terrain = probe.Terrain;

        // An overhang of cells that filter, two chunks above the ground of the lower one.
        probe.Hold(0, 0, 0);
        world.Settle();
        Assert.Equal(15, probe.Light(terrain, 16, 4, 16).Sky);
        SortedDictionary<(int, int, int), ushort[]> open = probe.Dump(terrain);

        world.Sources[0].OnLoad = chunk => chunk.Coordinate == new ChunkCoordinate(0, 1, 0) ? [.. from x in Enumerable.Range(0, 32) from z in Enumerable.Range(0, 32) select ((ushort)(x + (32 * z)), Murk)] : [];
        IDisposable ticket = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(0, 1, 0), TicketLevel.Loaded);
        world.Settle();
        Assert.Equal(13, probe.Light(terrain, 16, 32, 16).Sky);
        Assert.Equal(12, probe.Light(terrain, 16, 31, 16).Sky);
        Assert.Equal(0, probe.Light(terrain, 16, 4, 16).Sky);

        ticket.Dispose();
        world.Tick(2);
        world.Settle();
        Assert.False(terrain.Storage.TryGetChunk(new ChunkCoordinate(0, 1, 0), out _));
        PropagationTests.AssertSame(open, probe.Dump(terrain));
    }

    [Fact]
    public void AChunkWhoseLayerOnlyEmitsLeavesItsColumn()
    {
        using var world = new World(colored: false, terrain: true);
        Probe probe = world.Probe;
        probe.Hold(0, 0, 0);
        IDisposable ticket = probe.Loading.AddTicket(probe.Context, probe.Terrain, new ChunkCoordinate(0, 1, 0), TicketLevel.Loaded);
        world.Settle();

        // The layer has a kind that filters the sky, and no cell of that kind.
        world.Set(0, probe.Terrain, (16, 40, 16, Glow));
        world.Settle();
        Assert.Equal(12, probe.Block(probe.Terrain, 16, 40, 16));
        ticket.Dispose();
        world.Until(() => !probe.Terrain.Storage.TryGetChunk(new ChunkCoordinate(0, 1, 0), out _));
        world.Settle();
        Assert.Equal(0, probe.Block(probe.Terrain, 16, 31, 16));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ChunksThatComeAndGoWhileLayersChangeEndWithTheLightOfAFreshStart(int seed)
    {
        ChunkCoordinate[] chunks = [.. from x in Enumerable.Range(0, 2) from y in Enumerable.Range(0, 3) select new ChunkCoordinate(x, y, 0)];
        var cells = new Dictionary<(int, int, int), byte>[] { [], [] };
        using var world = new World(colored: true, budget: 4_096, terrain: true);
        for (int layer = 0; layer < 2; layer++) world.Sources[layer].OnLoad = Saved(cells[layer]);
        var random = new Random(seed);
        var tickets = new IDisposable?[chunks.Length];
        for (int step = 0; step < 60; step++)
        {
            int at = random.Next(chunks.Length);
            if (random.Next(2) == 0)
            {
                if (tickets[at] is null) tickets[at] = Hold(world, chunks[at]);
                else (tickets[at], _) = (null, Drop(tickets[at]!));
            }
            else if (world.Probe.Terrain.Storage.TryGetChunk(chunks[at], out _))
            {
                int layer = random.Next(2);
                (int x, int y, int z) = ((chunks[at].X * 32) + random.Next(24), (chunks[at].Y * 32) + random.Next(32), random.Next(24));
                byte kind = (byte)random.Next(Effects.Length);
                (int, int, int, byte)[] placed = [.. from dx in Enumerable.Range(0, 8) from dz in Enumerable.Range(0, 8) select (x + dx, y, z + dz, kind)];
                foreach ((int cx, int cy, int cz, byte _) in placed) cells[layer][(cx, cy, cz)] = kind;
                world.Set(layer, world.Probe.Terrain, placed);
            }

            world.Tick(random.Next(1, 4));
        }

        for (int i = 0; i < chunks.Length; i++) tickets[i] ??= Hold(world, chunks[i]);
        world.Settle();

        using var fresh = new World(colored: true, terrain: true);
        for (int layer = 0; layer < 2; layer++) fresh.Sources[layer].OnLoad = Saved(cells[layer]);
        foreach (ChunkCoordinate chunk in chunks) Hold(fresh, chunk);
        fresh.Settle();
        PropagationTests.AssertSame(fresh.Probe.Dump(fresh.Probe.Terrain), world.Probe.Dump(world.Probe.Terrain));

        static IDisposable Hold(World world, ChunkCoordinate chunk) => world.Probe.Loading.AddTicket(world.Probe.Context, world.Probe.Terrain, chunk, TicketLevel.Loaded);

        static bool Drop(IDisposable ticket)
        {
            ticket.Dispose();
            return true;
        }

        static Func<Chunk, (ushort, byte)[]> Saved(Dictionary<(int, int, int), byte> cells) => chunk =>
            [.. cells.Select(c => (Block: new BlockCoordinate(c.Key.Item1, c.Key.Item2, c.Key.Item3), Kind: c.Value)).Where(c => VoxelCoordinates.ToChunk(c.Block) == chunk.Coordinate).Select(c => ((ushort)VoxelCoordinates.ToIndex(c.Block), c.Kind))];
    }

    [Fact]
    public void ALayerThatIsDisposedTakesItsLightAndItsFiltersAway()
    {
        using var world = new World(colored: true);
        Grid grid = world.Probe.CreateGrid();
        world.Probe.Set(grid, (16, 16, 16, world.Probe.State("torch")), (10, 1, 10, world.Probe.State("stone")));
        world.Set(1, grid, (20, 16, 16, Glow));
        world.Tick();
        SortedDictionary<(int, int, int), ushort[]> before = world.Probe.Dump(grid);
        world.Set(0, grid, (18, 16, 16, Glow), (10, 8, 10, Murk), (40, 8, 10, Ember));
        world.Tick();

        LightLayer layer = world.Sources[0].Layer;
        layer.Dispose();
        layer.Dispose();
        world.Tick();
        Assert.True(layer.IsRevoked);
        SortedDictionary<(int, int, int), ushort[]> after = world.Probe.Dump(grid);
        foreach ((var chunk, ushort[] light) in before) Assert.Equal(light, after[chunk]);
        Assert.Equal(new LightLevel(15, 0, 0, 0), world.Probe.Light(grid, 40, 8, 10));

        world.Set(0, grid, (18, 16, 16, Glow));
        world.Tick();
        Assert.Equal(0, world.Probe.Lighting.Backlog.LastTickOperations);
    }

    [Fact]
    public void AChunkWhoseContentIsReplacedReadsItsLayersAgain()
    {
        using var world = new World(colored: false, terrain: true);
        Probe probe = world.Probe;
        probe.Hold(0, 0, 0);
        world.Settle();
        Assert.True(probe.Terrain.Storage.TryGetChunk(default, out Chunk? chunk));

        // The layer changes with the content, and tells nothing. The block placed here goes, as the provider has none.
        probe.Set(probe.Terrain, (1, 10, 1, probe.State("stone")));
        world.Tick();
        world.Sources[0].Write(chunk!, [((ushort)VoxelCoordinates.ToIndex(new BlockCoordinate(16, 10, 16)), Glow)]);
        world.Tick();
        Assert.Equal(0, probe.Block(probe.Terrain, 16, 10, 16));
        Assert.True(probe.Loading.Reload(probe.Terrain, default));
        world.Until(() => probe.Block(probe.Terrain, 16, 10, 16) == 12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LayersThatHoldNothingChangeNoLight(bool colored)
    {
        PropagationTests.AssertSame(Build(layers: false), Build(layers: true));

        SortedDictionary<(int, int, int), ushort[]> Build(bool layers)
        {
            using var world = new World(colored, layers: layers);
            Grid grid = world.Probe.CreateGrid();
            var random = new Random(3);
            string[] names = ["stone", "stone", "torch", "lamp", "mist", "redglass", ""];
            for (int step = 0; step < 4; step++)
            {
                world.Probe.Set(grid, [.. Enumerable.Range(0, 400).Select(_ => (random.Next(64), random.Next(64), random.Next(32))).DistinctBy(at => at).Select(at => (at.Item1, at.Item2, at.Item3, names[random.Next(names.Length)] is { Length: > 0 } name ? world.Probe.State(name) : 0u))]);
                world.Tick();
            }

            world.Settle();
            return world.Probe.Dump(grid);
        }
    }

    [Fact]
    public void FollowingALayerAllocatesNothingOnceWarm()
    {
        using var world = new World(colored: true, developmentMode: false);
        Grid grid = world.Probe.CreateGrid();
        world.Set(0, grid, (16, 16, 16, Glow), (16, 20, 16, Murk));
        world.Tick(3);
        Chunk chunk = grid.Storage.GetOrCreateChunk(default);
        ulong[] all = new ulong[Chunk.Volume / 64];
        Array.Fill(all, ulong.MaxValue);
        (ushort, byte)[] off = [((ushort)VoxelCoordinates.ToIndex(new BlockCoordinate(16, 16, 16)), 0), ((ushort)VoxelCoordinates.ToIndex(new BlockCoordinate(16, 20, 16)), 0)];
        (ushort, byte)[] on = [(off[0].Item1, Glow), (off[1].Item1, Murk)];
        Source source = world.Sources[0];

        // The runtime allocates now and then on its own: a round without any is enough.
        long least = long.MaxValue;
        for (int round = 0; round < 10 && least != 0; round++)
        {
            long allocated = 0;
            for (int i = 0; i < 20; i++)
            {
                source.Write(chunk, i % 2 == 0 ? off : on);
                long before = GC.GetAllocatedBytesForCurrentThread();
                source.Layer.Update(grid, chunk, all);
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                world.Tick();
            }

            least = Math.Min(least, allocated);
        }

        Assert.Equal(0, least);
    }

    [Fact]
    public void ALayerIsAddedBeforeTheStartWithAFirstEffectThatIsNone()
    {
        using var world = new World(colored: false);
        ILighting lighting = world.Probe.Lighting;
        Assert.Throws<ArgumentException>(() => lighting.AddLayer(world.Probe.Context, world.Sources[0], []));
        Assert.Throws<ArgumentException>(() => lighting.AddLayer(world.Probe.Context, world.Sources[0], [new LightEffect(new LightColor(1, 1, 1), LightColor.None)]));
        Assert.Throws<ArgumentException>(() => lighting.AddLayer(world.Probe.Context, world.Sources[0], new LightEffect[LightLayer.MaxKinds + 1]));
        Assert.Throws<InvalidOperationException>(() => lighting.AddLayer(world.Probe.Context, world.Sources[0], Effects));
        Grid grid = world.Probe.CreateGrid();
        Assert.Throws<ArgumentException>(() => world.Sources[0].Layer.Update(grid, grid.Storage.GetOrCreateChunk(default), []));
    }

    // Blocks and layers over four chunks, given in some steps, with cells that change more than once.
    private static SortedDictionary<(int, int, int), ushort[]> Scatter(bool colored, int budget, int steps)
    {
        using var world = new World(colored, budget);
        Grid grid = world.Probe.CreateGrid();
        var random = new Random(20);
        string[] names = ["stone", "stone", "torch", "mist", ""];
        var blocks = new Dictionary<(int, int, int), uint>();
        var layers = new Dictionary<(int, int, int), byte>[] { [], [] };
        for (int step = 0; step < 12; step++)
        {
            var placed = new Dictionary<(int, int, int), uint>();
            var kinds = new Dictionary<(int, int, int), byte>[] { [], [] };
            for (int i = 0; i < 40; i++)
            {
                (int x, int y, int z) = (random.Next(8, 56), random.Next(8, 56), random.Next(4, 28));
                uint state = names[random.Next(names.Length)] is { Length: > 0 } name ? world.Probe.State(name) : 0;
                int layer = random.Next(2);
                byte kind = (byte)random.Next(Effects.Length);
                int size = random.Next(1, 6);
                for (int dx = 0; dx < size; dx++)
                {
                    for (int dz = 0; dz < size; dz++)
                    {
                        if (i % 2 == 0) placed[(x + dx, y, z + dz)] = state;
                        else kinds[layer][(x + dx, y, z + dz)] = kind;
                    }
                }
            }

            foreach (((int, int, int) at, uint state) in placed) blocks[at] = state;
            for (int layer = 0; layer < 2; layer++)
            {
                foreach (((int, int, int) at, byte kind) in kinds[layer]) layers[layer][at] = kind;
            }

            if (steps == 1) continue;
            world.Probe.Set(grid, [.. placed.Select(b => (b.Key.Item1, b.Key.Item2, b.Key.Item3, b.Value))]);
            for (int layer = 0; layer < 2; layer++) world.Set(layer, grid, [.. kinds[layer].Select(k => (k.Key.Item1, k.Key.Item2, k.Key.Item3, k.Value))]);
            world.Tick();
        }

        if (steps == 1)
        {
            world.Probe.Set(grid, [.. blocks.Select(b => (b.Key.Item1, b.Key.Item2, b.Key.Item3, b.Value))]);
            for (int layer = 0; layer < 2; layer++) world.Set(layer, grid, [.. layers[layer].Select(k => (k.Key.Item1, k.Key.Item2, k.Key.Item3, k.Value))]);
        }

        world.Settle();
        return world.Probe.Dump(grid);
    }

    /// <summary>A server with two layers of the same effects.</summary>
    private sealed class World : IDisposable
    {
        private const string BlueLamp = "<Block><Name>BlueLamp</Name><Content><Shape>shape:nobara.model</Shape></Content><Properties><LightEmission>0 0 10</LightEmission></Properties></Block>";

        private readonly LightingHarness _harness;
        private readonly Engine _engine;

        public World(bool colored, int budget = int.MaxValue, bool terrain = false, bool layers = true, bool developmentMode = true)
        {
            _harness = new LightingHarness(colored, LightingHarness.Blocks + BlueLamp, developmentMode, budget)
            {
                ConfigureOwner = probe =>
                {
                    if (terrain) probe.Loading.AddProvider(probe.Context, new TestTerrain(() => probe.State("stone")) { GroundTop = 3 });
                    if (!layers) return;
                    foreach (Source source in Sources) source.Layer = probe.Lighting.AddLayer(probe.Context, source, Effects);
                },
            };
            _engine = _harness.Start();
        }

        public Source[] Sources { get; } = [new(), new()];

        public Probe Probe => _harness.Owner;

        /// <summary>Changes cells once the blocks of the test are there, in chunks that exist then.</summary>
        public void Set(int layer, Grid grid, params (int X, int Y, int Z, byte Kind)[] cells)
        {
            foreach (IGrouping<ChunkCoordinate, (int X, int Y, int Z, byte Kind)> group in cells.GroupBy(c => VoxelCoordinates.ToChunk(new BlockCoordinate(c.X, c.Y, c.Z))))
            {
                Sources[layer].Set(grid, grid.Storage.GetOrCreateChunk(group.Key), [.. group.Select(c => ((ushort)VoxelCoordinates.ToIndex(new BlockCoordinate(c.X, c.Y, c.Z)), c.Kind))]);
            }
        }

        public void Tick(int count = 1) => _harness.Tick(_engine, count);

        public void Until(Func<bool> condition) => _harness.RunUntil(_engine, condition);

        public void Settle()
        {
            Tick();
            _harness.RunUntil(_engine, () => Probe.Loading.PendingChunks == 0 && Probe.Lighting.Backlog.Chunks == 0);
        }

        public void Dispose()
        {
            _engine.Dispose();
            _harness.Dispose();
        }
    }

    /// <summary>A layer that the test writes.</summary>
    private sealed class Source : ILightLayerSource
    {
        private readonly Dictionary<Chunk, byte[]> _kinds = new(ReferenceEqualityComparer.Instance);

        public LightLayer Layer { get; set; } = null!;

        /// <summary>Gets or sets the cells of the chunks that load.</summary>
        public Func<Chunk, (ushort Index, byte Kind)[]> OnLoad { get; set; } = static _ => [];

        public byte GetKind(Chunk chunk, int localIndex) => _kinds.TryGetValue(chunk, out byte[]? kinds) ? kinds[localIndex] : (byte)0;

        public bool CopyKinds(Chunk chunk, Span<byte> kinds)
        {
            Write(chunk, OnLoad(chunk));
            _kinds[chunk].CopyTo(kinds);
            return true;
        }

        public void Set(Grid grid, Chunk chunk, (ushort Index, byte Kind)[] cells)
        {
            Write(chunk, cells);
            ulong[] marks = new ulong[Chunk.Volume / 64];
            foreach ((ushort index, _) in cells) marks[index >> 6] |= 1UL << (index & 63);
            Layer.Update(grid, chunk, marks);
        }

        /// <summary>Writes cells without telling it.</summary>
        public void Write(Chunk chunk, (ushort Index, byte Kind)[] cells)
        {
            if (!_kinds.TryGetValue(chunk, out byte[]? kinds)) _kinds.Add(chunk, kinds = new byte[Chunk.Volume]);
            foreach ((ushort index, byte kind) in cells) kinds[index] = kind;
        }
    }
}
