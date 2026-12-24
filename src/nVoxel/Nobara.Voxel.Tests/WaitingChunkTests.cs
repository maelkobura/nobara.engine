// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;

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

    public WaitingChunkTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle(Blocks);
        _harness.VoxelDefaults[VoxelSettings.UnloadDelay] = "0";
        _harness.ConfigureOwner = probe => probe.Loading.AddProvider(probe.Context, _generator);
    }

    public void Dispose() => _harness.Dispose();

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
    public void GeneratedHeightsOnlyFillWhatTheHeightsOfASaveDoNotKnow()
    {
        var content = new ChunkContent();
        int[] saved = Flat(int.MinValue);
        saved[7] = 300;
        saved[8] = 12;
        content.SetColumnHeights(saved, keepNewer: true);
        content.Decline();

        content.SetGeneratedColumnHeights(Flat(60));

        Assert.Equal(300, content.ColumnHeights[7]);
        Assert.Equal(12, content.ColumnHeights[8]);
        Assert.Equal(60, content.ColumnHeights[9]);

        content.Clear();
        content.SetGeneratedColumnHeights(Flat(-5));
        Assert.Equal(-5, content.ColumnHeights[7]);
        Assert.Throws<ArgumentException>(() => content.SetGeneratedColumnHeights([1, 2]));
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
