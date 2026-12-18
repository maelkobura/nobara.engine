// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Voxel.Tests;

public sealed class ChunkContentTests : IDisposable
{
    private const string Blocks = """
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        """;

    private const int Layer = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    private static readonly ChunkCoordinate Origin = new(0, 0, 0);

    private readonly VoxelHarness _harness = new();

    private readonly DenseChannelDefinition _light = new("example.light", DenseChannelBits.Eight);

    private readonly BlockDataType<string> _label = new(
        "example.label",
        static (value, writer) => Encoding.UTF8.GetBytes(value, writer),
        static source => Encoding.UTF8.GetString(source));

    private ContentProvider _provider = null!;

    private ChunkProviderHandle _handle = null!;

    private readonly List<VoxelBatchNotification> _notifications = [];

    public ChunkContentTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle(Blocks);
        _harness.ConfigureOwner = probe =>
        {
            _provider = new ContentProvider(() => probe.Blocks.Get("block:example.loading.stone").DefaultState);
            _handle = probe.Loading.AddProvider(probe.Context, _provider, priority: 1);
            probe.Batches.Subscribe(probe.Context, _notifications.Add);
        };
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void AContentProviderDeliversBlocksVersionMetadataTicksAndHeights()
    {
        var ticks = new List<BlockTick>();
        _harness.ConfigureOwner += probe => probe.Hooks.Subscribe(probe.Context, probe.Hooks.ScheduledTick, probe.Blocks.Get("block:example.loading.stone"), new Recorder(ticks));
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        ulong clock = probe.Time.GetClock(DimensionId.Default);
        int soon = VoxelCoordinates.ToIndex(new LocalBlockCoordinate(3, 0, 4));
        int late = VoxelCoordinates.ToIndex(new LocalBlockCoordinate(4, 0, 4));
        _provider.Version = 77;
        _provider.Decoration = new Decoration(_light, _label, [(soon, clock + 2), (late, clock + 100_000)], heightAt: 7 + (9 * 32), height: 900);

        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Active);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);

        Chunk chunk = Resident(terrain);
        Assert.Equal(77u, chunk.Version);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(5, 0, 5)));
        Assert.Equal(0u, terrain.GetBlock(new BlockCoordinate(5, 1, 5)));
        Assert.False(chunk.IsNatural(1));
        Assert.True(chunk.IsNatural(2));
        Assert.Equal(200u, chunk.GetChannel(_light, 5));
        Assert.Equal(0u, chunk.GetChannel(_light, 6));
        Assert.Equal("sign", chunk.GetBlockData(_label, 8));
        Assert.Equal(2, probe.Ticks.CountScheduled(terrain, Origin));
        uint scheduled = probe.Ticks.GetScheduledVersion(terrain, Origin);
        Assert.Equal(0u, probe.Ticks.GetScheduledVersion(terrain, new ChunkCoordinate(0, 9, 0)));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 7, 9, out int known));
        Assert.Equal(900, known);
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 3, 3, out int ground));
        Assert.Equal(0, ground);

        RunUntil(engine, () => ticks.Count > 0);
        Assert.Equal(new BlockPosition(terrain.Identifier, 3, 0, 4), Assert.Single(ticks).Position);
        Assert.Equal(1, probe.Ticks.CountScheduled(terrain, Origin));

        // A tick delivered, then one scheduled: the version of the chunk stays, the one of its ticks goes up each time.
        Assert.Equal(77u, chunk.Version);
        Assert.Equal(scheduled + 1, probe.Ticks.GetScheduledVersion(terrain, Origin));
        Assert.True(probe.Ticks.Schedule(terrain, new BlockCoordinate(1, 0, 1), 1_000));
        Assert.Equal(scheduled + 2, probe.Ticks.GetScheduledVersion(terrain, Origin));
    }

    [Fact]
    public void TheAppliedCallbackRunsOnTheLoopThreadOnceTheChunkHoldsItsContentForALoadAndAReload()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        var observed = new List<(uint Version, uint State)>();
        int loopThread = Environment.CurrentManagedThreadId;
        var threads = new List<int>();
        _provider.Version = 10;
        _provider.Applied = () =>
        {
            threads.Add(Environment.CurrentManagedThreadId);
            Chunk chunk = Resident(terrain);
            observed.Add((chunk.Version, chunk.GetState(0)));
        };

        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);

        Assert.Equal([(10u, Stone(probe))], observed);

        _provider.Version = 11;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        RunUntil(engine, () => observed.Count == 2);

        Assert.Equal([(10u, Stone(probe)), (11u, Stone(probe))], observed);
        Assert.All(threads, thread => Assert.Equal(loopThread, thread));
    }

    [Fact]
    public void ACopiedColumnGivesTheHeightsOfTheBlocksAndThoseKnownFromElsewhere()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Layers = 3;
        _provider.Decoration = new Decoration(_light, _label, [], heightAt: 7 + (9 * 32), height: 900);
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);

        int[] heights = new int[Layer];
        Assert.True(probe.HeightMaps.CopyColumn(terrain, 0, 0, heights));
        Assert.Equal(2, heights[0]);
        Assert.Equal(2, heights[31 + (31 * 32)]);
        Assert.Equal(900, heights[7 + (9 * 32)]);

        int[] untouched = new int[Layer];
        Array.Fill(untouched, 12);
        Assert.False(probe.HeightMaps.CopyColumn(terrain, 5, 5, untouched));
        Assert.All(untouched, height => Assert.Equal(12, height));
        Assert.False(probe.HeightMaps.CopyColumn(probe.CreatedGrids[0], 0, 0, untouched));
        Assert.Throws<ArgumentException>(() => probe.HeightMaps.CopyColumn(terrain, 0, 0, new int[Layer - 1]));
    }

    [Fact]
    public void ChunksOfTheSameLevelAndPriorityAreOfferedInTheOrderOfTheirTickets()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        using var gate = new ManualResetEventSlim(false);
        _provider.Gate = gate;
        var tickets = new List<ChunkTicket>();
        var expected = new List<ChunkCoordinate>();
        try
        {
            // Two waves while the productions wait: each dispatch sorts the requests that wait, and the later ones must not pass them.
            for (int wave = 0; wave < 2; wave++)
            {
                for (int i = 0; i < 40; i++)
                {
                    var chunk = new ChunkCoordinate(i % 8, 0, (wave * 5) + (i / 8));
                    expected.Add(chunk);
                    tickets.Add(probe.Loading.AddTicket(probe.Context, terrain, chunk, TicketLevel.Loaded));
                }

                _harness.Tick(engine, 2);
            }

            gate.Set();
            RunUntil(engine, () => probe.Loading.PendingChunks == 0);
            Assert.Equal(expected, _provider.Offered);
        }
        finally
        {
            gate.Set();
            foreach (ChunkTicket ticket in tickets) ticket.Dispose();
        }
    }

    [Fact]
    public void AnAreaThatMovesWhileItsChunksWaitIsServedFromItsLastCenter()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        using var gate = new ManualResetEventSlim(false);
        _provider.Gate = gate;
        var area = new ChunkArea(4, 1);
        AreaTicket ticket = probe.Loading.AddAreaTicket(probe.Context, terrain, CenterOf(0), area, TicketLevel.Loaded);
        try
        {
            _harness.Tick(engine, 2);
            int first = _provider.Offered.Count;

            // Back and forth while the productions wait: each move leaves the requests of the area at a new distance.
            for (int i = 1; i <= 21; i++)
            {
                ticket.Move(CenterOf(i % 2 == 0 ? 0 : 2));
                _harness.Tick(engine, 1);
            }

            Assert.Equal(new ChunkCoordinate(2, 0, 0), ticket.Center);
            gate.Set();
            RunUntil(engine, () => probe.Loading.PendingChunks == 0);

            List<ChunkCoordinate> later = _provider.Offered[first..];
            var expected = new HashSet<ChunkCoordinate>();
            for (int y = -area.Height; y <= area.Height; y++)
            {
                for (int z = -area.Radius; z <= area.Radius; z++)
                {
                    for (int x = -area.Radius; x <= area.Radius; x++)
                    {
                        var chunk = new ChunkCoordinate(2 + x, y, z);
                        if (area.Contains(x, y, z) && terrain.Storage.Overlaps(chunk) && !_provider.Offered[..first].Contains(chunk)) expected.Add(chunk);
                    }
                }
            }

            Assert.Equal(expected.Count, later.Count);
            Assert.True(expected.SetEquals(later));
            int[] distances = [.. later.Select(static chunk => ((chunk.X - 2) * (chunk.X - 2)) + (chunk.Y * chunk.Y) + (chunk.Z * chunk.Z))];
            Assert.Equal(distances.Order(), distances);
        }
        finally
        {
            gate.Set();
            ticket.Dispose();
        }
    }

    [Fact]
    public void ChunksProducedAtATickLeaveTheirWorkersToTheNextRequestsAtThatTick()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        int capacity = Math.Max(2, probe.Context.Jobs.WorkerCount * 2);
        var tickets = new List<ChunkTicket>();
        try
        {
            for (int i = 0; i < capacity * 4; i++) tickets.Add(probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(i, 0, 0), TicketLevel.Loaded));

            // Each tick once the productions of the previous one are done: their results apply at the tick, and their places go to the next requests.
            var dispatched = new List<int>();
            for (int tick = 0; tick < 3; tick++)
            {
                int before = _provider.Offers;
                _harness.Tick(engine, 1);
                dispatched.Add(_provider.Offers - before);
                Assert.True(SpinWait.SpinUntil(() => _provider.Produced == _provider.Offers, TimeSpan.FromSeconds(10)));

                // A job ends just after its provider returns.
                Thread.Sleep(50);
            }

            Assert.Equal([capacity, capacity, capacity], dispatched);
        }
        finally
        {
            foreach (ChunkTicket ticket in tickets) ticket.Dispose();
        }
    }

    [Fact]
    public void ChunksNoTicketHoldsLeaveThePendingCountAtOnce()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        using var gate = new ManualResetEventSlim(false);
        _provider.Gate = gate;
        var tickets = new List<ChunkTicket>();
        try
        {
            for (int i = 0; i < 200; i++) tickets.Add(probe.Loading.AddTicket(probe.Context, terrain, new ChunkCoordinate(i, 0, 0), TicketLevel.Loaded));
            _harness.Tick(engine, 2);
            int producing = _provider.Offers;
            Assert.Equal(200, probe.Loading.PendingChunks);

            // The requests still in the queue go at once; the productions under way stay until they end.
            foreach (ChunkTicket ticket in tickets) ticket.Dispose();
            tickets.Clear();
            Assert.Equal(producing, probe.Loading.PendingChunks);

            gate.Set();
            RunUntil(engine, () => probe.Loading.PendingChunks == 0);
            Assert.Equal(producing, _provider.Offers);
        }
        finally
        {
            gate.Set();
            foreach (ChunkTicket ticket in tickets) ticket.Dispose();
        }
    }

    [Fact]
    public void LaterKeepsTheChunkLoadingUntilTheProviderWakes()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Answer = ChunkOffer.Later;
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        _harness.Tick(engine, 10);

        Assert.Equal(ChunkLoadState.Loading, probe.Loading.GetStatus(terrain, Origin).State);
        Assert.Equal(1, probe.Loading.PendingChunks);
        Assert.Equal(1, _provider.Offers);
        Assert.Equal(BlockReadStatus.NotLoaded, probe.Queries.Read(terrain, new BlockCoordinate(0, 0, 0)).Status);

        _provider.Answer = ChunkOffer.Accepted;
        _handle.Wake();
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);
        Assert.Equal(2, _provider.Offers);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(0, 0, 0)));
    }

    [Fact]
    public void LaterKeepsTheChunkFromProvidersOfLowerPriority()
    {
        _harness.ConfigureOwner += probe => probe.Loading.AddProvider(probe.Context, new LoadingTests.FlatProvider(() => probe.Blocks.Get("block:example.loading.stone").DefaultState));
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Answer = ChunkOffer.Later;
        var below = new ChunkCoordinate(0, -1, 0);
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, below, TicketLevel.Loaded);
        _harness.Tick(engine, 10);

        Assert.Equal(ChunkLoadState.Loading, probe.Loading.GetStatus(terrain, below).State);
        Assert.False(terrain.Storage.TryGetChunk(below, out _));
    }

    [Fact]
    public void DisposingTheHandleAsksTheOtherProvidersForTheChunksItKept()
    {
        _harness.ConfigureOwner += probe => probe.Loading.AddProvider(probe.Context, new LoadingTests.FlatProvider(() => probe.Blocks.Get("block:example.loading.stone").DefaultState));
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Answer = ChunkOffer.Later;
        var below = new ChunkCoordinate(0, -1, 0);
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, below, TicketLevel.Loaded);
        _harness.Tick(engine, 3);
        Assert.Equal(ChunkLoadState.Loading, probe.Loading.GetStatus(terrain, below).State);

        _handle.Dispose();
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, below).IsLoaded && probe.Loading.PendingChunks == 0);
        Assert.Equal(1, _provider.Offers);

        // The flat provider fills the whole chunk below Y = 0; the content provider fills only its lowest layer.
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(0, -1, 0)));
    }

    [Fact]
    public void AChunkDroppedWhileItWaitsIsForgotten()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Answer = ChunkOffer.Later;
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        _harness.Tick(engine, 3);
        Assert.Equal(1, probe.Loading.PendingChunks);

        ticket.Dispose();
        Assert.Equal(ChunkLoadState.NotLoaded, probe.Loading.GetStatus(terrain, Origin).State);
        Assert.Equal(0, probe.Loading.PendingChunks);

        _provider.Answer = ChunkOffer.Accepted;
        _handle.Wake();
        _harness.Tick(engine, 5);
        Assert.Equal(1, _provider.Offers);
        Assert.False(terrain.Storage.TryGetChunk(Origin, out _));
        Assert.Equal(0, probe.Loading.PendingChunks);
    }

    [Fact]
    public void AChunkUnloadedWhileItsReloadWaitsIsForgotten()
    {
        _harness.VoxelDefaults[VoxelSettings.UnloadDelay] = "0";
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);

        _provider.Answer = ChunkOffer.Later;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        _harness.Tick(engine, 3);
        Assert.Equal(1, probe.Loading.PendingChunks);
        Assert.True(probe.Loading.GetStatus(terrain, Origin).IsLoaded);

        ticket.Dispose();
        RunUntil(engine, () => !terrain.Storage.TryGetChunk(Origin, out _));
        Assert.Equal(0, probe.Loading.PendingChunks);

        _provider.Answer = ChunkOffer.Accepted;
        _handle.Wake();
        _harness.Tick(engine, 3);
        Assert.Equal(2, _provider.Offers);
        Assert.False(terrain.Storage.TryGetChunk(Origin, out _));
    }

    [Fact]
    public void ReloadReplacesTheBlocksAndTheMetadataAndNotifiesAGeneration()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        ulong clock = probe.Time.GetClock(DimensionId.Default);
        _provider.Layers = 10;
        _provider.Version = 5;
        _provider.Decoration = new Decoration(_light, _label, [(0, clock + 100_000)], heightAt: -1, height: 0);
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);
        Assert.Equal(1, probe.Ticks.CountScheduled(terrain, Origin));
        _notifications.Clear();

        _provider.Layers = 3;
        _provider.Version = 500;
        _provider.Decoration = null;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        Assert.Equal(1, probe.Loading.PendingChunks);
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);

        Chunk chunk = Resident(terrain);
        Assert.Equal(500u, chunk.Version);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(5, 2, 5)));
        Assert.Equal(0u, terrain.GetBlock(new BlockCoordinate(5, 3, 5)));
        Assert.True(chunk.IsNatural(1));
        Assert.Equal(0u, chunk.GetChannel(_light, 5));
        Assert.Null(chunk.GetBlockData(_label, 8));
        Assert.Equal(0, probe.Ticks.CountScheduled(terrain, Origin));
        VoxelBatchNotification notification = Assert.Single(_notifications);
        Assert.Equal(BlockCause.Generation, notification.Cause);
        Assert.True(notification.IsTechnical);
        Assert.Same(terrain, notification.Grid);
        Assert.Equal(Origin, notification.Chunk);
        Assert.Equal(7 * Layer, notification.Changes.Count);
        Assert.True(probe.Loading.GetStatus(terrain, Origin).IsLoaded);
    }

    [Fact]
    public void TheHeightMapFollowsAReloadDownAndUp()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Layers = 10;
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);
        Assert.Equal(9, Height(probe, terrain));
        uint version = Resident(terrain).Version;

        _provider.Layers = 3;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal(2, Height(probe, terrain));

        // Without a version in the content, nVoxel numbers the chunk itself, past the versions it had.
        Assert.True(Resident(terrain).Version > version);

        _provider.Layers = 20;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal(19, Height(probe, terrain));
    }

    [Fact]
    public void AChunkThatNoProviderProducesAgainKeepsItsContent()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Layers = 4;
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);
        uint version = Resident(terrain).Version;
        _notifications.Clear();

        _handle.Dispose();
        Assert.True(probe.Loading.Reload(terrain, Origin));
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        _harness.Tick(engine, 2);

        Assert.Equal(version, Resident(terrain).Version);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(5, 3, 5)));
        Assert.Empty(_notifications);
        Assert.True(probe.Loading.GetStatus(terrain, Origin).IsLoaded);
    }

    [Fact]
    public void AReloadDuringAProductionAsksAgainAfterIt()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);
        _notifications.Clear();

        using var gate = new ManualResetEventSlim(false);
        _provider.Gate = gate;
        _provider.Layers = 5;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        _harness.Tick(engine, 3);
        Assert.Equal(2, _provider.Offers);

        _provider.Gate = null;
        _provider.Layers = 7;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        _harness.Tick(engine, 3);
        Assert.Equal(2, _provider.Offers);
        Assert.Equal(0, Height(probe, terrain));

        gate.Set();
        RunUntil(engine, () => _provider.Offers == 3 && probe.Loading.PendingChunks == 0);
        Assert.Equal(6, Height(probe, terrain));
        Assert.Equal([4 * Layer, 2 * Layer], _notifications.Select(notification => notification.Changes.Count));
    }

    [Fact]
    public void AFailedReloadLeavesTheChunkAsItWasAndReportsTheProvider()
    {
        _harness.LogOwnerFaults = true;
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        _provider.Layers = 2;
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        RunUntil(engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);
        uint version = Resident(terrain).Version;

        _provider.Throws = true;
        _provider.Layers = 8;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        _harness.Tick(engine, 2);

        Assert.Equal(version, Resident(terrain).Version);
        Assert.Equal(1, Height(probe, terrain));
        Assert.True(probe.Loading.GetStatus(terrain, Origin).IsLoaded);
        Assert.Contains(_harness.Log.Entries, entry => entry.Level >= LogLevel.Error && entry.ToString().Contains("The provider failed.", StringComparison.Ordinal));

        _provider.Throws = false;
        Assert.True(probe.Loading.Reload(terrain, Origin));
        RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        Assert.Equal(7, Height(probe, terrain));
    }

    [Fact]
    public void ReloadRefusesAChunkThatIsNotInMemoryAndAGridThatKeepsItsChunks()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Grid terrain = Terrain(probe);
        Grid bounded = probe.CreatedGrids[0];
        probe.Batches.Place(bounded, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockPlacement(new BlockCoordinate(0, 0, 0), Stone(probe))]);
        _harness.Tick(engine);

        Assert.False(probe.Loading.Reload(terrain, Origin));
        Assert.True(bounded.Storage.TryGetChunk(Origin, out _));
        Assert.False(probe.Loading.Reload(bounded, Origin));
        Assert.Equal(0, probe.Loading.PendingChunks);
        Assert.Equal(0, _provider.Offers);
    }

    [Fact]
    public void TheChunkLimitIsReadFromTheConfiguration()
    {
        using (Engine engine = Start())
        {
            Assert.Equal(250_000, _harness.Owner.Loading.ChunkLimit);
        }

        _harness.VoxelDefaults[VoxelSettings.ChunkLimit] = "5000";
        using Engine limited = Start();
        Assert.Equal(5000, _harness.Owner.Loading.ChunkLimit);
    }

    private Engine Start()
    {
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        return engine;
    }

    private void RunUntil(Engine engine, Func<bool> condition) => LoadingTests.RunUntil(_harness, engine, condition);

    private static WorldPosition CenterOf(int chunkX) => WorldPosition.FromBlocks((chunkX * VoxelCoordinates.ChunkSize) + 0.5, 0.5, 0.5);

    private static Grid Terrain(Probe probe)
    {
        Assert.True(probe.Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain));
        return terrain!;
    }

    private static Chunk Resident(Grid grid)
    {
        Assert.True(grid.Storage.TryGetChunk(Origin, out Chunk? chunk));
        return chunk!;
    }

    private static uint Stone(Probe probe) => probe.Blocks.Get("block:example.loading.stone").DefaultState;

    private static int Height(Probe probe, Grid terrain)
    {
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out int height));
        return height;
    }

    /// <summary>Stone in the lowest layers of the terrain chunks, and what a decoration adds; what it produces is fixed when it is offered a chunk.</summary>
    private sealed class ContentProvider(Func<uint> stone) : IChunkContentProvider
    {
        private Plan _plan;

        public ChunkOffer Answer { get; set; } = ChunkOffer.Accepted;

        public int Layers { get; set; } = 1;

        public uint? Version { get; set; }

        public bool Throws { get; set; }

        public ManualResetEventSlim? Gate { get; set; }

        public Decoration? Decoration { get; set; }

        public Action? Applied { get; set; }

        public int Offers { get; private set; }

        private int _produced;

        public int Produced => Volatile.Read(ref _produced);

        public List<ChunkCoordinate> Offered { get; } = [];

        public ChunkOffer Offer(in ChunkRequest request)
        {
            if (!request.IsTerrain) return ChunkOffer.Declined;
            Offers++;
            Offered.Add(request.Chunk);
            _plan = new Plan(stone(), Layers, Version, Throws, Gate, Decoration);
            return Answer;
        }

        [HotPath]
        public void Produce(in ChunkRequest request, ChunkContent content)
        {
            Plan plan = _plan;
            plan.Gate?.Wait();
            if (plan.Throws) throw new InvalidOperationException("The provider failed.");
            content.States[..(plan.Layers * Layer)].Fill(plan.Stone);
            content.Version = plan.Version;
            content.Applied = Applied;
            plan.Decoration?.Apply(content);
            Interlocked.Increment(ref _produced);
        }

        private readonly record struct Plan(uint Stone, int Layers, uint? Version, bool Throws, ManualResetEventSlim? Gate, Decoration? Decoration);
    }

    /// <summary>The metadata, ticks, and known heights that a content brings beside its blocks.</summary>
    private sealed class Decoration(DenseChannelDefinition light, BlockDataType<string> label, (int Cell, ulong Target)[] ticks, int heightAt, int height)
    {
        private readonly int[] _heights = Heights(heightAt, height);

        [HotPath]
        public void Apply(ChunkContent content)
        {
            content.SetNatural(1, false);
            content.SetChannel(light, 5, 200);
            content.AddBlockData(label, 8, "sign");
            foreach ((int cell, ulong target) in ticks) content.AddScheduledTick(cell, target);
            if (heightAt >= 0) content.SetColumnHeights(_heights);
        }

        private static int[] Heights(int at, int height)
        {
            int[] heights = new int[Layer];
            Array.Fill(heights, int.MinValue);
            if (at >= 0) heights[at] = height;
            return heights;
        }
    }

    private sealed class Recorder(List<BlockTick> ticks) : IBlockHandler<BlockTick>
    {
        public bool Handle(in BlockTick args)
        {
            ticks.Add(args);
            return false;
        }
    }
}
