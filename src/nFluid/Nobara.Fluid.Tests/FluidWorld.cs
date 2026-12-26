// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>
/// A terrain for the tests of the simulation: stone below 0 and air above,
/// around an origin, with every chunk of an area active. The chunks that leave
/// memory are kept as bytes and come back as they were, as a save does.
/// </summary>
internal sealed class FluidWorld : IDisposable
{
    public const string Lava = "<Fluid><Name>Lava</Name><Content><Mode>Levels</Mode><Viscosity>10</Viscosity><FlowDistance>3</FlowDistance><Density>3100</Density><FormsSources>false</FormsSources></Content></Fluid>";

    private readonly Provider _provider;
    private readonly BlockCoordinate _origin;
    private readonly List<IDisposable> _tickets = [];

    public FluidWorld(string fluids = FluidHarness.Water + Lava, int budget = 1_000_000, int? workers = null, int radius = 1, BlockCoordinate origin = default, bool developmentMode = true, bool holds = true, Nobara.Network.Entities.Tests.Support.LinkHub? hub = null, string? addon = null, Action<ModuleContext>? initialize = null, (string Key, string Value)[]? streaming = null, bool lights = false)
    {
        Harness = FluidHarness.Start(fluids, developmentMode, budget: budget, workers: workers, hub: hub, addon: addon, initialize: initialize, streaming: streaming, lights: lights);
        _origin = origin;
        Terrain = Harness.Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException("No terrain.");
        _provider = new Provider(Harness.State("stone"), Harness.Context.Resolve<IChunkSerialization>());
        Loading.AddProvider(Harness.Context, _provider);
        Loading.SubscribeResidency(Harness.Context, change =>
        {
            if (change.Kind == ChunkResidencyKind.Unloading && change.Grid.IsTerrain && change.Grid.Storage.TryGetChunk(change.Chunk, out Chunk? chunk)) _provider.Keep(change.Grid, chunk!);
        });
        if (holds) Hold(radius);
    }

    public FluidHarness Harness { get; }

    public Grid Terrain { get; }

    public IChunkLoading Loading => Harness.Context.Resolve<IChunkLoading>();

    public FluidSimulation Simulation => (FluidSimulation)Harness.Context.Resolve<IFluidSimulation>();

    public static ChunkCoordinate[] Around(int radius) =>
        [.. from x in Enumerable.Range(-radius, (2 * radius) + 1) from y in Enumerable.Range(-1, 3) from z in Enumerable.Range(-radius, (2 * radius) + 1) select new ChunkCoordinate(x, y, z)];

    /// <summary>Makes every chunk active up to a distance of the origin, one layer below the ground and two above.</summary>
    public void Hold(int radius) => Hold(TicketLevel.Active, Around(radius));

    /// <summary>Holds chunks, given from the origin, and waits until they are loaded.</summary>
    public IDisposable Hold(TicketLevel level, params ChunkCoordinate[] chunks)
    {
        ChunkCoordinate origin = VoxelCoordinates.ToChunk(_origin);
        var group = new Group([.. chunks.Select(c => (IDisposable)Loading.AddTicket(Harness.Context, Terrain, new ChunkCoordinate(origin.X + c.X, origin.Y + c.Y, origin.Z + c.Z), level))]);
        _tickets.Add(group);
        Until(() => Loading.PendingChunks == 0);
        return group;
    }

    public BlockCoordinate At(int x, int y, int z) => new(_origin.X + x, _origin.Y + y, _origin.Z + z);

    public FluidCell Get(int x, int y, int z) => Harness.Layer.Get(Terrain, At(x, y, z));

    public void Pour(string fluid, int x, int y, int z) =>
        Assert.True(Harness.Layer.Set(Terrain, At(x, y, z), new FluidCell(Harness.Fluid(fluid), Harness.Layer.GetCapacity(Terrain, At(x, y, z)).Amount, isSource: true)));

    public void Empty(int x, int y, int z) => Assert.True(Harness.Layer.Set(Terrain, At(x, y, z), FluidCell.Empty));

    /// <summary>Changes blocks, at the next tick; no name is air.</summary>
    public void Set(string? name, params (int X, int Y, int Z)[] cells)
    {
        uint state = name is null ? 0 : Harness.State(name);
        var batch = new BlockBatch(cells.Length) { Cause = BlockCause.Command };
        foreach ((int x, int y, int z) in cells)
        {
            BlockCoordinate at = At(x, y, z);
            batch.Add(new BlockChange(new BlockPosition(Terrain.Identifier, at.X, at.Y, at.Z), 0, state));
        }

        Harness.Batches.SubmitTechnical(batch);
        Harness.Tick();
    }

    /// <summary>Runs until no cell is active.</summary>
    /// <returns>The number of ticks.</returns>
    public int Settle(int most = 20_000)
    {
        for (int ticks = 0; ticks < most; ticks++)
        {
            Harness.Tick();
            if (Simulation.Activity.ActiveCells == 0 && Simulation.Activity.Chunks == 0) return ticks;
        }

        Assert.Fail($"The fluids still move: {Simulation.Activity}.");
        return most;
    }

    public void Until(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !condition(); i++)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "The condition was not met in time.");
            Harness.Tick();
            if (i % 16 == 15) Thread.Sleep(1);
        }
    }

    /// <summary>
    /// Draws a layer, a row per line from north to south: <c>S</c> a source,
    /// a digit the level of a cell of air, <c>.</c> nothing, <c>#</c> a block.
    /// </summary>
    public string Draw(int y, int fromX, int toX, int fromZ, int toZ)
    {
        var text = new StringBuilder();
        for (int z = fromZ; z <= toZ; z++)
        {
            for (int x = fromX; x <= toX; x++)
            {
                FluidCell cell = Get(x, y, z);
                Fluid? fluid = Harness.Fluids.Get(cell);
                text.Append(cell.IsSource ? 'S'
                    : fluid is not null ? (char)('0' + (int)Math.Ceiling(cell.Amount * (fluid.FlowDistance + 1) / 255.0))
                    : Terrain.GetBlock(At(x, y, z)) == 0 ? '.' : '#');
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Gives every cell that holds fluid in the chunks in memory, from the origin.</summary>
    public SortedDictionary<(int Y, int Z, int X), FluidCell> Dump()
    {
        var cells = new SortedDictionary<(int, int, int), FluidCell>();
        var chunks = new List<Chunk>();
        Terrain.Storage.GetResidentChunks(chunks);
        var copy = new FluidCell[Chunk.Volume];
        foreach (Chunk chunk in chunks)
        {
            if (!Harness.Layer.Copy(chunk, copy)) continue;
            for (int i = 0; i < copy.Length; i++)
            {
                if (copy[i].IsEmpty) continue;
                BlockCoordinate at = VoxelCoordinates.ToBlock(chunk.Coordinate, new LocalBlockCoordinate(i & 31, i >> 10, (i >> 5) & 31));
                cells.Add((at.Y - _origin.Y, at.Z - _origin.Z, at.X - _origin.X), copy[i]);
            }
        }

        return cells;
    }

    public void Dispose()
    {
        foreach (IDisposable ticket in _tickets) ticket.Dispose();
        Harness.Dispose();
    }

    private sealed class Group(IDisposable[] tickets) : IDisposable
    {
        public void Dispose()
        {
            foreach (IDisposable ticket in tickets) ticket.Dispose();
        }
    }

    private sealed class Provider(uint stone, IChunkSerialization serialization) : IChunkContentProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<ChunkCoordinate, byte[]> _kept = [];

        public void Keep(Grid grid, Chunk chunk)
        {
            var buffer = new ChunkBuffer();
            serialization.Write(grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.All));
            _kept[chunk.Coordinate] = buffer.WrittenSpan.ToArray();
        }

        public ChunkOffer Offer(in ChunkRequest request) => request.IsTerrain ? ChunkOffer.Accepted : ChunkOffer.Declined;

        public void Produce(in ChunkRequest request, ChunkContent content)
        {
            if (_kept.TryGetValue(request.Chunk, out byte[]? bytes)) Read(bytes, content);
            else if (request.Chunk.Y < 0) content.States.Fill(stone);
        }

        [AllocatingWork("A chunk of a test.")]
        private void Read(byte[] bytes, ChunkContent content) => Assert.True(serialization.TryRead(bytes, content, default, out string? error), error);
    }
}
