// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Save.Records;
using Nobara.Save.Tests.Samples;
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

    [Fact]
    public void APlayerComesBackWhereTheyLeftWithTheirEntityAndTheirSection()
    {
        var backend = new MemoryStorageBackend();
        Guid id;
        using (SaveGame game = StartServer(backend, create: true))
        {
            ModuleContext context = game.Context;
            using Link link = Connect(game);
            NetworkPlayer player = link.Join("Ada");
            id = player.Identity.Uuid;

            // Unknown to the save: nothing is loaded, and the game creates their entity.
            Assert.Equal(default, player.Entry);
            Assert.DoesNotContain(game.Ledger.Loaded, l => l.Domain == SaveDomain.Of(id));
            Assert.False(context.Resolve<IPlayerEntities>().TryGetEntity(player, out _, out _));
            EntityId entity = game.SpawnPig(new WorldPosition(31_250_000, 2, -31_250_000, new(3.5f, 1f, 2.25f)), 8);
            context.Resolve<IPlayerEntities>().Bind(player, DimensionId.Default, entity);
            game.Ledger.Values[SaveDomain.Of(id)] = 41;

            // They leave and return between two points: their data comes from the cache, and the save does not hold it yet.
            link.Leave();
            Assert.False(game.World.IsAlive(entity));
            Assert.Equal([(8, EntityRemovalReason.Unloaded)], game.Removals);
            Assert.Equal([SaveDomain.Of(id)], game.Ledger.Unloaded);
            using (var reader = new SavedWorldReader(game)) Assert.Null(reader.Player(id));
            game.Ledger.Values.Clear();
            player = link.Join("Ada");
            Verify(game, player);
            Assert.True(game.Save().Succeeded);
            Assert.Equal((0, 0, 0), (game.Save().Players, game.Saves.LastPoint!.Entities, game.Saves.LastPoint.Sections));

            // What happens after the point and leaves with the player is lost in a crash.
            game.Ledger.Values[SaveDomain.Of(id)] = 99;
            game.Participants[SaveDomainKind.Player].MarkChanged(SaveDomain.Of(id));
            link.Leave();
        }

        using (SaveGame game = StartServer(backend, create: false))
        {
            using Link link = Connect(game);
            Verify(game, link.Join("Ada"));
        }

        void Verify(SaveGame game, NetworkPlayer player)
        {
            Assert.Equal(id, player.Identity.Uuid);
            Assert.Equal(new WorldPosition(31_250_000, 2, -31_250_000, new(3.5f, 1f, 2.25f)), player.Entry.Position);
            Assert.Equal(41, game.Ledger.Values[SaveDomain.Of(id)]);
            Assert.True(game.Context.Resolve<IPlayerEntities>().TryGetEntity(player, out _, out EntityId entity));
            Assert.Equal(8, game.World.Read(entity, game.Health).Value);
            Assert.Equal(player.Entry.Position, game.World.Read(entity, game.Context.Resolve<IEntityWorlds>().WorldTransform).Position);
        }
    }

    [Fact]
    public void APlayerConnectedAgainBeforeTheyLeftKeepsWhatIsInMemory()
    {
        using SaveGame game = StartServer(new MemoryStorageBackend(), create: true);
        using Link link = Connect(game);
        NetworkPlayer player = link.Join("Ada");
        var id = SaveDomain.Of(player.Identity.Uuid);
        EntityId entity = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 8);
        IPlayerEntities entities = game.Context.Resolve<IPlayerEntities>();
        entities.Bind(player, DimensionId.Default, entity);
        game.Ledger.Values[id] = 41;
        Assert.True(game.Save().Succeeded);
        game.Ledger.Values[id] = 42;
        game.World.Set(entity, game.Health, new Health { Value = 9 });

        NetworkPlayer again = link.Replace("Ada");

        Assert.NotSame(player, again);
        Assert.True(entities.TryGetEntity(again, out _, out EntityId same));
        Assert.Equal((entity, 9, 42), (same, game.World.Read(same, game.Health).Value, game.Ledger.Values[id]));
        Assert.DoesNotContain(game.Ledger.Loaded, l => l.Domain == id);
        Assert.Empty(game.Ledger.Unloaded);
        Assert.Equal(1, game.Save().Players);
    }

    [Fact]
    public void AGameGivesAnEntityToNewPlayersOnly()
    {
        FarmPlayers players = null!;
        using SaveGame game = StartServer(new MemoryStorageBackend(), create: true, context => players = new FarmPlayers(context, SaveGame.Pig));
        using Link link = Connect(game);
        IPlayerEntities entities = game.Context.Resolve<IPlayerEntities>();
        Assert.True(entities.TryGetEntity(link.Join("Ada"), out _, out EntityId entity));
        game.World.Set(entity, game.Health, new Health { Value = 3 });
        link.Leave();

        Assert.True(entities.TryGetEntity(link.Join("Ada"), out _, out entity));

        Assert.Equal((1, 3), (players.Newcomers, game.World.Read(entity, game.Health).Value));
    }

    [Fact]
    public void APlayerWhoseDataCannotBeLoadedDoesNotEnterAndLosesNothing()
    {
        var backend = new MemoryStorageBackend();
        Guid id;
        byte[] damaged = [1, 2, 3];
        using (SaveGame game = StartServer(backend, create: true))
        {
            using Link link = Connect(game);
            NetworkPlayer player = link.Join("Ada");
            id = player.Identity.Uuid;
            game.Ledger.Values[SaveDomain.Of(id)] = 41;
            Assert.True(game.Save().Succeeded);
            link.Leave();
        }

        // A participant that cannot take its section: the player is disconnected.
        using (SaveGame game = StartServer(backend, create: false))
        {
            using Link link = Connect(game);
            game.Ledger.FailLoad = true;
            link.Try("Ada");
            Assert.Empty(game.Context.Resolve<INetwork>().Players.Players);
            Assert.True(game.Save().Succeeded);
        }

        using (var world = new SavedWorldReader(backend, "Alpha"))
        {
            Assert.Equal(41, world.Ledger(SaveDomain.Of(id)));
            world.Overwrite(SaveKeys.PlayerRecord(id), damaged);
        }

        // A record that cannot be read: the player is refused before they enter.
        using (SaveGame game = StartServer(backend, create: false))
        {
            using Link link = Connect(game);
            link.Try("Ada");
            Assert.Empty(game.Context.Resolve<INetwork>().Players.Players);
            Assert.Contains(game.Harness.Log.Entries, e => e.ToString().Contains("is refused, and the save stays as it is", StringComparison.Ordinal));
            Assert.True(game.Save().Succeeded);
        }

        using var saved = new SavedWorldReader(backend, "Alpha");
        Assert.Equal(StorageFailure.Corrupted, Assert.Throws<StorageException>(() => saved.Player(id)).Reason);
        Assert.Equal(41, saved.Ledger(SaveDomain.Of(id)));
    }

    [Fact]
    public void APlayerWhoseEntityCannotBeReadDoesNotEnterAndLosesNothing()
    {
        var backend = new MemoryStorageBackend();
        Guid id;
        using (SaveGame game = StartServer(backend, create: true))
        {
            using Link link = Connect(game);
            NetworkPlayer player = link.Join("Ada");
            id = player.Identity.Uuid;
            game.Context.Resolve<IPlayerEntities>().Bind(player, DimensionId.Default, game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 8));
            link.Leave();
            Assert.True(game.Save().Succeeded);
        }

        PlayerRecord damaged;
        using (var world = new SavedWorldReader(backend, "Alpha"))
        {
            damaged = world.Player(id)!;
            damaged.Entity.Components.Single(c => c.Type == "example.save.health").Data = ByteString.CopyFrom(0xFF);
            world.Overwrite(SaveKeys.PlayerRecord(id), damaged);
        }

        using (SaveGame game = StartServer(backend, create: false))
        {
            using Link link = Connect(game);
            link.Try("Ada");
            Assert.Empty(game.Context.Resolve<INetwork>().Players.Players);
            Assert.Empty(game.LivingPigs());
            Assert.True(game.Save().Succeeded);
        }

        using var saved = new SavedWorldReader(backend, "Alpha");
        Assert.Equal(damaged, saved.Player(id));
    }

    [Fact]
    public void AnEntityAttachedToAPlayerFindsThemAgainWhenTheyReturn()
    {
        using SaveGame game = StartServer(new MemoryStorageBackend(), create: true);
        using Link link = Connect(game);
        IPlayerEntities entities = game.Context.Resolve<IPlayerEntities>();
        NetworkPlayer player = link.Join("Ada");
        EntityId body = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 8);
        entities.Bind(player, DimensionId.Default, body);
        EntityId pet = game.SpawnPig(WorldPosition.FromBlocks(2, 1, 1), 3);
        game.World.SetParent(pet, body);
        Assert.True(game.Save().Succeeded);

        link.Leave();
        Assert.True(game.World.IsAlive(pet) && game.World.GetParent(pet).IsNull);
        player = link.Join("Ada");
        game.Tick(2);
        Assert.True(entities.TryGetEntity(player, out _, out EntityId back));
        Assert.Equal(back, game.World.GetParent(pet));
    }

    [Fact]
    public void ASectionThatFailsToSerializeAsAPlayerLeavesDoesNotHideTheOneOfTheSave()
    {
        using SaveGame game = StartServer(new MemoryStorageBackend(), create: true);
        using Link link = Connect(game);
        SaveDomain domain = SaveDomain.Of(link.Join("Ada").Identity.Uuid);
        game.Ledger.Values[domain] = 41;
        Assert.True(game.Save().Succeeded);

        game.Ledger.Values[domain] = 99;
        game.Participants[SaveDomainKind.Player].MarkChanged(domain);
        game.Ledger.FailSerialize = true;
        link.Leave();
        game.Ledger.Values.Clear();
        link.Join("Ada");
        Assert.Equal(41, game.Ledger.Values[domain]);
    }

    private static SaveGame StartServer(IStorageBackend backend, bool create, Action<ModuleContext>? then = null) => SaveGame.Start(backend, "Alpha", create, configure: g =>
    {
        AddNetwork(g.Harness);
        Action<ModuleContext>? initialize = g.Harness.OnInitialize;
        g.Harness.OnInitialize = context =>
        {
            initialize!(context);
            Declare(context);
            var saves = (WorldSaves)context.Resolve<IWorldSaves>();
            saves.Services = saves.Services with { Players = NetworkSavedPlayers.Create(context, LinkedSavedPlayers.Create(context)) };
            then?.Invoke(context);
        };
    });

    private static Link Connect(SaveGame game) => new(game);

    /// <summary>A client of a game, whose only player joins and leaves.</summary>
    private sealed class Link : IDisposable
    {
        private readonly SaveHarness _client = new() { Side = Side.Client };
        private readonly SaveGame _game;
        private readonly Engine _host;
        private readonly string _address;
        private readonly InputType<Nothing> _type;

        public Link(SaveGame game)
        {
            _game = game;
            _address = Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
            InputType<Nothing>? type = null;
            AddNetwork(_client);
            _client.Resources = game.Harness.Resources;
            _client.OnInitialize = context => type = Declare(context);
            _host = _client.Start();
            _type = type!;
        }

        private INetwork Network => _game.Context.Resolve<INetwork>();

        private INetworkBots Bots => _client.Context.Resolve<INetwork>().Bots;

        public NetworkPlayer Join(string name)
        {
            Start(name);
            Run(() => Network.Players.Players.Count == 1);
            return Network.Players.Players[0];
        }

        /// <summary>Connects the same player a second time, which closes their first connection.</summary>
        public NetworkPlayer Replace(string name)
        {
            NetworkPlayer first = Network.Players.Players[0];
            Start(name);
            Run(() => Network.Players.Players.Count == 1 && !ReferenceEquals(Network.Players.Players[0], first));
            return Network.Players.Players[0];
        }

        /// <summary>Connects a player whom the server does not let in, or not for long.</summary>
        public void Try(string name)
        {
            Start(name);
            Run(() => Bots.Bots.Count == 0 || Bots.Bots[0].Connection?.State == ConnectionState.Disconnected);
        }

        public void Leave()
        {
            Bots.StopAll();
            Run(() => Network.Players.Players.Count == 0);
        }

        public void Dispose()
        {
            _host.Dispose();
            _client.Dispose();
        }

        private void Start(string name) => Bots.Start(_type, new Idle(), new BotOptions { Address = _address, Names = [name] });

        private void Run(Func<bool> condition) => _game.Harness.TickUntil(_game.Engine, () =>
        {
            _client.Tick(_host);
            Thread.Sleep(1);
            return condition();
        });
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
