// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Game;
using Nobara.Save;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Lighting.Tests;

/// <summary>
/// The light that a save keeps with its chunks. Whatever happened to the
/// chunks around one that was not loaded, what comes back ends up equal to
/// the light computed from the blocks alone.
/// </summary>
public sealed class SavedLightTests
{
    private const int Width = 3;
    private const int Height = 2;

    private static readonly ChunkCoordinate[] Area =
    [
        .. from y in Enumerable.Range(0, Height)
           from z in Enumerable.Range(0, Width)
           from x in Enumerable.Range(0, Width)
           select new ChunkCoordinate(x, y, z),
    ];

    private readonly MemoryStorageBackend _backend = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LightComesBackWithItsChunksWithoutBeingComputed(bool colored)
    {
        Dictionary<ChunkCoordinate, ushort[]> expected;
        using (var game = new Game(_backend, create: true, colored: colored))
        {
            game.Load(Area);
            game.Build(new Random(5), 400);
            expected = game.Light();
            Assert.True(game.Save().Succeeded);
            game.Unload(Area);
            game.Load(Area);
            AssertSame(expected, game.Light());
            Assert.Equal(Area.Length, game.Lighting.RestoredChunks);
        }

        using (var game = new Game(_backend, create: false, colored: colored))
        {
            long operations = 0;
            game.Load(Area, () => operations += game.Lighting.Backlog.LastTickOperations);
            AssertSame(expected, game.Light());
            Assert.Equal(Area.Length, game.Lighting.RestoredChunks);
            Assert.True(operations < 20_000, $"{operations} operations to load light that was saved.");
        }

        AssertSame(expected, Compute(colored));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(5, true)]
    public void WhatChangedAroundAnUnloadedChunkIsCorrectedOnceItLoads(int seed, bool colored)
    {
        var random = new Random(seed);
        for (int session = 0; session < 3; session++)
        {
            using var game = new Game(_backend, create: session == 0, colored: colored);
            for (int step = 0; step < 8; step++)
            {
                // Some chunks leave with their light while the others go on changing.
                ChunkCoordinate[] some = [.. Area.Where(_ => random.Next(3) > 0)];
                game.Load(some);
                game.Build(random, 60);
                if (random.Next(2) == 0) Assert.True(game.Save().Succeeded);
                game.Unload([.. some.Where(_ => random.Next(2) == 0)], settle: random.Next(2) == 0);
            }

            // With every chunk loaded, nothing stale remains.
            game.Load(Area);
            Assert.True(game.Save().Succeeded);
            AssertSame(Compute(colored), game.Light());
            Assert.True(game.Lighting.RestoredChunks > 0);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void LightFromAChunkThatLeftInTheSameTickIsCorrected(int lit)
    {
        // Whichever of the two leaves first, the other one is copied with light that it is about to lose.
        ChunkCoordinate[] pair = [new(0, 0, 0), new(1, 0, 0)];
        ChunkCoordinate[] dark = [pair[1 - lit]];
        ChunkCoordinate[] source = [pair[lit]];
        var torch = new BlockCoordinate(lit == 0 ? 31 : 32, 8, 8);
        var beside = new BlockCoordinate(lit == 0 ? 32 : 31, 8, 8);
        using var game = new Game(_backend, create: true);
        game.Load(pair);
        game.Place(torch, "torch");
        game.Place(new BlockCoordinate(beside.X, 20, 20), "stone");
        Assert.Equal(13, game.BlockLight(beside));
        game.Unload(pair, settle: false);

        game.Load(source);
        game.Place(torch, "");
        game.Load(dark);
        Assert.Equal(2, game.Lighting.RestoredChunks);
        Assert.Equal(0, game.BlockLight(beside));
    }

    [Fact]
    public void ADistributionThatDoesNotSaveLightComputesItAgain()
    {
        Dictionary<ChunkCoordinate, ushort[]> expected;
        using (var game = new Game(_backend, create: true))
        {
            game.Load(Area);
            game.Build(new Random(9), 200);
            expected = game.Light();
            Assert.True(game.Save().Succeeded);
        }

        using (var game = new Game(_backend, create: false, save: false))
        {
            game.Load(Area);
            AssertSame(expected, game.Light());
            Assert.Equal(0, game.Lighting.RestoredChunks);

            // The light of the save goes as its chunks are written: it would be stale later.
            game.Place(new BlockCoordinate(5, 5, 5), "torch");
            Assert.True(game.Save().Succeeded);
        }

        using (var game = new Game(_backend, create: false))
        {
            game.Load([new ChunkCoordinate(0, 0, 0)]);
            Assert.Equal(0, game.Lighting.RestoredChunks);
        }
    }

    [Fact]
    public void LightThatNoLongerFitsTheBlocksIsComputedAgain()
    {
        using (var game = new Game(_backend, create: true))
        {
            game.Load(Area);
            game.Build(new Random(12), 200);
            Assert.True(game.Save().Succeeded);
        }

        // The torch of a later version of the game is dimmer, so the chunks that hold one are computed again.
        string dimmer = LightingHarness.Blocks.Replace("<LightEmission>14</LightEmission>", "<LightEmission>6</LightEmission>", StringComparison.Ordinal);
        using (var game = new Game(_backend, create: false, blocks: dimmer))
        {
            game.Load(Area);
            AssertSame(Compute(colored: false, dimmer), game.Light());
        }

        // Colors were turned on: no light fits.
        using (var game = new Game(_backend, create: false, colored: true))
        {
            game.Load(Area);
            Assert.Equal(0, game.Lighting.RestoredChunks);
            AssertSame(Compute(colored: true), game.Light());
        }

        // A server without nLighting changed the blocks: the save kept the light of the old ones.
        using (var game = new Game(_backend, create: false, lighting: false))
        {
            game.Load(Area);
            game.Build(new Random(13), 100);
            Assert.True(game.Save().Succeeded);
        }

        using (var game = new Game(_backend, create: false))
        {
            game.Load(Area);
            AssertSame(Compute(colored: false), game.Light());
        }
    }

    [Fact]
    public void LightIsTakenBackOnlyWhenTheLayersDoTheSameToIt()
    {
        var layer = new SavedLayer();
        Dictionary<ChunkCoordinate, ushort[]> expected;
        using (var game = new Game(_backend, create: true, layer: layer))
        {
            game.Load(Area);
            game.Build(new Random(7), 200);

            // A lake that filters over two chunks, in one of which something glows.
            game.Set(layer, from x in Enumerable.Range(20, 24) from y in Enumerable.Range(3, 9) from z in Enumerable.Range(4, 20) select (new BlockCoordinate(x, y, z), (byte)1));
            game.Set(layer, [(new BlockCoordinate(24, 5, 8), 2)]);
            expected = game.Light();
            Assert.True(game.Save().Succeeded);
        }

        using (var game = new Game(_backend, create: false, layer: layer))
        {
            long operations = 0;
            game.Load(Area, () => operations += game.Lighting.Backlog.LastTickOperations);
            AssertSame(expected, game.Light());
            Assert.Equal(Area.Length, game.Lighting.RestoredChunks);
            Assert.True(operations < 20_000, $"{operations} operations to load light that was saved.");
        }

        // One cell differs from what the light was computed for: only its chunk is computed again.
        layer.Kinds[default][VoxelCoordinates.ToIndex(new BlockCoordinate(24, 5, 8))] = 1;
        using (var game = new Game(_backend, create: false, layer: layer))
        {
            game.Load(Area);
            Assert.Equal(Area.Length - 1, game.Lighting.RestoredChunks);
            AssertSame(Compute(colored: false, layer: layer), game.Light());
        }

        // Without the layer, the light of the chunks that held it no longer fits.
        using (var game = new Game(_backend, create: false))
        {
            game.Load(Area);
            Assert.Equal(Area.Length - 2, game.Lighting.RestoredChunks);
            AssertSame(Compute(colored: false), game.Light());
        }
    }

    // The light of the area in the save, computed from its blocks.
    private Dictionary<ChunkCoordinate, ushort[]> Compute(bool colored, string blocks = LightingHarness.Blocks, SavedLayer? layer = null)
    {
        _backend.Copy("Alpha", "Copy");
        using var game = new Game(_backend, create: false, colored: colored, save: false, blocks: blocks, world: "Copy", layer: layer);
        game.Load(Area);
        Assert.Equal(0, game.Lighting.RestoredChunks);
        return game.Light();
    }

    private static void AssertSame(Dictionary<ChunkCoordinate, ushort[]> expected, Dictionary<ChunkCoordinate, ushort[]> actual)
    {
        foreach (ChunkCoordinate chunk in Area)
        {
            int at = expected[chunk].AsSpan().CommonPrefixLength(actual[chunk]);
            Assert.True(at == LightChunk.Volume, at == LightChunk.Volume ? null : $"{chunk}, cell ({at & 31}, {at >> 10}, {(at >> 5) & 31}): {expected[chunk][at]:X4} expected, {actual[chunk][at]:X4} found.");
        }
    }

    /// <summary>A layer whose cells stay from game to game, as if they were saved: the kind 1 filters, and the kind 2 emits.</summary>
    private sealed class SavedLayer : ILightLayerSource
    {
        public Dictionary<ChunkCoordinate, byte[]> Kinds { get; } = [];

        public LightLayer Layer { get; private set; } = null!;

        public void Add(ModuleContext context) =>
            Layer = context.Resolve<ILighting>().AddLayer(context, this, [default, new LightEffect(LightColor.None, new LightColor(1, 1, 1)), new LightEffect(new LightColor(13, 13, 13), LightColor.None)]);

        public byte GetKind(Chunk chunk, int localIndex) => Kinds.TryGetValue(chunk.Coordinate, out byte[]? kinds) ? kinds[localIndex] : (byte)0;

        public bool CopyKinds(Chunk chunk, Span<byte> kinds)
        {
            if (!Kinds.TryGetValue(chunk.Coordinate, out byte[]? held)) return false;
            held.CopyTo(kinds);
            return true;
        }
    }

    /// <summary>A server that saves a small area of terrain, with or without nLighting.</summary>
    private sealed class Game : IDisposable
    {
        private readonly SaveHarness _harness;
        private readonly Engine _engine;
        private readonly Dictionary<ChunkCoordinate, ChunkTicket> _tickets = [];

        public Game(IStorageBackend backend, bool create, bool colored = false, bool save = true, bool lighting = true, string blocks = LightingHarness.Blocks, string world = "Alpha", SavedLayer? layer = null)
        {
            _harness = new SaveHarness { WithSession = true, Resources = SaveHarness.Compile(blocks) };
            _harness.Backends.Add(backend);
            if (lighting)
            {
                _harness.Modules.Add((LightingModule.Id, typeof(LightingModule)));
                _harness.Setting(LightingSettings.Color, colored ? "true" : "false").Setting(LightingSettings.Save, save ? "true" : "false");
            }

            if (layer is not null) _harness.OnInitialize = layer.Add;
            _harness.Setting("voxel.unloadDelay", "0");
            _harness.ChooseWorld = saves =>
            {
                if (create) saves.CreateInNextSession(world);
                else saves.OpenInNextSession(world);
            };
            _engine = _harness.Start();
        }

        public Lighting Lighting => (Lighting)_harness.Context.Resolve<ILighting>();

        private bool HasLighting => _harness.Context.IsModuleActive(LightingModule.Id);

        private Grid Terrain => _harness.Context.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException("No terrain.");

        public void Load(ChunkCoordinate[] chunks, Action? eachTick = null)
        {
            foreach (ChunkCoordinate chunk in chunks)
            {
                if (!_tickets.ContainsKey(chunk)) _tickets.Add(chunk, _harness.Context.Resolve<IChunkLoading>().AddTicket(_harness.Context, Terrain, chunk, TicketLevel.Loaded));
            }

            _harness.TickUntil(_engine, () =>
            {
                eachTick?.Invoke();
                return Array.TrueForAll(chunks, c => Terrain.Storage.TryGetChunk(c, out _));
            });
            Settle(eachTick);
        }

        public void Unload(ChunkCoordinate[] chunks, bool settle = true)
        {
            foreach (ChunkCoordinate chunk in chunks)
            {
                _tickets[chunk].Dispose();
                _tickets.Remove(chunk);
            }

            _harness.TickUntil(_engine, () => Array.TrueForAll(chunks, c => !Terrain.Storage.TryGetChunk(c, out _)));
            if (settle) Settle();
        }

        /// <summary>Places blocks at random in the chunks loaded: walls, sources, filters, and air.</summary>
        public void Build(Random random, int count)
        {
            ChunkCoordinate[] loaded = [.. _tickets.Keys];
            string[] blocks = ["stone", "stone", "torch", "lamp", "redlamp", "blueglass", "mist", ""];
            var placements = new List<BlockPlacement>();
            for (int i = 0; i < count && loaded.Length > 0; i++)
            {
                ChunkCoordinate chunk = loaded[random.Next(loaded.Length)];
                BlockCoordinate at = VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(random.Next(32), random.Next(32), random.Next(32)));
                uint state = StateOf(blocks[random.Next(blocks.Length)]);

                // Slabs of 6 blocks, near the borders as elsewhere, so that the light is not only the open sky.
                int size = random.Next(4) == 0 ? 6 : 1;
                for (int x = 0; x < size; x++)
                {
                    for (int z = 0; z < size; z++)
                    {
                        var block = new BlockCoordinate(at.X + x, at.Y, at.Z + z);
                        if (_tickets.ContainsKey(VoxelCoordinates.ToChunk(block))) placements.Add(new BlockPlacement(block, state));
                    }
                }
            }

            if (placements.Count == 0) return;
            Place([.. placements]);
            Settle();
        }

        public void Place(BlockCoordinate block, string name)
        {
            Place([new BlockPlacement(block, StateOf(name))]);
            Settle();
        }

        public void Set(SavedLayer layer, IEnumerable<(BlockCoordinate Block, byte Kind)> cells)
        {
            foreach (IGrouping<ChunkCoordinate, (BlockCoordinate Block, byte Kind)> group in cells.GroupBy(c => VoxelCoordinates.ToChunk(c.Block)))
            {
                if (!layer.Kinds.TryGetValue(group.Key, out byte[]? kinds)) layer.Kinds.Add(group.Key, kinds = new byte[Chunk.Volume]);
                ulong[] marks = new ulong[Chunk.Volume / 64];
                foreach ((BlockCoordinate block, byte kind) in group)
                {
                    int index = VoxelCoordinates.ToIndex(block);
                    kinds[index] = kind;
                    marks[index >> 6] |= 1UL << (index & 63);
                }

                Assert.True(Terrain.Storage.TryGetChunk(group.Key, out Chunk? chunk));
                layer.Layer.Update(Terrain, chunk!, marks);
            }

            Settle();
        }

        public SavePointResult Save()
        {
            Task<SavePointResult> point = _harness.Context.Resolve<IWorldSaves>().RequestPoint();
            _harness.TickUntil(_engine, () => point.IsCompleted);
            return point.Result;
        }

        public int BlockLight(BlockCoordinate block) => Lighting.TryGetLight(Terrain, block, out LightLevel light) ? light.Block : -1;

        public Dictionary<ChunkCoordinate, ushort[]> Light() => _tickets.Keys.ToDictionary(c => c, c =>
        {
            ushort[] values = new ushort[LightChunk.Volume];
            Assert.True(Lighting.TryGetChunk(Terrain, c, out LightChunk? chunk));
            chunk!.CopyTo(values);
            return values;
        });

        public void Dispose()
        {
            _engine.Dispose();
            _harness.Dispose();
        }

        // A batch does not place over a block: what is there is broken first. The last block given for a cell wins.
        private void Place(BlockPlacement[] placements)
        {
            IVoxelBatches batches = _harness.Context.Resolve<IVoxelBatches>();
            Dictionary<BlockCoordinate, uint> wanted = [];
            foreach (BlockPlacement placement in placements) wanted[placement.Position] = placement.State;
            BlockCoordinate[] occupied = [.. wanted.Keys.Where(block => Terrain.GetBlock(block) != 0)];
            if (occupied.Length > 0) batches.Break(Terrain, BlockActor.OfCommand("test"), BlockCause.Command, occupied);
            _harness.TickUntil(_engine, () => Array.TrueForAll(occupied, block => Terrain.GetBlock(block) == 0));
            BlockPlacement[] placed = [.. wanted.Where(w => w.Value != 0).Select(w => new BlockPlacement(w.Key, w.Value))];
            if (placed.Length > 0) batches.Place(Terrain, BlockActor.OfCommand("test"), BlockCause.Command, placed);
            _harness.TickUntil(_engine, () => Array.TrueForAll(placed, p => Terrain.GetBlock(p.Position) == p.State));
        }

        private uint StateOf(string name) => name.Length == 0 ? 0 : _harness.Context.Resolve<IBlockRegistry>().Get("block:example.save." + name).FirstState;

        private void Settle(Action? eachTick = null)
        {
            _harness.Tick(_engine);
            eachTick?.Invoke();
            if (HasLighting) _harness.TickUntil(_engine, () =>
            {
                eachTick?.Invoke();
                return Lighting.Backlog.Chunks == 0;
            });
        }
    }
}
