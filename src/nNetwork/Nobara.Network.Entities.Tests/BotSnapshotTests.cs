// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>The bots of a client context acknowledge the snapshots of their server as a player does, without a world.</summary>
public sealed class BotSnapshotTests
{
    private readonly Dictionary<TestGame, InputType<Steer>> _types = [];

    public BotSnapshotTests()
    {
        TestGame.Setup = game => _types[game] = game.Network.Inputs.Declare<Steer>("example.game.steer");
    }

    [Fact]
    public void A_bot_acknowledges_the_snapshots_it_receives_so_that_the_server_sends_it_deltas()
    {
        using var session = ReplicationSession.Start(clients: 0);
        string address = session.Server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");

        // A client context that does not connect, and hosts two bots.
        var host = new ReplicationEngine(Side.Client, session.Server.Hub);
        session.Clients.Add(host);
        host.Start();
        IReadOnlyList<NetworkBot> bots = host.Network.Bots.Start(_types[host.Game], new Still(), new BotOptions { Address = address, Count = 2 });
        Pump(session, () => host.Network.Bots.ConnectedCount == 2);
        for (int i = 0; i < 3; i++)
        {
            session.Spawn(ReplicationEngine.PigId, WorldPosition.FromBlocks(i * 2, 0, 0));
        }

        Pump(session, () => bots.All(b => b.Statistics.MessagesHandled >= 20));

        foreach (NetworkConnection connection in session.Server.Network.Connections)
        {
            Assert.True(session.Server.Entities.TryGetStatistics(connection, out EntityReplicationStatistics statistics));
            Assert.Equal(3, statistics.VisibleEntities);
            Assert.True(statistics.Snapshots >= 20);

            // Acknowledged: the server measures the age of what the bot holds, a few snapshots at most.
            Assert.InRange(statistics.AverageAcknowledgedAge, 0, 10);
        }

        Assert.All(bots, b => Assert.True(b.Statistics.SnapshotBytes > 0));

        // The host applied nothing: it has no world of its own, and no copy of the pigs.
        Assert.Empty(host.Network.Connections);
        Assert.False(host.Entities.TryGetReceiveStatistics(out EntityReceiveStatistics received) && received.Snapshots > 0);
    }

    private static void Pump(ReplicationSession session, Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > 20_000)
            {
                throw new TimeoutException("The bots did not receive their snapshots in time.");
            }

            session.Frame();
            Thread.Sleep(1);
        }
    }

    private sealed class Still : IBotScript<Steer>
    {
        public Steer Next(NetworkBot bot, ulong tick) => default;
    }
}
