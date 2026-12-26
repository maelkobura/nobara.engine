// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Numerics;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Network.Entities.Tests.Support;
using Nobara.Network.Voxel;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>A server whose fluids run, and its clients, each in its own engine, run frame after frame by the test.</summary>
internal sealed class FluidPair : IDisposable
{
    private const string Address = "server";

    /// <summary>Where a client enters: in the middle of the chunk above the ground, at the origin.</summary>
    private static readonly WorldPosition Entry = WorldPosition.FromBlocks(16, 4, 16);

    private readonly LinkHub _hub = new();
    private readonly string _fluids;
    private readonly bool _lights;

    public FluidPair(string fluids = FluidHarness.Water + FluidWorld.Lava, params (string Key, string Value)[] settings)
        : this(false, fluids, settings)
    {
    }

    public FluidPair(bool lights, string fluids, params (string Key, string Value)[] settings)
    {
        _fluids = fluids;
        _lights = lights;
        Server = new FluidWorld(
            fluids,
            hub: _hub,
            radius: 2,
            initialize: context =>
            {
                context.Resolve<INetwork>().Players.SetWorldEntryProvider(context, new FixedEntry());
                Measure(context, TickStages.Late, "nobara.network.voxel.stream");
            },
            streaming:
            [
                (NetworkSettings.Encryption, "false"), (VoxelSettings.ViewRadius, "2"), (VoxelSettings.ViewHeight, "1"),
                (VoxelSettings.SimulationRadius, "1"), (VoxelSettings.SimulationHeight, "1"), .. settings,
            ],
            lights: lights);
        Network.Listen(TestLink.TransportName, Address);
    }

    public FluidWorld Server { get; }

    public List<FluidHarness> Clients { get; } = [];

    public INetwork Network => Server.Harness.Context.Resolve<INetwork>();

    public FluidReplication Replication => (FluidReplication)Server.Harness.Module.Replication!;

    /// <summary>Gets what the systems that send and apply the updates allocated on the loop thread since the last reset, on the server and on its clients.</summary>
    public long Allocated { get; set; }

    public static Grid TerrainOf(FluidHarness client) => client.Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException("No terrain.");

    /// <summary>Starts a client and waits until it holds the chunks around it.</summary>
    /// <param name="name">The name of its player.</param>
    /// <param name="embody">Whether its player has an entity, so that it may place blocks.</param>
    public FluidHarness Connect(string name = "Alice", bool embody = false)
    {
        FluidHarness client = FluidHarness.Start(_fluids, side: Side.Client, hub: _hub, initialize: context => Measure(context, TickStages.World, "nobara.network.voxel.updates"), streaming: [(NetworkSettings.Encryption, "false"), (NetworkSettings.PlayerName, name)], lights: _lights);
        Clients.Add(client);
        client.Context.Resolve<INetwork>().Connect(Address, TestLink.TransportName);
        client.Context.Resolve<IWorldSessions>().Start();
        INetwork network = client.Context.Resolve<INetwork>();
        RunUntil(() => network.Connections is [{ State: ConnectionState.Connected, Player: not null }] && Network.Connections.Any(c => c.Player?.Identity.Name == name && Network.Areas.TryGet(c, out _)), "the area of the client");
        RunUntil(() => Stream(client).PendingChunks == 0 && Stream(client).ChunksSent > 0 && Server.Loading.PendingChunks == 0, "the chunks sent");
        Frame(2);
        RunUntil(() => client.Context.Resolve<IChunkLoading>().PendingChunks == 0, "the chunks loaded");
        if (embody)
        {
            ModuleContext context = Server.Harness.Context;
            IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
            Assert.True(worlds.TryGet(DimensionId.Default, out EntityWorld? world));
            EntityId entity = world!.Create();
            world.Add(entity, worlds.WorldTransform, new WorldTransform(Entry, Quaternion.Identity, Vector3.One));
            context.Resolve<IPlayerEntities>().Bind(Connection(client).Player!, DimensionId.Default, entity);
        }

        return client;
    }

    /// <summary>Gets the connection of a client on the server.</summary>
    public NetworkConnection Connection(FluidHarness client)
    {
        string name = client.Context.Resolve<INetwork>().Connections[0].Player!.Identity.Name;
        return Network.Connections.Single(c => c.Player?.Identity.Name == name);
    }

    public InterestArea Area(FluidHarness client) => Network.Areas.TryGet(Connection(client), out InterestArea? area) ? area! : throw new InvalidOperationException("No area.");

    /// <summary>Gets what the server sent a client of the chunks.</summary>
    public ChunkStreamStatistics Stream(FluidHarness client)
    {
        Assert.True(Server.Harness.Context.Resolve<INetworkChunks>().TryGetStatistics(Connection(client), out ChunkStreamStatistics statistics));
        return statistics;
    }

    /// <summary>Gets what the server sent a client of the fluids.</summary>
    public ChunkUpdateStatistics Sent(FluidHarness client)
    {
        Assert.True(Server.Harness.Context.Resolve<INetworkChunks>().TryGetUpdateStatistics(FluidReplication.UpdatesName, Connection(client), out ChunkUpdateStatistics statistics));
        return statistics;
    }

    /// <summary>Gets what a client received of the fluids.</summary>
    public static ChunkUpdateStatistics Received(FluidHarness client)
    {
        Assert.True(client.Context.Resolve<INetworkChunks>().TryGetUpdateStatistics(FluidReplication.UpdatesName, client.Context.Resolve<INetwork>().Connections[0], out ChunkUpdateStatistics statistics));
        return statistics;
    }

    /// <summary>Runs frames of the clients then of the server.</summary>
    public void Frame(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            foreach (FluidHarness client in Clients) client.Tick();
            Server.Harness.Tick();
        }
    }

    public void RunUntil(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        for (int i = 0; !condition(); i++)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Timed out waiting for {what}.");
            Frame();
            if (i % 16 == 15) Thread.Sleep(1);
        }
    }

    /// <summary>Runs until the fluids of the server are at rest and everything about them was sent and applied.</summary>
    public void Settle()
    {
        RunUntil(() => Server.Simulation.Activity.ActiveCells == 0 && Server.Simulation.Activity.Chunks == 0 && Replication.Tracked == 0, "the rest of the fluids");
        Frame(60);
    }

    /// <summary>Checks that a client holds the blocks and the fluids of its server, cell by cell, in all the chunks it has.</summary>
    /// <returns>The number of cells with a fluid.</returns>
    public int AssertSame(FluidHarness client)
    {
        var chunks = new List<Chunk>();
        TerrainOf(client).Storage.GetResidentChunks(chunks);
        var held = new FluidCell[Chunk.Volume];
        var expected = new FluidCell[Chunk.Volume];
        int wet = 0;
        int compared = 0;
        foreach (Chunk chunk in chunks)
        {
            if (!Server.Terrain.Storage.TryGetChunk(chunk.Coordinate, out Chunk? source)) continue;
            compared++;
            client.Layer.Copy(chunk, held);
            Server.Harness.Layer.Copy(source!, expected);
            for (int i = 0; i < held.Length; i++)
            {
                Assert.True(held[i] == expected[i], $"{chunk.Coordinate} {i}: {held[i]} on the client, {expected[i]} on the server.");
                Assert.Equal(source!.GetState(i), chunk.GetState(i));
                if (!held[i].IsEmpty) wet++;
            }
        }

        Assert.True(compared > 0, "The client holds no chunk.");
        return wet;
    }

    public void Dispose()
    {
        foreach (FluidHarness client in Clients) client.Dispose();
        Server.Dispose();
    }

    private void Measure(ModuleContext context, string stage, string system)
    {
        long start = 0;
        ITickSchedule schedule = context.Resolve<ITickSchedule>();
        schedule.AddSystem(context, "example.game.before", stage, new Mark(() => start = GC.GetAllocatedBytesForCurrentThread()), new TickSystemOptions { Before = [system] });
        schedule.AddSystem(context, "example.game.after", stage, new Mark(() => Allocated += GC.GetAllocatedBytesForCurrentThread() - start), new TickSystemOptions { After = [system] });
    }

    private sealed class Mark(Action action) : ITickSystem
    {
        public void Run(in TickTime time) => action();
    }

    private sealed class FixedEntry : IWorldEntryProvider
    {
        public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) => ValueTask.FromResult(new WorldEntry(DimensionId.Default, Entry));
    }
}
