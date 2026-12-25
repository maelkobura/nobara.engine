// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;

namespace Nobara.Voxel.Tests;

/// <summary>A provider that prepares chunks one by one, as a generator does, and the heights that it works out.</summary>
public sealed class WaitingChunkTests : IDisposable
{
    private const string Blocks = """
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Pane</Name><Content><Shape>shape:nobara.cube</Shape><Opacity>translucent</Opacity></Content></Block>
        """;

    private readonly VoxelHarness _harness = new();
    private readonly Generator _generator = new();
    private ChunkProviderHandle _handle = null!;

    public WaitingChunkTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle(Blocks);
        _harness.VoxelDefaults[VoxelSettings.UnloadDelay] = "0";
        _harness.ConfigureOwner = probe => _handle = probe.Loading.AddProvider(probe.Context, _generator);
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void WakingOneChunkLeavesTheOthersWaiting()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        ChunkCoordinate[] chunks = [.. Enumerable.Range(0, 5).Select(x => new ChunkCoordinate(x, 0, 0))];
        ChunkTicket[] tickets = [.. chunks.Select(c => probe.Loading.AddTicket(probe.Context, terrain, c, TicketLevel.Loaded))];
        _harness.Tick(engine, 2);
        Assert.All(chunks, c => Assert.True(_handle.IsWaiting(terrain, c, out _)));
        int asked = _generator.Offers;

        // The first, one in the middle, and the last of the list, in turn.
        foreach (int index in new[] { 0, 2, 4 })
        {
            _generator.Ready.Add(chunks[index]);
            Assert.True(_handle.Wake(terrain, chunks[index]));
            Assert.False(_handle.IsWaiting(terrain, chunks[index], out _));
            Assert.False(_handle.Wake(terrain, chunks[index]));
            LoadingTests.RunUntil(_harness, engine, () => probe.Loading.GetStatus(terrain, chunks[index]).IsLoaded);
        }

        Assert.Equal(asked + 3, _generator.Offers);
        Assert.Equal(2, probe.Loading.PendingChunks);
        Assert.True(_handle.IsWaiting(terrain, chunks[1], out _));
        Assert.True(_handle.IsWaiting(terrain, chunks[3], out _));

        _generator.Ready.UnionWith(chunks);
        _handle.Wake();
        LoadingTests.RunUntil(_harness, engine, () => probe.Loading.PendingChunks == 0);
        Assert.All(chunks, c => Assert.True(probe.Loading.GetStatus(terrain, c).IsLoaded));
        foreach (ChunkTicket ticket in tickets) ticket.Dispose();
    }

    [Fact]
    public void AChunkThatNoTicketHoldsAnyLongerIsNoLongerWaiting()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        var chunk = new ChunkCoordinate(3, 0, 0);
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, chunk, TicketLevel.Loaded);
        _harness.Tick(engine, 2);
        Assert.True(_handle.IsWaiting(terrain, chunk, out _));

        ticket.Dispose();

        Assert.False(_handle.IsWaiting(terrain, chunk, out _));
        Assert.False(_handle.Wake(terrain, chunk));
        Assert.Equal(0, probe.Loading.PendingChunks);
    }

    [Fact]
    public void TheUrgencyOfAWaitingChunkFollowsItsTickets()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        var near = new ChunkCoordinate(0, 0, 0);
        var far = new ChunkCoordinate(2, 0, 0);
        using AreaTicket area = probe.Loading.AddAreaTicket(probe.Context, terrain, WorldPosition.FromBlocks(1, 1, 1), new ChunkArea(2, 0), TicketLevel.Loaded);
        _harness.Tick(engine, 2);
        Assert.True(_handle.IsWaiting(terrain, near, out ChunkUrgency first));
        Assert.True(_handle.IsWaiting(terrain, far, out ChunkUrgency second));
        Assert.Equal(new ChunkUrgency(TicketLevel.Loaded, 0), first);
        Assert.Equal(new ChunkUrgency(TicketLevel.Loaded, 4), second);
        Assert.True(first.CompareTo(second) < 0);

        area.Move(WorldPosition.FromBlocks(65, 1, 1));
        Assert.True(_handle.IsWaiting(terrain, far, out second));
        Assert.Equal(0, second.SquaredDistance);

        using ChunkTicket active = probe.Loading.AddTicket(probe.Context, terrain, near, TicketLevel.Active);
        Assert.True(_handle.IsWaiting(terrain, near, out first));
        Assert.Equal(TicketLevel.Active, first.Level);
        Assert.True(first.CompareTo(second) < 0);
        Assert.True(second.CompareTo(new ChunkUrgency(null, 0)) < 0);
    }

    [Fact]
    public void GeneratedHeightsServeAColumnWithoutHeightsEvenWithAChunkInMemory()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);

        // Far above the ground: a chunk of air, which brings no heights.
        using ChunkTicket sky = Load(engine, probe, terrain, new ChunkCoordinate(0, 9, 0), static _ => { });
        Assert.False(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out _));

        using ChunkTicket cave = Load(engine, probe, terrain, new ChunkCoordinate(0, -3, 0), static content => content.SetGeneratedColumnHeights(Flat(60)));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out int height));
        Assert.Equal(60, height);
    }

    [Fact]
    public void GeneratedHeightsDoNotFillAHoleThatWasDugSince()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        uint stone = Stone(probe);
        using ChunkTicket ground = Load(engine, probe, terrain, new ChunkCoordinate(0, 0, 0), content =>
        {
            content.States[..1024].Fill(stone);
            content.SetGeneratedColumnHeights(Flat(0));
        });
        probe.Batches.Break(terrain, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockCoordinate(5, 0, 5)]);
        _harness.Tick(engine, 2);

        using ChunkTicket below = Load(engine, probe, terrain, new ChunkCoordinate(0, -1, 0), static content => content.SetGeneratedColumnHeights(Flat(0)));

        Assert.False(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out _));
    }

    [Fact]
    public void GeneratedHeightsCountBesideThoseOfASaveWhateverTheSaveKnowsUnderThem()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        int[] saved = Flat(int.MinValue);
        saved[7] = 300;
        saved[8] = 12;
        using ChunkTicket cave = Load(engine, probe, terrain, new ChunkCoordinate(0, -3, 0), content =>
        {
            content.SetColumnHeights(saved, keepNewer: true);
            content.SetGeneratedColumnHeights(Flat(60));
        });

        // Built above the ground, built under it before it was made, and never seen.
        Assert.Equal((300, 60, 60), (Height(7), Height(8), Height(9)));
        int[] generated = new int[1024];
        Assert.True(probe.HeightMaps.CopyGeneratedColumn(terrain, 0, 0, generated));
        Assert.Equal((60, 60, 60), (generated[7], generated[8], generated[9]));
        Assert.False(probe.HeightMaps.CopyGeneratedColumn(terrain, 5, 0, generated));
        Assert.Throws<ArgumentException>(() => probe.HeightMaps.CopyGeneratedColumn(terrain, 0, 0, new int[3]));
        Assert.Throws<ArgumentException>(() => new ChunkContent().SetGeneratedColumnHeights([1, 2]));
        Assert.Throws<ArgumentException>(() => new ChunkContent().RestoreGeneratedColumnHeights([1, 2]));

        int Height(int x) => probe.HeightMaps.TryGetHeight(terrain, x, 0, out int height) ? height : int.MinValue;
    }

    [Fact]
    public void WhenWhatWasBuiltAboveTheGroundGoesTheGroundIsStillThere()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        uint stone = Stone(probe);
        using ChunkTicket sky = Load(engine, probe, terrain, new ChunkCoordinate(0, 9, 0), content =>
        {
            content.States[..1024].Fill(stone);
            content.SetColumnHeights(Flat(288), keepNewer: true);
        });
        using ChunkTicket cave = Load(engine, probe, terrain, new ChunkCoordinate(0, -3, 0), static content => content.SetGeneratedColumnHeights(Flat(60)));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out int height));
        Assert.Equal(288, height);

        probe.Batches.Break(terrain, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockCoordinate(5, 288, 5)]);
        _harness.Tick(engine, 2);

        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out height));
        Assert.Equal(60, height);
    }

    [Fact]
    public void AChunkMadeByOtherSettingsDecidesTheHeightsThatAreInIt()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        using ChunkTicket below = Load(engine, probe, terrain, new ChunkCoordinate(0, -3, 0), static content =>
        {
            content.SetColumnHeights(Flat(60), keepNewer: true);
            content.RestoreGeneratedColumnHeights(Flat(60));
        });

        // Not in the chunk that holds the height: it stays.
        uint stone = Stone(probe);
        using ChunkTicket other = Load(engine, probe, terrain, new ChunkCoordinate(0, 0, 0), content =>
        {
            content.States.Slice(10 * 1024, 1024).Fill(stone);
            content.SetGeneratedColumnHeights(Flat(10));
        });
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out int height));
        Assert.Equal(60, height);

        using ChunkTicket surface = Load(engine, probe, terrain, new ChunkCoordinate(0, 1, 0), static content => content.SetGeneratedColumnHeights(Flat(10)));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out height));
        Assert.Equal(10, height);
    }

    [Fact]
    public void ABlockPlacedUnderAGroundThatWasNeverMadeDoesNotOpenItToTheSky()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        uint stone = Stone(probe);

        // Such as a chunk of a save, where a batch made it: the column knows no ground.
        using ChunkTicket placed = Load(engine, probe, terrain, new ChunkCoordinate(0, -2, 0), content => content.States[(24 * 1024) + (5 * 32) + 5] = stone);
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out int height));
        Assert.Equal(-40, height);

        using ChunkTicket cave = Load(engine, probe, terrain, new ChunkCoordinate(0, -3, 0), static content => content.SetGeneratedColumnHeights(Flat(60)));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out height));
        Assert.Equal(60, height);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASavedChunkWithoutItsGroundOpensTheColumnToTheSky(bool groundFirst)
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        uint stone = Stone(probe);
        ChunkTicket[] tickets = [Ground(groundFirst), Ground(!groundFirst)];
        Assert.False(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out _));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 6, 5, out int height));
        Assert.Equal(60, height);
        foreach (ChunkTicket ticket in tickets) ticket.Dispose();

        ChunkTicket Ground(bool ground) => ground
            ? Load(engine, probe, terrain, new ChunkCoordinate(0, 1, 0), content =>
            {
                content.States.Slice(28 * 1024, 1024).Fill(stone);
                content.States[(28 * 1024) + (5 * 32) + 5] = 0;
            })
            : Load(engine, probe, terrain, new ChunkCoordinate(0, -3, 0), static content => content.SetGeneratedColumnHeights(Flat(60)));
    }

    [Fact]
    public void AStateCountsInTheHeightMapWhenItStopsTheSky()
    {
        using Engine engine = Start(out Probe probe, out _);
        Assert.True(probe.HeightMaps.IsOpaque(Stone(probe)));
        Assert.False(probe.HeightMaps.IsOpaque(probe.Blocks.Get("block:example.loading.pane").DefaultState));
        Assert.False(probe.HeightMaps.IsOpaque(0));
        Assert.False(probe.HeightMaps.IsOpaque(uint.MaxValue));
    }

    private static uint Stone(Probe probe) => probe.Blocks.Get("block:example.loading.stone").DefaultState;

    private static int[] Flat(int height)
    {
        int[] heights = new int[VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize];
        Array.Fill(heights, height);
        return heights;
    }

    private Engine Start(out Probe probe, out Grid terrain)
    {
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        probe = _harness.Owner;
        Assert.True(probe.Worlds.TryGetTerrain(Nobara.Game.DimensionId.Default, out Grid? found));
        terrain = found!;
        return engine;
    }

    private ChunkTicket Load(Engine engine, Probe probe, Grid terrain, ChunkCoordinate chunk, Action<ChunkContent> produce)
    {
        _generator.Produced = produce;
        _generator.Ready.Add(chunk);
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, chunk, TicketLevel.Loaded);
        LoadingTests.RunUntil(_harness, engine, () => probe.Loading.GetStatus(terrain, chunk).IsLoaded);
        return ticket;
    }

    /// <summary>A provider that has only the chunks that a test makes ready.</summary>
    private sealed class Generator : IChunkContentProvider
    {
        public HashSet<ChunkCoordinate> Ready { get; } = [];

        public Action<ChunkContent> Produced { get; set; } = static _ => { };

        public int Offers { get; private set; }

        public ChunkOffer Offer(in ChunkRequest request)
        {
            if (!request.IsTerrain) return ChunkOffer.Declined;
            Offers++;
            return Ready.Contains(request.Chunk) ? ChunkOffer.Accepted : ChunkOffer.Later;
        }

        [HotPath]
        public void Produce(in ChunkRequest request, ChunkContent content) => Produced(content);
    }
}
