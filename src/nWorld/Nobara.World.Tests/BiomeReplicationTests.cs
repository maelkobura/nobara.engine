// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.ResourceCompiler.Nof;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>The biomes that a client knows: those of the server, chunk by chunk.</summary>
public sealed class BiomeReplicationTests
{
    private delegate object? Reader(ref BitReader reader);

    [Fact]
    public void AClientHasTheBiomesOfTheServerAndTheirChanges()
    {
        using var pair = new Pair();
        AssertSame(pair, minimum: 27);

        var chunk = new ChunkCoordinate(0, 0, 0);
        var changes = new List<BiomeMapChange>();
        pair.ClientMaps.SubscribeChanged(pair.Client.PlayContext, changes.Add);
        Biome placeholder = pair.Server.Biomes.Placeholder;
        Assert.True(pair.Server.Maps.SetBiome(DimensionId.Default, new BlockCoordinate(1, 1, 1), new BlockCoordinate(20, 2, 2), placeholder));
        pair.RunUntil(() => changes.Count > 0);
        Assert.Equal(chunk, Assert.Single(changes).Chunk);
        Assert.Equal(BiomeWorlds.Placeholder, changes[0].Map.GetObjectId(0));
        AssertSame(pair, minimum: 27);

        Assert.Throws<InvalidOperationException>(() => pair.ClientMaps.SetBiome(DimensionId.Default, default, default, pair.Client.PlayContext.Resolve<IBiomeRegistry>().Placeholder));
    }

    [Fact]
    public void AClientThatComesBackHasTheBiomesAgain()
    {
        using var pair = new Pair();
        IWorldSessions sessions = pair.Client.PlayContext.Resolve<IWorldSessions>();
        INetwork network = pair.Client.PlayContext.Resolve<INetwork>();
        network.Disconnect(network.Connections.Single());
        sessions.End();
        pair.RunUntil(() => sessions.State == SessionState.None);
        Assert.False(pair.ClientMaps.TryGetMap(DimensionId.Default, default, out _));

        pair.Join();
        AssertSame(pair, minimum: 27);
    }

    [Fact]
    public void AClientSeesThePlaceholderForABiomeThatTheServerDoesNotKnow()
    {
        var backend = new MemoryStorageBackend();
        CompiledModule swamps = BiomeWorlds.Module("another.swamps", ("Swamp", "<Axis name=\"depth\" max=\"30\"/>"));
        using (GeneratedWorld world = BiomeWorlds.Start(w =>
        {
            (w.Harness.Backend, w.World) = (backend, "Swamps");
            w.Mods.Add(swamps);
        }))
        {
            world.Load(GeneratedWorld.Box(1, -1, 1));
            world.Save();
        }

        using var pair = new Pair(w => (w.Harness.Backend, w.World) = (backend, "Swamps"));
        var chunk = new ChunkCoordinate(0, 0, 0);
        Assert.Contains("biome:another.swamps.swamp", pair.Server.BiomeIds(chunk));
        Assert.Contains(BiomeWorlds.Placeholder, pair.ClientIds(chunk));
        AssertSame(pair, minimum: 27);
    }

    [Fact]
    public void MalformedBiomesAreRefused()
    {
        MethodInfo method = typeof(WorldModule).Assembly.GetType("Nobara.World.BiomeAttachment")!.GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Static)!;
        Reader read = method.CreateDelegate<Reader>();

        Assert.NotNull(Read([1, 5]));
        Assert.NotNull(Read([2, 5, 6, .. new byte[64]]));
        Assert.Null(Read([]));
        Assert.Null(Read([0]));

        // More biomes than cells, a biome out of range, cells that are missing, too many, or without a biome.
        Assert.Null(Read([0x81, 0x04, .. new byte[2000]]));
        Assert.Null(Read([1, 0x80, 0x80, 0x04]));
        Assert.Null(Read([2, 5, 6, .. new byte[63]]));
        Assert.Null(Read([2, 5, 6, .. new byte[65]]));
        Assert.Null(Read([1, 5, 0]));
        Assert.Null(Read([3, 5, 6, 7, .. Enumerable.Repeat((byte)0xFF, 128)]));

        object? Read(byte[] bytes)
        {
            var reader = new BitReader(bytes);
            return read(ref reader);
        }
    }

    // Every chunk that the client holds has the biomes of the server.
    private static void AssertSame(Pair pair, int minimum)
    {
        int compared = 0;
        foreach (ChunkCoordinate chunk in GeneratedWorld.Box(4, -3, 3))
        {
            if (!pair.ClientMaps.TryGetMap(DimensionId.Default, chunk, out BiomeMap? held)) continue;
            BiomeMap map = pair.Server.Map(chunk);
            Assert.True(held.IsKnown);
            for (int i = 0; i < BiomeMap.CellCount; i++) Assert.Equal(map.GetBiome(i).ObjectId, held.GetBiome(i).ObjectId);
            compared++;
        }

        Assert.True(compared >= minimum, $"{compared} chunks");
    }

    /// <summary>A server that generates a world, and a client that sees a part of it.</summary>
    private sealed class Pair : IDisposable
    {
        private readonly LinkHub _hub = new();

        public Pair(Action<GeneratedWorld>? configure = null)
        {
            Server = BiomeWorlds.Start(world =>
            {
                Configure(world.Harness);
                configure?.Invoke(world);
            });
            INetwork network = Server.Context.Resolve<INetwork>();
            network.Listen("link", "server");

            Configure(Client);
            Client.With(GeneratedWorld.Worlds(BiomeWorlds.Band()), BiomeWorlds.Default);
            ClientEngine = Client.Start(Side.Client);
            Join();
        }

        public void Join()
        {
            Client.PlayContext.Resolve<INetwork>().Connect("server", "link");
            Client.PlayContext.Resolve<IWorldSessions>().Start();
            RunUntil(() => GeneratedWorld.Box(1, -1, 1).All(c => ClientMaps.TryGetMap(DimensionId.Default, c, out _)));
        }

        public GeneratedWorld Server { get; }

        public WorldHarness Client { get; } = new();

        public Engine ClientEngine { get; }

        public IBiomeMaps ClientMaps => Client.PlayContext.Resolve<IBiomeMaps>();

        public string[] ClientIds(ChunkCoordinate chunk)
        {
            Assert.True(ClientMaps.TryGetMap(DimensionId.Default, chunk, out BiomeMap? map));
            return [.. Enumerable.Range(0, BiomeMap.CellCount).Select(map.GetObjectId)];
        }

        public void RunUntil(Func<bool> condition) => Server.RunUntil(() =>
        {
            Client.Tick(ClientEngine);
            return condition();
        });

        public void Dispose()
        {
            ClientEngine.Dispose();
            Client.Dispose();
            Server.Dispose();
        }

        private void Configure(WorldHarness harness)
        {
            harness.Hub = _hub;
            harness.Defaults[NetworkSettings.Encryption] = "false";
            harness.Defaults[NetworkSettings.PlayerName] = "Alice";
            harness.Defaults[VoxelSettings.ViewRadius] = "3";
            harness.Defaults[VoxelSettings.ViewHeight] = "1";
            harness.Defaults[VoxelSettings.SimulationRadius] = "1";
            harness.Defaults[VoxelSettings.SimulationHeight] = "1";
        }
    }
}
