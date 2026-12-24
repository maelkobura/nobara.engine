// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Voxel.Tests;

/// <summary>How the chunks that providers produced enter the world: a number of them at each tick, the nearest first.</summary>
public sealed class ChunkApplicationTests : IDisposable
{
    private const string Blocks = """
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Leaves</Name><Content><Shape>shape:nobara.cube</Shape><Opacity>cutout</Opacity></Content></Block>
        """;

    private readonly VoxelHarness _harness = new();
    private readonly List<ChunkCoordinate> _loaded = [];
    private GroundProvider _provider = null!;
    private ChunkProviderHandle _handle = null!;

    public ChunkApplicationTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle(Blocks);
        _harness.ConfigureOwner = probe =>
        {
            _provider = new GroundProvider(() => Stone(probe));
            _handle = probe.Loading.AddProvider(probe.Context, _provider);
            probe.Loading.SubscribeResidency(probe.Context, change =>
            {
                if (change.Kind == ChunkResidencyKind.Loaded && change.Grid.IsTerrain) _loaded.Add(change.Chunk);
            });
        };
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void AThousandChunksReadyAtOnceEnterWithinTheBudgetTheNearestFirst()
    {
        using Engine engine = Start(chunksPerTick: 64, productions: 2000);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        var area = new ChunkArea(7, 3);
        Assert.True(area.Count >= 1000);
        using AreaTicket ticket = probe.Loading.AddAreaTicket(probe.Context, terrain, WorldPosition.FromBlocks(16, 16, 16), area, TicketLevel.Loaded);
        WaitUntilReady(engine, area.Count);
        Assert.Empty(_loaded);
        Assert.Equal(area.Count, probe.Loading.PendingChunks);

        int ticks = 0;
        while (_loaded.Count < area.Count)
        {
            int before = _loaded.Count;
            _harness.Tick(engine);
            ticks++;
            Assert.Equal(Math.Min(64, area.Count - before), _loaded.Count - before);
            Assert.Equal(area.Count - _loaded.Count, probe.Loading.PendingChunks);
        }

        Assert.Equal((area.Count + 63) / 64, ticks);
        int[] distances = [.. _loaded.Select(chunk => (chunk.X * chunk.X) + (chunk.Y * chunk.Y) + (chunk.Z * chunk.Z))];
        Assert.Equal(distances.Order(), distances);
        Assert.Equal(area.Count, _provider.Produced);
    }

    [Fact]
    public void TheResultsThatWaitFollowTheTicketsOfNow()
    {
        using Engine engine = Start(chunksPerTick: 1, productions: 100);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        using ChunkTicket near = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(0, 0, 0), TicketLevel.Loaded);
        using ChunkTicket far = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(50, 0, 0), TicketLevel.Loaded);
        WaitUntilReady(engine, 2);
        using ChunkTicket active = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(50, 0, 0), TicketLevel.Active);
        _harness.Tick(engine);
        Assert.Equal([new ChunkCoordinate(50, 0, 0)], _loaded);
        _harness.Tick(engine);
        Assert.Equal(new ChunkCoordinate(0, 0, 0), _loaded[1]);
    }

    [Fact]
    public void ChunksOfAirThatNoProviderTakesCountTowardTheBudget()
    {
        using Engine engine = Start(chunksPerTick: 10);
        Probe probe = _harness.Owner;
        _handle.Dispose();
        var area = new ChunkArea(2, 1);
        using AreaTicket ticket = probe.Loading.AddAreaTicket(probe.Context, Terrain(probe), WorldPosition.FromBlocks(16, 16, 16), area, TicketLevel.Loaded);
        for (int expected = 10; expected < area.Count; expected += 10)
        {
            _harness.Tick(engine);
            Assert.Equal(expected, _loaded.Count);
            Assert.Equal(area.Count - expected, probe.Loading.PendingChunks);
        }

        _harness.Tick(engine);
        Assert.Equal(area.Count, _loaded.Count);
        Assert.Equal(0, probe.Loading.PendingChunks);
    }

    [Fact]
    public void BatchesKeepTheirOrderOverChunksThatEnterOneByOne()
    {
        using Engine engine = Start(chunksPerTick: 1, productions: 100);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        const int count = 6;
        var tickets = new List<ChunkTicket>();
        for (int x = 0; x < count; x++) tickets.Add(probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(x, -1, 0), TicketLevel.Loaded));
        WaitUntilReady(engine, count);

        // The second batch of each cell wins; one batch covers the first and the last chunk, and waits for both.
        uint leaves = probe.Blocks.Get("block:example.loading.leaves").DefaultState;
        var handles = new List<VoxelBatchHandle>();
        for (int x = 0; x < count; x++) handles.Add(Write(probe, terrain, leaves, x * 32));
        for (int x = 0; x < count; x++) handles.Add(Write(probe, terrain, 0, x * 32));
        VoxelBatchHandle both = Write(probe, terrain, leaves, 1, ((count - 1) * 32) + 1);
        for (int tick = 1; tick <= count; tick++)
        {
            _harness.Tick(engine);
            Assert.Equal(tick, _loaded.Count);
            Assert.False(both.IsCompleted);
            for (int x = 0; x < count; x++)
            {
                // A batch applies at the tick after its chunk entered, as it is asked before the results of the tick.
                bool entered = _loaded.IndexOf(new ChunkCoordinate(x, -1, 0)) is >= 0 and int at && at < tick - 1;
                Assert.Equal(entered, handles[x].IsCompleted);
                Assert.Equal(entered, handles[x + count].IsCompleted);
            }
        }

        _harness.Tick(engine);
        Assert.True(both.IsCompleted);
        Assert.All(handles, handle => Assert.True(handle.IsCompleted));
        for (int x = 0; x < count; x++)
        {
            Assert.Equal(0u, terrain.GetBlock(new BlockCoordinate(x * 32, -1, 0)));
            Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate((x * 32) + 2, -1, 0)));
        }

        Assert.Equal(leaves, terrain.GetBlock(new BlockCoordinate(1, -1, 0)));
        Assert.Equal(leaves, terrain.GetBlock(new BlockCoordinate(((count - 1) * 32) + 1, -1, 0)));
        foreach (ChunkTicket ticket in tickets) ticket.Dispose();
    }

    [Fact]
    public void AResultWhoseChunkLostItsTicketsIsDropped()
    {
        int applied = 0;
        using Engine engine = Start(chunksPerTick: 1, productions: 100);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Applied = () => applied++;
        var tickets = new List<ChunkTicket>();
        for (int x = 0; x < 5; x++) tickets.Add(probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(x, 0, 0), TicketLevel.Loaded));
        WaitUntilReady(engine, 5);
        _harness.Tick(engine);
        Assert.Single(_loaded);
        Assert.Equal(4, probe.Loading.PendingChunks);

        foreach (ChunkTicket ticket in tickets) ticket.Dispose();
        _harness.Tick(engine, 3);
        Assert.Single(_loaded);
        Assert.Equal(1, applied);
        Assert.Equal(0, probe.Loading.PendingChunks);
        Assert.Equal(0, Loader(probe).ReadyChunks);
        for (int x = 0; x < 5; x++)
        {
            var chunk = new ChunkCoordinate(x, 0, 0);
            Assert.Equal(_loaded.Contains(chunk) ? ChunkLoadState.Loaded : ChunkLoadState.NotLoaded, probe.Loading.GetStatus(terrain, chunk).State);
        }

        // Asked again, the chunk is produced again.
        ChunkCoordinate dropped = Enumerable.Range(0, 5).Select(x => new ChunkCoordinate(x, 0, 0)).First(chunk => !_loaded.Contains(chunk));
        using ChunkTicket again = probe.Loading.AddTicket(probe.Context, terrain, dropped, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, dropped).IsLoaded);
        Assert.Equal(6, _provider.Produced);
    }

    [Fact]
    public void AChunkThatLosesItsTicketsWhileAJobPreparesItIsDropped()
    {
        int applied = 0;
        using var gate = new ManualResetEventSlim(false);
        using Engine engine = Start(chunksPerTick: 64);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        (_provider.Gate, _provider.Applied) = (gate, () => applied++);
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, default, TicketLevel.Loaded);
        _harness.Tick(engine);
        Assert.Equal(ChunkLoadState.Loading, probe.Loading.GetStatus(terrain, default).State);
        ticket.Dispose();
        _harness.Tick(engine, 2);
        Assert.Equal(1, probe.Loading.PendingChunks);

        gate.Set();
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal(0, applied);
        Assert.Empty(_loaded);
        Assert.False(terrain.Storage.TryGetChunk(default, out _));
        Assert.Equal(ChunkLoadState.NotLoaded, probe.Loading.GetStatus(terrain, default).State);
    }

    [Fact]
    public void TheEndOfTheSessionWaitsForThePreparationUnderWayAndDropsIt()
    {
        int applied = 0;
        using var gate = new ManualResetEventSlim(false);
        using Engine engine = Start(chunksPerTick: 64);
        Probe probe = _harness.Owner;
        (_provider.Gate, _provider.Applied) = (gate, () => applied++);
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, Terrain(probe), default, TicketLevel.Loaded);
        _harness.Tick(engine);
        ticket.Dispose();
        probe.Sessions.End();
        using var opening = new Timer(_ => gate.Set(), null, dueTime: 50, period: Timeout.Infinite);
        _harness.Tick(engine, 2);
        Assert.True(gate.IsSet);
        Assert.Equal(1, _provider.Produced);
        Assert.Equal(0, applied);
        Assert.Empty(_loaded);
        Assert.Equal(0, probe.Loading.PendingChunks);
    }

    [Fact]
    public void AChunkHeldAgainWhileItsResultWaitsTakesIt()
    {
        using Engine engine = Start(chunksPerTick: 1, productions: 100);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        using ChunkTicket first = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(0, 0, 0), TicketLevel.Active);
        ChunkTicket second = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(1, 0, 0), TicketLevel.Loaded);
        WaitUntilReady(engine, 2);
        _harness.Tick(engine);
        second.Dispose();
        using ChunkTicket back = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(1, 0, 0), TicketLevel.Loaded);
        _harness.Tick(engine);
        Assert.True(probe.Loading.GetStatus(terrain, new ChunkCoordinate(1, 0, 0)).IsLoaded);
        Assert.Equal(2, _provider.Produced);
    }

    [Fact]
    public void AResultWhoseProviderIsGoneIsAskedOfTheNext()
    {
        using Engine engine = Start(chunksPerTick: 1, productions: 100);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        using ChunkTicket first = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(9, 0, 0), TicketLevel.Active);
        using ChunkTicket second = probe.Loading.AddTicket(probe.Context, terrain, default, TicketLevel.Loaded);
        WaitUntilReady(engine, 2);
        _harness.Tick(engine);
        _handle.Dispose();
        var other = new GroundProvider(() => Stone(probe)) { Layers = 3 };
        using ChunkProviderHandle handle = probe.Loading.AddProvider(probe.Context, other);
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal(1, other.Produced);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(5, 2, 5)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChunkUnloadedDuringItsReloadLoadsAgainWhenHeld(bool heldDuringTheJob)
    {
        _harness.VoxelDefaults[VoxelSettings.UnloadDelay] = "0";
        using var gate = new ManualResetEventSlim(false);
        using Engine engine = Start(chunksPerTick: 64);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, default, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        _provider.Gate = gate;
        Assert.True(probe.Loading.Reload(terrain, default));
        _harness.Tick(engine);
        ticket.Dispose();
        _harness.Tick(engine, 2);
        Assert.False(terrain.Storage.TryGetChunk(default, out _));

        ChunkTicket? again = heldDuringTheJob ? probe.Loading.AddTicket(probe.Context, terrain, default, TicketLevel.Loaded) : null;
        _harness.Tick(engine, 2);
        gate.Set();
        _provider.Layers = 3;
        if (again is null)
        {
            RunUntil(engine, () => probe.Loading.PendingChunks == 0);
            Assert.Equal(ChunkLoadState.NotLoaded, probe.Loading.GetStatus(terrain, default).State);
            again = probe.Loading.AddTicket(probe.Context, terrain, default, TicketLevel.Loaded);
        }

        RunUntil(engine, () => probe.Loading.GetStatus(terrain, default).IsLoaded);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(5, 2, 5)));
        Assert.Equal(0, probe.Loading.PendingChunks);
        again.Dispose();
    }

    [Fact]
    public void AReloadAskedWhileAResultWaitsFollowsIt()
    {
        using Engine engine = Start(chunksPerTick: 1, productions: 100);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        var reloaded = new ChunkCoordinate(0, 0, 0);
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, reloaded, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);

        // The active chunk goes first: the new content of the other one waits.
        using ChunkTicket active = probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(9, 0, 0), TicketLevel.Active);
        _provider.Layers = 3;
        Assert.True(probe.Loading.Reload(terrain, reloaded));
        WaitUntilReady(engine, 2);
        _harness.Tick(engine);
        Assert.Equal(1, Loader(probe).ReadyChunks);
        Assert.Equal(0u, terrain.GetBlock(new BlockCoordinate(5, 2, 5)));

        _provider.Layers = 5;
        Assert.True(probe.Loading.Reload(terrain, reloaded));
        _harness.Tick(engine);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(5, 2, 5)));
        Assert.Equal(0u, terrain.GetBlock(new BlockCoordinate(5, 4, 5)));
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(5, 4, 5)));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out int height));
        Assert.Equal(4, height);
    }

    [Fact]
    public void TheEndOfTheSessionDropsTheResultsThatWait()
    {
        int applied = 0;
        using Engine engine = Start(chunksPerTick: 1, productions: 100);
        Probe probe = _harness.Owner;
        _provider.Applied = () => applied++;
        ChunkTicket[] tickets = [.. Enumerable.Range(0, 5).Select(x => probe.Loading.AddTicket(probe.Context, Terrain(probe), new ChunkCoordinate(x, 0, 0), TicketLevel.Loaded))];
        WaitUntilReady(engine, 5);
        _harness.Tick(engine);
        Assert.Equal(1, applied);

        // Results wait, and another chunk is being prepared or just was.
        ChunkTicket late = probe.Loading.AddTicket(probe.Context, Terrain(probe), new ChunkCoordinate(9, 0, 0), TicketLevel.Loaded);
        _harness.Tick(engine);
        Assert.Equal(2, applied);
        foreach (ChunkTicket ticket in tickets) ticket.Dispose();
        late.Dispose();
        probe.Sessions.End();
        _harness.Tick(engine, 2);
        Assert.Equal(2, applied);
        Assert.Equal(0, probe.Loading.PendingChunks);
        Assert.Equal(0, Loader(probe).ReadyChunks);

        probe.Sessions.Start();
        _harness.Tick(engine, 2);
        _loaded.Clear();
        using ChunkTicket next = probe.Loading.AddTicket(probe.Context, Terrain(probe), new ChunkCoordinate(3, 0, 0), TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal([new ChunkCoordinate(3, 0, 0)], _loaded);
    }

    [Fact]
    public void ASessionStartsOnceItsActiveChunksEnteredOneByOne()
    {
        AreaTicket? simulation = null;
        var area = new ChunkArea(2, 1);
        _harness.ConfigureOwner += probe =>
        {
            probe.Sessions.SubscribeStarting(probe.Context, _ => simulation = probe.Loading.AddAreaTicket(probe.Context, Terrain(probe), WorldPosition.FromBlocks(16, 16, 16), area, TicketLevel.Active));
            probe.Sessions.SubscribeStarted(probe.Context, _ => Assert.Equal(area.Count, _loaded.Count));
        };
        _harness.VoxelDefaults[VoxelSettings.ChunksPerTick] = "1";
        using Engine engine = _harness.Start();
        RunUntil(engine, () => _harness.Owner.Sessions.State == SessionState.Active);
        Assert.Equal(area.Count, _loaded.Count);
        simulation!.Dispose();
    }

    [Fact]
    public void AFilteredSubscriptionReceivesOnlyTheChunksThatHoldItsBlocks()
    {
        var stone = new List<(ChunkCoordinate Chunk, int Count)>();
        int leaves = 0;
        _harness.ConfigureOwner += probe =>
        {
            probe.Batches.Subscribe(probe.Context, notification => stone.Add((notification.Chunk, notification.Changes.Count)), probe.Blocks.Get("block:example.loading.stone"));
            probe.Batches.Subscribe(probe.Context, _ => leaves++, probe.Blocks.Get("block:example.loading.leaves"));
        };
        using Engine engine = Start(chunksPerTick: 64);
        Probe probe = _harness.Owner;
        using ChunkTicket ground = probe.Loading.AddTicket(probe.Context, Terrain(probe), new ChunkCoordinate(0, 0, 0), TicketLevel.Loaded);
        using ChunkTicket sky = probe.Loading.AddTicket(probe.Context, Terrain(probe), new ChunkCoordinate(0, 1, 0), TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal([(new ChunkCoordinate(0, 0, 0), 1024)], stone);
        Assert.Equal(0, leaves);
    }

    [Fact]
    public void AnAppliedChunkAllocatesItsOwnObjectsAndNothingOfTheSizeOfItsBlocks()
    {
        _harness.VoxelDefaults[VoxelSettings.UnloadDelay] = "0";
        long cells = 0;
        _harness.ConfigureOwner += probe => probe.Batches.Subscribe(probe.Context, notification =>
        {
            for (int i = 0; i < notification.Changes.Count; i++) cells += notification.Changes[i].NewState;
        });
        using Engine engine = Start(chunksPerTick: 64);
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Layers = 20;
        var area = new ChunkArea(3, 1);
        long least = long.MaxValue;
        for (int round = 0; round < 6; round++)
        {
            using (AreaTicket ticket = probe.Loading.AddAreaTicket(probe.Context, terrain, WorldPosition.FromBlocks(16 + (round * 1024), 16, 16), area, TicketLevel.Loaded))
            {
                WaitUntilReady(engine, 0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                while (probe.Loading.PendingChunks > 0) _harness.Tick(engine);
                least = Math.Min(least, (GC.GetAllocatedBytesForCurrentThread() - before) / area.Count);
            }

            _harness.Tick(engine, 3);
        }

        // The changes of one chunk alone, as a list, took more than 700 KB.
        Assert.NotEqual(0, cells);
        Assert.True(least < 4096, $"{least} bytes per chunk.");
    }

    private Engine Start(int chunksPerTick, int productions = 0)
    {
        _harness.VoxelDefaults[VoxelSettings.ChunksPerTick] = chunksPerTick.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Loader(_harness.Owner).ProductionLimit = productions;
        return engine;
    }

    // One tick asks the provider for every chunk; the workers then end them all while no tick runs.
    private void WaitUntilReady(Engine engine, int count)
    {
        _harness.Tick(engine);
        ChunkLoader loader = Loader(_harness.Owner);
        Assert.True(SpinWait.SpinUntil(() => loader.ReadyChunks >= count, TimeSpan.FromSeconds(30)), $"{loader.ReadyChunks} chunks are ready.");
    }

    private void RunUntil(Engine engine, Func<bool> condition) => LoadingTests.RunUntil(_harness, engine, condition);

    private static ChunkLoader Loader(Probe probe) => (ChunkLoader)probe.Loading;

    private static uint Stone(Probe probe) => probe.Blocks.Get("block:example.loading.stone").DefaultState;

    private static Grid Terrain(Probe probe)
    {
        Assert.True(probe.Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain));
        return terrain!;
    }

    private static VoxelBatchHandle Write(Probe probe, Grid terrain, uint state, params int[] columns)
    {
        var batch = new BlockBatch { Cause = BlockCause.Command };
        foreach (int x in columns) batch.Add(new BlockChange(new BlockPosition(terrain.Identifier, x, -1, 0), 0, state));
        return probe.Batches.SubmitTechnical(batch);
    }

    /// <summary>Stone below the origin and in the lowest layers of the chunks at the origin; air above.</summary>
    private sealed class GroundProvider(Func<uint> stone) : IChunkContentProvider
    {
        private uint _stone;
        private int _produced;

        public int Layers { get; set; } = 1;

        public Action? Applied { get; set; }

        public ManualResetEventSlim? Gate { get; set; }

        public int Produced => Volatile.Read(ref _produced);

        public ChunkOffer Offer(in ChunkRequest request)
        {
            _stone = stone();
            return request.IsTerrain ? ChunkOffer.Accepted : ChunkOffer.Declined;
        }

        [HotPath]
        public void Produce(in ChunkRequest request, ChunkContent content)
        {
            Gate?.Wait();
            if (request.Chunk.Y < 0) content.States.Fill(_stone);
            else if (request.Chunk.Y == 0) content.States[..(Layers * 1024)].Fill(_stone);
            content.Applied = Applied;
            Interlocked.Increment(ref _produced);
        }
    }
}
