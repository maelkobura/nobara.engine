// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;

namespace Nobara.Voxel.Tests;

/// <summary>Providers that look for a chunk in their job, then pass it on or refuse it.</summary>
public sealed class ChunkPassOnTests : IDisposable
{
    private const string Blocks = """
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        """;

    private static readonly ChunkCoordinate Origin = new(0, 0, 0);

    private readonly VoxelHarness _harness = new();

    private Provider _save = null!;
    private Provider _generator = null!;
    private ChunkProviderHandle _generatorHandle = null!;

    public ChunkPassOnTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle(Blocks);
        _harness.ConfigureOwner = probe =>
        {
            _save = new Provider(() => Stone(probe));
            _generator = new Provider(() => Stone(probe));
            probe.Loading.AddProvider(probe.Context, _save, priority: 1);
            _generatorHandle = probe.Loading.AddProvider(probe.Context, _generator);
        };
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void AProviderThatDeclinesInItsJobLeavesTheChunkToTheNextOneWithItsHeightsAndItsCallback()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        var produced = new List<bool>();
        _save.Produced = content =>
        {
            content.States.Fill(1);
            content.Version = 99;
            content.SetColumnHeights(Flat(500), keepNewer: true);
            content.Applied = () => produced.Add(content.IsProduced);
            content.Decline();
        };
        _generator.Produced = content => content.States[..1024].Fill(_generator.Stone);

        using ChunkTicket ticket = Load(engine, probe, terrain, Origin);

        Assert.Equal([true], produced);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(0, 0, 0)));
        Assert.Equal(0u, terrain.GetBlock(new BlockCoordinate(0, 1, 0)));
        Assert.True(terrain.Storage.TryGetChunk(Origin, out Chunk? chunk));
        Assert.NotEqual(99u, chunk!.Version);
        Assert.Equal(500, Height(probe, terrain));
        Assert.Equal((1, 1), (_save.Offers, _generator.Offers));
    }

    [Fact]
    public void AChunkThatEveryProviderDeclinesIsAirAndKeepsTheHeights()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        var produced = new List<bool>();
        _save.Produced = content =>
        {
            content.SetColumnHeights(Flat(500));
            content.Applied = () => produced.Add(content.IsProduced);
            content.Decline();
        };
        _generator.Produced = static content => content.Decline();

        using ChunkTicket ticket = Load(engine, probe, terrain, Origin);

        Assert.Equal([false], produced);
        Assert.Equal(0u, terrain.GetBlock(new BlockCoordinate(0, 0, 0)));
        Assert.Equal(500, Height(probe, terrain));
    }

    [Fact]
    public void AProviderThatAnswersLaterBehindOneThatDeclinedIsAskedAgainOnceItWakes()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        _save.Produced = static content => content.Decline();
        _generator.Produced = content => content.States.Fill(_generator.Stone);
        _generator.Answer = ChunkOffer.Later;
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded);
        LoadingTests.RunUntil(_harness, engine, () => _generator.Offers == 1);
        _harness.Tick(engine, 3);
        Assert.Equal(ChunkLoadState.Loading, probe.Loading.GetStatus(terrain, Origin).State);
        Assert.Equal(1, probe.Loading.PendingChunks);

        _generator.Answer = ChunkOffer.Accepted;
        _generatorHandle.Wake();
        LoadingTests.RunUntil(_harness, engine, () => probe.Loading.GetStatus(terrain, Origin).IsLoaded && probe.Loading.PendingChunks == 0);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(0, 0, 0)));
    }

    [Fact]
    public void ARefusedChunkFailsIsLoggedAndIsLeftToNoOtherProvider()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        _save.Produced = static content => content.Refuse("The record is damaged.");

        using (probe.Loading.AddTicket(probe.Context, terrain, Origin, TicketLevel.Loaded))
        {
            LoadingTests.RunUntil(_harness, engine, () => probe.Loading.GetStatus(terrain, Origin).State == ChunkLoadState.Failed);
            _harness.Tick(engine, 3);
            Assert.Equal(0, _generator.Offers);
            Assert.False(terrain.Storage.TryGetChunk(Origin, out _));
            Assert.Contains(_harness.Log.Entries, entry => entry.Level == LogLevel.Error && entry.ToString().Contains("The record is damaged.", StringComparison.Ordinal));
        }

        // A new ticket asks again.
        _save.Produced = content => content.States.Fill(_save.Stone);
        using ChunkTicket ticket = Load(engine, probe, terrain, Origin);
        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(0, 0, 0)));
    }

    [Fact]
    public void AReloadThatEveryProviderDeclinesKeepsTheContentOfTheChunk()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        _save.Produced = content => content.States.Fill(_save.Stone);
        using ChunkTicket ticket = Load(engine, probe, terrain, Origin);

        _save.Produced = static content => content.Decline();
        _generator.Produced = static content => content.Decline();
        Assert.True(probe.Loading.Reload(terrain, Origin));
        LoadingTests.RunUntil(_harness, engine, () => _generator.Offers == 1 && probe.Loading.PendingChunks == 0);

        Assert.Equal(Stone(probe), terrain.GetBlock(new BlockCoordinate(0, 0, 0)));
        Assert.True(probe.Loading.GetStatus(terrain, Origin).IsLoaded);
    }

    [Fact]
    public void AKnownHeightIsForgottenWhenItsBlockGoesAndOlderHeightsDoNotBringItBack()
    {
        using Engine engine = Start(out Probe probe, out Grid terrain);
        _save.Produced = content =>
        {
            content.States[..1024].Fill(_save.Stone);
            content.SetColumnHeights(Flat(0), keepNewer: true);
        };
        using ChunkTicket ticket = Load(engine, probe, terrain, Origin);
        Assert.Equal(0, Height(probe, terrain));

        probe.Batches.Break(terrain, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockCoordinate(5, 0, 5)]);
        _harness.Tick(engine, 2);
        Assert.False(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out _));

        // Another chunk of the column brings the heights of the last save, older than the change.
        _save.Produced = static content => content.SetColumnHeights(Flat(0), keepNewer: true);
        using ChunkTicket above = Load(engine, probe, terrain, new ChunkCoordinate(0, 3, 0));
        Assert.False(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out _));
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 6, 6, out int other));
        Assert.Equal(0, other);
    }

    private static int[] Flat(int height)
    {
        int[] heights = new int[VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize];
        Array.Fill(heights, height);
        return heights;
    }

    private static uint Stone(Probe probe) => probe.Blocks.Get("block:example.loading.stone").DefaultState;

    private static int Height(Probe probe, Grid terrain)
    {
        Assert.True(probe.HeightMaps.TryGetHeight(terrain, 5, 5, out int height));
        return height;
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

    private ChunkTicket Load(Engine engine, Probe probe, Grid terrain, ChunkCoordinate chunk)
    {
        ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain, chunk, TicketLevel.Loaded);
        LoadingTests.RunUntil(_harness, engine, () => probe.Loading.GetStatus(terrain, chunk).IsLoaded && probe.Loading.PendingChunks == 0);
        return ticket;
    }

    /// <summary>A provider whose production a test writes.</summary>
    private sealed class Provider(Func<uint> stone) : IChunkContentProvider
    {
        public ChunkOffer Answer { get; set; } = ChunkOffer.Accepted;

        public Action<ChunkContent> Produced { get; set; } = static _ => { };

        public uint Stone { get; private set; }

        public int Offers { get; private set; }

        public ChunkOffer Offer(in ChunkRequest request)
        {
            if (!request.IsTerrain) return ChunkOffer.Declined;
            Offers++;
            Stone = stone();
            return Answer;
        }

        [HotPath]
        public void Produce(in ChunkRequest request, ChunkContent content) => Produced(content);
    }
}
