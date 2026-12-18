// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Save.Tests;

/// <summary>The players that nNetwork connects, saved with the entity the game gave them, and the UUID of the world that the server sends.</summary>
public sealed class PlayerSaveTests : IDisposable
{
    private readonly SaveHarness _client = new() { Side = Side.Client };

    public void Dispose() => _client.Dispose();

    [Fact]
    public void ConnectedPlayersAreSavedWithTheirEntity()
    {
        var backend = new MemoryStorageBackend();
        NetworkPlayer first;
        NetworkPlayer second;
        using (SaveGame game = SaveGame.Start(backend, "Alpha", create: true, configure: g =>
        {
            AddNetwork(g.Harness);
            Action<ModuleContext>? initialize = g.Harness.OnInitialize;
            g.Harness.OnInitialize = context =>
            {
                initialize!(context);
                Declare(context);

                // The players of the network, not those of the test game.
                var saves = (WorldSaves)context.Resolve<IWorldSaves>();
                saves.Services = saves.Services with { Players = NetworkSavedPlayers.Create(context, LinkedSavedPlayers.Create(context)) };
            };
        }))
        {
            INetwork network = game.Context.Resolve<INetwork>();
            Assert.Equal(game.Saves.Current!.Id, network.Players.WorldId);
            string address = network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");

            InputType<Nothing> type = null!;
            AddNetwork(_client);
            _client.Resources = game.Harness.Resources;
            _client.OnInitialize = context => type = Declare(context);
            using Engine host = _client.Start();
            _client.Context.Resolve<INetwork>().Bots.Start(type, new Idle(), new BotOptions { Address = address, Count = 2 });
            game.Harness.TickUntil(game.Engine, () =>
            {
                _client.Tick(host);
                Thread.Sleep(1);
                return network.Players.Players.Count == 2;
            });
            (first, second) = (network.Players.Players[0], network.Players.Players[1]);
            game.Context.Resolve<IPlayerEntities>().Bind(first, DimensionId.Default, game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 6));

            SavePointResult point = game.Save();

            // The second player has no entity yet; the ledger has one section for the world, one for the dimension, and one per player.
            Assert.Equal((true, 2, 1, 4), (point.Succeeded, point.Players, point.Entities, point.Sections));
            game.EndSession();
            Assert.Equal(Guid.Empty, network.Players.WorldId);
        }

        using var saved = new SavedWorldReader(backend, "Alpha");
        Assert.Equal((first.Identity.Name, 6), (saved.Player(first.Identity.Uuid)!.Name, SavedWorldReader.HealthOf(saved.Player(first.Identity.Uuid)!.Entity)));
        Assert.Equal(second.Identity.Name, saved.Player(second.Identity.Uuid)!.Name);
        Assert.Null(saved.Player(second.Identity.Uuid)!.Entity);
        Assert.NotNull(saved.Ledger(SaveDomain.Of(second.Identity.Uuid)));
        Assert.Empty(saved.Pigs(new ChunkCoordinate(0, 0, 0)));
    }

    private static void AddNetwork(SaveHarness harness)
    {
        harness.Modules.Add((NetworkModule.ModuleId, typeof(NetworkModule)));
        harness.Modules.Add((NetworkEntitiesModule.ModuleId, typeof(NetworkEntitiesModule)));
    }

    private static InputType<Nothing> Declare(ModuleContext context) => context.Resolve<INetwork>().Inputs.Declare<Nothing>("example.save.nothing");

    private sealed class Idle : IBotScript<Nothing>
    {
        public Nothing Next(NetworkBot bot, ulong tick) => default;
    }

    /// <summary>An input that holds nothing.</summary>
    private struct Nothing : INetSerializable<Nothing>
    {
        public static int MaxBitCount => 0;

        public static int MaxDeltaBitCount => 0;

        public static void Write(ref BitWriter writer, in Nothing value)
        {
        }

        public static bool Read(ref BitReader reader, out Nothing value)
        {
            value = default;
            return true;
        }

        public static bool HasChanges(in Nothing baseline, in Nothing value) => false;

        public static void WriteDelta(ref BitWriter writer, in Nothing baseline, in Nothing value)
        {
        }

        public static bool ReadDelta(ref BitReader reader, in Nothing baseline, out Nothing value)
        {
            value = default;
            return true;
        }
    }
}
