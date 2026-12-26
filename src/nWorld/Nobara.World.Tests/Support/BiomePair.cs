// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.World.Tests.Support;

/// <summary>A server that generates a world, and a client that sees a part of it.</summary>
internal sealed class BiomePair : IDisposable
{
    private readonly LinkHub _hub = new();

    public BiomePair(Action<GeneratedWorld>? configure = null, Action<WorldHarness>? configureClient = null)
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
        configureClient?.Invoke(Client);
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
