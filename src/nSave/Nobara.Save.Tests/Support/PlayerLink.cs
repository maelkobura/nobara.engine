// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Save.Tests.Support;

/// <summary>A client of a game, whose only player joins and leaves.</summary>
internal sealed class PlayerLink : IDisposable
{
    private readonly SaveHarness _client = new() { Side = Side.Client };
    private readonly SaveGame _game;
    private readonly Engine _host;
    private readonly string _address;
    private readonly InputType<Nothing> _type;

    public PlayerLink(SaveGame game)
    {
        _game = game;
        _address = Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
        InputType<Nothing>? type = null;
        AddNetwork(_client);
        _client.Modules.AddRange(game.Harness.Modules.ExceptBy(_client.Modules.Select(m => m.Id), m => m.Id));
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

    /// <summary>Starts a server with a network, whose players are saved.</summary>
    public static SaveGame StartServer(IStorageBackend backend, bool create, Action<ModuleContext>? then = null, Action<SaveGame>? configure = null) => SaveGame.Start(backend, "Alpha", create, configure: g =>
    {
        AddNetwork(g.Harness);
        configure?.Invoke(g);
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

    /// <summary>Adds the modules of the network to an engine.</summary>
    public static void AddNetwork(SaveHarness harness)
    {
        harness.Modules.Add((NetworkModule.ModuleId, typeof(NetworkModule)));
        harness.Modules.Add((NetworkEntitiesModule.ModuleId, typeof(NetworkEntitiesModule)));
    }

    /// <summary>Declares the input that both ends share.</summary>
    public static InputType<Nothing> Declare(ModuleContext context) => context.Resolve<INetwork>().Inputs.Declare<Nothing>("example.save.nothing");

    /// <summary>A bot that does nothing.</summary>
    public sealed class Idle : IBotScript<Nothing>
    {
        public Nothing Next(NetworkBot bot, ulong tick) => default;
    }

    /// <summary>An input that holds nothing.</summary>
    public struct Nothing : INetSerializable<Nothing>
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
