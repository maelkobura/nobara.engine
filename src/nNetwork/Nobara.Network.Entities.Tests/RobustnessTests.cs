// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

public sealed class RobustnessTests
{
    [Fact]
    public void The_client_converges_with_thirty_percent_of_the_snapshots_and_acknowledgments_lost()
    {
        using var session = ReplicationSession.Start();
        var random = new Random(12);
        session.Server.Game.Link.Drop = (channel, _) => random.NextDouble() < 0.3;
        session.Client.Game.Link.Drop = (channel, _) => random.NextDouble() < 0.3;
        var pigs = new EntityId[20];
        for (int i = 0; i < pigs.Length; i++)
        {
            pigs[i] = session.Spawn(ReplicationEngine.PigId, WorldPosition.FromBlocks(i, 0, 0));
        }

        for (int frame = 0; frame < 120; frame++)
        {
            foreach (EntityId pig in pigs)
            {
                ref Health health = ref session.Server.World.Write(pig, session.Server.Game.Health);
                health.Value += 1;
                health.Mood = frame % 100;
            }

            session.Frame();
        }

        session.PumpUntil(() => pigs.All(pig => Matches(session, pig)), 120);
        Assert.Equal(0, Received(session.Client).Rejected);
    }

    [Fact]
    public void A_client_whose_acknowledged_state_left_the_history_receives_the_entity_in_full()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => Matches(session, pig));
        session.Frames(5);

        // Every snapshot is lost for longer than the history lasts, while the entity changes.
        session.Server.Game.Link.Drop = (channel, _) => channel == NetworkChannel.Snapshots;
        for (int frame = 0; frame < SnapshotWire.HistorySize + 20; frame++)
        {
            session.Server.World.Write(pig, session.Server.Game.Health).Value += 1;
            session.Frame();
        }

        session.Server.Game.Link.Drop = null;
        session.PumpUntil(() => Matches(session, pig), 30);
        Assert.Equal(0, Received(session.Client).Rejected);
        Assert.Equal(1, Received(session.Client).Created);
    }

    [Fact]
    public void An_entity_at_rest_is_not_sent_again_once_its_acknowledged_state_left_the_history()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => Matches(session, pig));
        session.Frames(5);
        long sent = Sent(session);

        session.Frames(SnapshotWire.HistorySize * 3);

        Assert.Equal(sent, Sent(session));

        // A change afterward still reaches the client, in full since its base is gone.
        session.Server.World.Write(pig, session.Server.Game.Health).Value += 7;
        session.PumpUntil(() => Matches(session, pig), 30);
        Assert.Equal(0, Received(session.Client).Rejected);
        Assert.Equal(1, Received(session.Client).Created);
    }

    [Fact]
    public void An_entity_at_rest_for_longer_than_the_sequence_numbers_last_still_rests_after_a_change()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => Matches(session, pig));
        session.Frames(5);
        ReplicationServer server = session.Server.Extension.Replication.Server!;
        NetworkConnection connection = session.ConnectionOf(session.Client);

        for (int round = 0; round < 3; round++)
        {
            // A rest of 45,000 snapshots: past half the range of the sequence numbers, so they no longer order the
            // base, and in steps the client still reads as newer. Three rounds make the numbers come round.
            for (int step = 0; step < 3; step++)
            {
                server.SkipSequences(connection, 15_000);
                session.Frames(2);
            }

            session.Server.World.Write(pig, session.Server.Game.Health).Value += 7;
            session.PumpUntil(() => Matches(session, pig), 30);
            session.Frames(5);

            // Back at rest, the entity sends nothing more.
            long sent = Sent(session);
            session.Frames(SnapshotWire.HistorySize + 10);
            Assert.Equal(sent, Sent(session));
        }

        Assert.Equal(0, Received(session.Client).Rejected);
        Assert.Equal(1, Received(session.Client).Created);
    }

    [Fact]
    public void With_a_small_budget_no_entity_starves()
    {
        const int count = 2000;
        using var session = ReplicationSession.Start(configure: engine =>
        {
            if (engine.Side == Core.Side.Server)
            {
                engine.Setting(NetworkEntitiesSettings.Budget, "16");
            }
        });
        var pigs = new EntityId[count];
        for (int i = 0; i < count; i++)
        {
            pigs[i] = session.Spawn(ReplicationEngine.PigId, WorldPosition.FromBlocks(i % 50, 0, i / 50));
        }

        session.PumpUntil(() => Received(session.Client).Entities == count, 1200);

        // Every entity changes every tick: each must still reach the client within a bounded time.
        int[] seen = new int[count];
        for (int frame = 1; frame <= 300; frame++)
        {
            foreach (EntityId pig in pigs)
            {
                session.Server.World.Write(pig, session.Server.Game.Health).Value = 1000 + frame;
            }

            session.Frame();
        }

        for (int i = 0; i < count; i++)
        {
            Assert.True(session.TryGetOnClient(session.Client, pigs[i], out EntityId local));
            seen[i] = session.Client.World.Read(local, session.Client.Game.Health).Value;
        }

        Assert.All(seen, value => Assert.True(value > 1000, "each entity was updated at least once"));
        Assert.True(session.Server.Entities.TryGetStatistics(session.ConnectionOf(session.Client), out EntityReplicationStatistics statistics));
        Assert.True(statistics.EntitiesDeferred > 0, "the budget is short");
        double bytesPerTick = (double)statistics.SnapshotBytes / statistics.Snapshots;
        Assert.True(bytesPerTick < 16 * 1024 / 30.0 * 1.1, $"the budget holds ({bytesPerTick:F0} bytes per snapshot)");
    }

    [Fact]
    public void A_visibility_filter_hides_an_entity_until_it_is_removed()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, WorldPosition.FromBlocks(2, 0, 0));
        VisibilityFilterHandle filter = session.Server.Entities.AddVisibilityFilter(session.Server.Game.Context, (client, dimension, entity) => entity != pig);

        session.PumpUntil(() => session.TryGetOnClient(session.Client, farmer, out _));
        session.Frames(10);
        Assert.False(session.TryGetOnClient(session.Client, pig, out _));

        filter.Dispose();
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _), 30);

        using VisibilityFilterHandle again = session.Server.Entities.AddVisibilityFilter(session.Server.Game.Context, (client, dimension, entity) => entity != pig);
        session.PumpUntil(() => !session.TryGetOnClient(session.Client, pig, out _), 30);
        Assert.True(session.TryGetOnClient(session.Client, farmer, out _));
    }

    [Fact]
    public void An_entity_that_leaves_the_area_is_destroyed_and_created_again_when_it_comes_back()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _));

        Move(session, pig, WorldPosition.FromBlocks(100_000, 0, 0));
        session.PumpUntil(() => !session.TryGetOnClient(session.Client, pig, out _), 30);
        Assert.Equal(0, Received(session.Client).Entities);

        Move(session, pig, WorldPosition.FromBlocks(1, 0, 1));
        session.Server.World.Write(pig, session.Server.Game.Health).Value = 77;
        session.PumpUntil(() => Matches(session, pig), 30);
        Assert.Equal(2, Received(session.Client).Created);
    }

    [Fact]
    public void An_entity_that_goes_in_and_out_of_the_area_under_loss_converges()
    {
        using var session = ReplicationSession.Start();
        var random = new Random(31);
        session.Server.Game.Link.Drop = (channel, _) => random.NextDouble() < 0.3;
        session.Server.Game.Link.Delay = (channel, _) => random.Next(3);
        session.Client.Game.Link.Drop = (channel, _) => random.NextDouble() < 0.3;
        session.Client.Game.Link.Delay = (channel, _) => random.Next(3);
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        EntityId cow = session.Spawn(ReplicationEngine.PigId, WorldPosition.FromBlocks(2, 0, 0));

        // The pig crosses the edge of the area every few ticks, faster than the acknowledgments come back.
        for (int frame = 0; frame < 300; frame++)
        {
            bool far = (frame / (1 + (frame % 3))) % 2 == 0;
            Move(session, pig, far ? WorldPosition.FromBlocks(100_000, 0, 0) : WorldPosition.FromBlocks(1, 0, 1));
            session.Server.World.Write(cow, session.Server.Game.Health).Value = frame;
            session.Frame();
        }

        Move(session, pig, WorldPosition.FromBlocks(1, 0, 1));
        session.Server.World.Write(pig, session.Server.Game.Health).Value = 99;
        session.PumpUntil(() => Matches(session, pig) && Matches(session, cow), 120);
        Assert.Equal(2, Received(session.Client).Entities);
    }

    [Fact]
    public void A_late_acknowledgment_of_an_earlier_creation_does_not_hide_an_entity_created_again()
    {
        using var session = ReplicationSession.Start();
        WorldPosition far = WorldPosition.FromBlocks(100_000, 0, 0);
        WorldPosition near = WorldPosition.FromBlocks(1, 0, 1);
        EntityId pig = session.Spawn(ReplicationEngine.PigId, far);
        session.Frames(5);

        // The acknowledgments of the client come back late while the pig comes in, leaves, and comes back.
        session.Client.Game.Link.Delay = (channel, _) => channel == NetworkChannel.UnreliableMessages ? 6 : 0;
        Move(session, pig, near);
        session.Frame();
        Move(session, pig, far);
        session.Frame();
        session.Frame();
        Assert.False(session.TryGetOnClient(session.Client, pig, out _));

        // The creation sent again is lost while the acknowledgment of the first one arrives.
        Move(session, pig, near);
        session.Server.Game.Link.Drop = (channel, _) => channel == NetworkChannel.Snapshots;
        session.Frames(10);
        session.Client.Game.Link.Delay = null;
        session.Server.Game.Link.Drop = null;

        session.Server.World.Write(pig, session.Server.Game.Health).Value = 5;
        session.PumpUntil(() => Matches(session, pig), 60);
    }

    [Fact]
    public void An_entity_that_stopped_is_not_extrapolated_after_a_loss()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _));
        session.TryGetOnClient(session.Client, pig, out EntityId local);
        for (int frame = 1; frame <= 20; frame++)
        {
            Move(session, pig, WorldPosition.FromBlocks(frame * 0.25, 0, 0));
            session.Frame();
        }

        session.Frames(10);
        WorldPosition stopped = WorldPosition.FromBlocks(5, 0, 0);

        // A few snapshots lost long after the entity stopped: it stays where it stopped.
        int dropped = 0;
        session.Server.Game.Link.Drop = (channel, _) => channel == NetworkChannel.Snapshots && dropped++ < 3;
        var positions = new List<float>();
        session.Client.Game.AfterInterpolation = () => positions.Add(session.Client.World.Read(local, session.Client.Game.Worlds.WorldTransform).Position.RelativeTo(stopped).Length());
        session.Frames(15);

        Assert.All(positions, distance => Assert.True(distance < 0.01f, $"{distance} blocks from where it stopped"));
        Assert.Equal(0, Received(session.Client).ExtrapolatedTicks);
    }

    [Fact]
    public void The_interpolation_is_smooth_despite_jitter()
    {
        using var session = ReplicationSession.Start();
        var random = new Random(5);
        session.Server.Game.Link.Delay = (channel, _) => random.Next(3);
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _));
        session.TryGetOnClient(session.Client, pig, out EntityId local);
        var positions = new List<double>();
        session.Client.Game.AfterInterpolation = () => positions.Add(session.Client.World.Read(local, session.Client.Game.Worlds.WorldTransform).Position.RelativeTo(default).X);

        const double speed = 0.25;
        for (int frame = 1; frame <= 120; frame++)
        {
            Move(session, pig, WorldPosition.FromBlocks(frame * speed, 0, 0));
            session.Frame();
        }

        // Once the interpolation started, each tick moves the entity forward, close to its speed.
        double[] steps = positions.Skip(10).Zip(positions.Skip(11), (a, b) => b - a).ToArray();
        Assert.NotEmpty(steps);
        Assert.All(steps, step => Assert.InRange(step, 0, speed * 2.5));
        Assert.True(steps.Average() > speed * 0.8, $"average step {steps.Average():F3}");
    }

    [Fact]
    public void The_interpolation_tick_names_the_moment_of_the_server_shown()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _));
        session.TryGetOnClient(session.Client, pig, out EntityId local);
        var shown = new List<(double Tick, double X)>();
        session.Client.Game.AfterInterpolation = () => shown.Add((session.Client.Entities.InterpolationTick, session.Client.World.Read(local, session.Client.Game.Worlds.WorldTransform).Position.RelativeTo(default).X));

        // One block per tick of the server: the position shown tells the moment of the server shown.
        for (int frame = 1; frame <= 60; frame++)
        {
            Move(session, pig, WorldPosition.FromBlocks(frame, 0, 0));
            session.Frame();
        }

        double[] offsets = shown.Skip(20).Select(s => s.X - s.Tick).ToArray();
        Assert.NotEmpty(offsets);
        Assert.True(offsets.Max() - offsets.Min() < 0.1, $"The tick and the position shown drift apart: from {offsets.Min():F3} to {offsets.Max():F3}.");
        Assert.True(shown[^1].Tick > 0);
        Assert.Equal(0, session.Server.Entities.InterpolationTick);
    }

    [Fact]
    public void Positions_a_billion_blocks_away_travel_exactly()
    {
        using var session = ReplicationSession.Start();
        WorldPosition far = WorldPosition.FromBlocks(1e9 + 0.5, 64.25, -1e9 - 0.75);
        // The area of the client goes where the entity is.
        Assert.True(session.Server.Network.Areas.TryGet(session.ConnectionOf(session.Client), out InterestArea? area));
        area.MoveTo(DimensionId.Default, far);

        EntityId pig = session.Spawn(ReplicationEngine.PigId, far);
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _));
        session.Frames(10);

        session.TryGetOnClient(session.Client, pig, out EntityId local);
        WorldPosition received = session.Client.World.Read(local, session.Client.Game.Worlds.WorldTransform).Position;
        Assert.True(received.RelativeTo(far).Length() <= 1f / 512, $"{received} for {far}");
    }

    private static void Move(ReplicationSession session, EntityId entity, WorldPosition position)
    {
        ref WorldTransform transform = ref session.Server.World.Write(entity, session.Server.Game.Worlds.WorldTransform);
        transform = transform with { Position = position };
    }

    private static bool Matches(ReplicationSession session, EntityId serverEntity)
    {
        if (!session.TryGetOnClient(session.Client, serverEntity, out EntityId local))
        {
            return false;
        }

        Health expected = session.Server.World.Read(serverEntity, session.Server.Game.Health);
        Health actual = session.Client.World.Read(local, session.Client.Game.Health);
        return expected.Value == actual.Value && expected.Mood == actual.Mood;
    }

    private static long Sent(ReplicationSession session)
    {
        Assert.True(session.Server.Entities.TryGetStatistics(session.ConnectionOf(session.Client), out EntityReplicationStatistics statistics));
        return statistics.EntitiesSent;
    }

    private static EntityReceiveStatistics Received(ReplicationEngine client)
    {
        Assert.True(client.Entities.TryGetReceiveStatistics(out EntityReceiveStatistics statistics));
        return statistics;
    }
}
