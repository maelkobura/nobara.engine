// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>
/// The lookups by entity run inside the tick system of another module, which
/// declares nothing of the replication: in development mode, they declare
/// their own read.
/// </summary>
public sealed class LookupAccessTests : IDisposable
{
    private readonly Dictionary<TestGame, Lookup> _lookups = [];

    public LookupAccessTests()
    {
        TestGame.Setup = game =>
        {
            var lookup = new Lookup(game);
            _lookups[game] = lookup;
            game.Context.Resolve<ITickSchedule>().AddSystem(game.Context, ReplicationEngine.GameId + ".lookup", TickStages.Late, lookup, new TickSystemOptions { Side = game.Context.Side });
        };
    }

    [Fact]
    public void A_tick_system_that_declares_nothing_finds_the_owner_of_an_entity_on_the_server()
    {
        using var session = ReplicationSession.Start();
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(session.Client));
        Lookup lookup = _lookups[session.Server.Game];
        lookup.Target = farmer;

        session.PumpUntil(() => lookup.Owner is not null, 30);

        Assert.Same(session.ConnectionOf(session.Client), lookup.Owner);
        Assert.True(lookup.FoundId);
    }

    [Fact]
    public void A_tick_system_that_declares_nothing_finds_the_network_identifier_of_an_entity_on_the_client()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        EntityId local = default;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out local));
        Lookup lookup = _lookups[session.Client.Game];
        lookup.Target = local;

        session.PumpUntil(() => lookup.FoundId, 30);

        Assert.True(lookup.FoundId);
    }

    public void Dispose() => TestGame.Setup = null;

    private sealed class Lookup(TestGame game) : ITickSystem
    {
        public EntityId? Target { get; set; }

        public NetworkConnection? Owner { get; private set; }

        public bool FoundId { get; private set; }

        public void Run(in TickTime time)
        {
            if (Target is not { } entity)
            {
                return;
            }

            if (game.Entities.TryGetOwner(DimensionId.Default, entity, out NetworkConnection? owner))
            {
                Owner = owner;
            }

            FoundId = game.Entities.TryGetNetworkId(DimensionId.Default, entity, out _);
        }
    }
}
