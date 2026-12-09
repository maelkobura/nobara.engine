// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Network.Entities.Tests.Samples;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>Runs the sample of the guide that replicates a component.</summary>
public sealed class SampleTests
{
    [Fact]
    public void The_tractor_of_the_guide_reaches_its_driver_and_hides_in_its_barn()
    {
        var samples = new Dictionary<TestGame, TractorReplication>();
        TestGame.Setup = game =>
        {
            var sample = new TractorReplication();
            sample.Initialize(game.Context);
            samples[game] = sample;
        };
        try
        {
            using var session = ReplicationSession.Start(clients: 2);
            ReplicationEngine driver = session.Clients[0];
            ReplicationEngine other = session.Clients[1];
            TractorReplication server = samples[session.Server.Game];
            server.MakeTractorsImportant(ReplicationEngine.FarmerId);
            using VisibilityFilterHandle filter = server.HideParkedTractors(session.Server.Game.Context);
            EntityId tractor = server.Spawn(session.Server.Game.Worlds.GetDefinition(ReplicationEngine.FarmerId), WorldPosition.FromBlocks(4, 0, 4), session.ConnectionOf(driver));
            Assert.True(session.Server.Entities.TryGetNetworkId(Game.DimensionId.Default, tractor, out NetworkEntityId id));
            session.Server.World.Write(tractor, server.Cargo).Bales = 6;

            EntityId mine = default;
            EntityId theirs = default;
            session.PumpUntil(() => driver.Entities.TryGetEntity(id, out mine) && other.Entities.TryGetEntity(id, out theirs));
            session.PumpUntil(() => driver.World.Read(mine, samples[driver.Game].Cargo).Bales == 6, 30);

            Assert.Equal(120, other.World.Read(theirs, samples[other.Game].Engine).Fuel);
            Assert.False(other.World.Has(theirs, samples[other.Game].Cargo.Untyped));
            Assert.False(other.World.Has(theirs, samples[other.Game].Parked.Untyped));

            session.Server.World.Write(tractor, server.Parked).InBarn = true;
            session.PumpUntil(() => !other.Entities.TryGetEntity(id, out _), 30);
            Assert.True(driver.Entities.TryGetEntity(id, out _));
        }
        finally
        {
            TestGame.Setup = null;
        }
    }

    [Fact]
    public void The_tractor_of_the_guide_moves_on_the_server_with_the_pedal_of_its_driver()
    {
        var samples = new Dictionary<TestGame, TractorDriving>();
        TestGame.Setup = game =>
        {
            var sample = new TractorDriving();
            sample.Initialize(game.Context);
            samples[game] = sample;
        };
        try
        {
            using var session = ReplicationSession.Start();
            ReplicationEngine driver = session.Client;
            EntityId tractor = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(driver));
            session.Server.Game.Players.Bind(session.PlayerOf(driver), Game.DimensionId.Default, tractor);
            session.PumpUntil(() => session.TryGetOnClient(driver, tractor, out _));
            double X() => session.Server.World.Read(tractor, session.Server.Game.Worlds.WorldTransform).Position.RelativeTo(default).X;

            samples[driver.Game].Pedal = 1;
            session.Frames(30);
            double moved = X();
            Assert.True(moved > 3, $"The tractor moved {moved} blocks.");

            samples[driver.Game].Pedal = 0;
            session.Frames(10);
            double stopped = X();
            session.Frames(10);
            Assert.Equal(stopped, X(), 6);
        }
        finally
        {
            TestGame.Setup = null;
        }
    }
}
