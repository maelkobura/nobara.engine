// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Physics.Tests.Samples;
using Nobara.Physics.Tests.Support;
using Nobara.Voxel;
using Xunit.Abstractions;

namespace Nobara.Physics.Tests;

/// <summary>
/// The prediction of the movement of the local player: a server and a client
/// over a link with 100 ms of round trip, jitter and loss; the client moves
/// its player at once and corrects it from the states of the server.
/// </summary>
[Collection(nameof(PredictionTests))]
public sealed class PredictionTests(ITestOutputHelper output)
{
    private static readonly TimeSpan OneWay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan Jitter = TimeSpan.FromMilliseconds(15);

    [Fact]
    public void A_player_walks_in_a_straight_line_without_a_correction()
    {
        using PredictionPair pair = Ready();
        long corrections = pair.Prediction.Corrections;
        WorldPosition start = pair.ClientPosition;

        pair.Client.Game.Input = new Walk { Z = 1 };
        pair.Frames(10);

        // The client moved at once, five ticks before the server could tell it to.
        Assert.True(pair.ClientPosition.RelativeTo(start).Z > 0.5f, $"The client moved {pair.ClientPosition.RelativeTo(start).Z} blocks.");
        pair.Frames(110);
        pair.Client.Game.Input = default;
        pair.Frames(60);

        Assert.True(pair.Prediction.Resynchronizations > 0, "The start placed the player without a resynchronization.");
        Assert.Equal(corrections, pair.Prediction.Corrections);
        Assert.True(pair.Prediction.Confirmations > 50, $"{pair.Prediction.Confirmations} confirmations.");
        AssertTogether(pair);
    }

    [Fact]
    public void A_player_stops_at_a_wall_where_the_server_stops_it()
    {
        using PredictionPair pair = Ready();
        long corrections = pair.Prediction.Corrections;

        pair.Client.Game.Input = new Walk { X = 1 };
        pair.Frames(120);   // 8 blocks at most, from X = 8 to the wall at X = 12

        float clientX = pair.ClientPosition.RelativeTo(WorldPosition.FromBlocks(0, 0, 0)).X;
        pair.Client.Game.Input = default;
        pair.Frames(30);

        Assert.True(clientX < GroundTerrain.WallX && clientX > GroundTerrain.WallX - 0.5f, $"The client stood at X = {clientX}.");
        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Fact]
    public void A_player_jumps_and_lands_without_a_correction()
    {
        using PredictionPair pair = Ready();
        long corrections = pair.Prediction.Corrections;
        float ground = Height(pair.ClientPosition);

        pair.Client.Game.Input = new Walk { Jump = true, X = 0.5f };
        float highest = 0;
        for (int i = 0; i < 90; i++)
        {
            pair.Frame();
            highest = MathF.Max(highest, Height(pair.ClientPosition) - ground);
            if (i == 4)
            {
                pair.Client.Game.Input = new Walk { X = 0.5f };
            }
        }

        pair.Client.Game.Input = default;
        pair.Frames(30);

        Assert.True(highest > 1, $"The client jumped {highest} blocks.");
        Assert.True(pair.Client.Game.World.Read(pair.Client.Game.Player!.Value, pair.Client.Game.CharacterStateComponent).IsGrounded);
        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Fact]
    public void A_teleport_of_the_server_is_reconciled_and_smoothed()
    {
        using PredictionPair pair = Ready();
        long corrections = pair.Prediction.Corrections;
        long replayed = pair.Prediction.ReplayedTicks;
        pair.Client.Game.Input = new Walk { Z = 0.5f };
        pair.Frames(20);

        // The server moves the player three blocks back: the client predicted a place it never reaches.
        EntityId player = pair.Server.Game.Player!.Value;
        ref WorldTransform transform = ref pair.Server.Game.World.Write(player, pair.Server.Game.Worlds.WorldTransform);
        transform = transform with { Position = transform.Position.Offset(new Vector3(-3, 0, 0)) };
        WorldPosition drawn = Drawn(pair);
        for (int i = 0; pair.Prediction.Corrections == corrections; i++)
        {
            Assert.True(i < 60, "No correction.");
            drawn = Drawn(pair);
            pair.Frame();
        }

        // What is drawn goes on from where it was and starts to slide: the jump is in the offset of the correction, which fades from this tick on.
        Assert.True(Drawn(pair).RelativeTo(drawn).Length() < pair.Prediction.LastCorrection / 2, $"The drawn farmer jumped {Drawn(pair).RelativeTo(drawn)}.");

        PredictionStatistics corrected = pair.Prediction;
        output.WriteLine(corrected.ToString());
        Assert.InRange(corrected.LastCorrection, 2.5f, 3.5f);
        Assert.True(corrected.ReplayedTicks > replayed, "The correction replayed nothing.");

        // The simulated state jumped; what is drawn starts where it was and slides to it.
        Vector3 offset = Correction(pair);
        Assert.True(offset.X > 2, $"The smoothing starts {offset} away.");
        pair.Frames(6);
        Vector3 later = Correction(pair);
        Assert.True(later.X > 0 && later.X < offset.X, $"The smoothing went from {offset} to {later}.");
        pair.Frames(120);
        Assert.Equal(Vector3.Zero, Correction(pair));

        pair.Client.Game.Input = default;
        pair.Frames(30);
        Assert.Equal(corrections + 1, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Fact]
    public void A_player_on_a_grid_that_turns_for_1000_ticks_does_not_drift()
    {
        WorldPosition origin = WorldPosition.FromBlocks(8, 4, 8);
        using var pair = new PredictionPair(origin.Offset(new Vector3(1.5f, 1.2f, 0.5f)));
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        PredictionGame server = pair.Server.Game;
        pair.UntilServerSession();
        Grid grid = server.Platform(origin, Quaternion.Identity);
        pair.UntilPredicting();
        Assert.Equal(grid.Entity, State(pair.Server).Support);
        Assert.False(State(pair.Client).Support.IsNull);

        BodyHandle body = server.Physics.AddBody(DimensionId.Default, grid.Entity, new BodyDescription { Kind = BodyKind.Kinematic, Shape = server.Physics.CreateVoxels(grid, Vector3.Zero), Mass = 1 });
        server.Physics.SetVelocity(body, Vector3.Zero, new Vector3(0, 1, 0));   // one radian per second
        pair.Frames(60);
        long corrections = pair.Prediction.Corrections;
        float drift = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            pair.Frames(2);
            drift = MathF.Max(drift, Vector3.Distance(Local(pair.Client), Local(pair.Server)));
        }

        output.WriteLine($"Drift: {drift}; {pair.Prediction}");
        Assert.True(drift < MovementPrediction.PositionTolerance, $"The client drifted {drift} blocks from the server on the grid.");
        Assert.Equal(corrections, pair.Prediction.Corrections);
        Assert.True(State(pair.Client).IsGrounded);
        Assert.True(2 * MathF.Acos(MathF.Abs(grid.Transform.Rotation.W)) > 0.1f, "The grid did not turn.");
    }

    [Fact]
    public void A_player_who_walks_off_a_moving_grid_keeps_its_speed_without_a_correction()
    {
        // The body of the grid is frozen on the client: the speed the player leaves with comes from the motion the client sees.
        WorldPosition origin = WorldPosition.FromBlocks(8, 4, 8);
        using var pair = new PredictionPair(origin.Offset(new Vector3(0.5f, 1.2f, 0.5f)));
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        PredictionGame server = pair.Server.Game;
        pair.UntilServerSession();
        Grid grid = server.Platform(origin, Quaternion.Identity);
        pair.UntilPredicting();
        BodyHandle body = server.Physics.AddBody(DimensionId.Default, grid.Entity, new BodyDescription { Kind = BodyKind.Kinematic, Shape = server.Physics.CreateVoxels(grid, Vector3.Zero), Mass = 1 });
        server.Physics.SetVelocity(body, new Vector3(0, 0, 1), Vector3.Zero);
        pair.Frames(60);
        long corrections = pair.Prediction.Corrections;

        pair.Client.Game.Input = new Walk { X = -1 };
        pair.Frames(60);
        pair.Client.Game.Input = default;
        pair.Frames(120);

        output.WriteLine(pair.Prediction.ToString());
        Assert.True(State(pair.Server).Support.IsNull, "The player did not leave the grid.");
        Assert.True(State(pair.Server).IsGrounded);
        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Fact]
    public void A_player_jumps_onto_a_turning_grid_without_a_correction()
    {
        // Landing on the grid, the player reads its velocity in the frame of the grid as the grid will be.
        WorldPosition origin = WorldPosition.FromBlocks(24, 0, 8);
        using var pair = new PredictionPair(origin.Offset(new Vector3(6.5f, 0.05f, 0.5f)));
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        PredictionGame server = pair.Server.Game;
        pair.UntilServerSession();
        Grid grid = server.Platform(origin, Quaternion.Identity);
        pair.UntilPredicting();
        BodyHandle body = server.Physics.AddBody(DimensionId.Default, grid.Entity, new BodyDescription { Kind = BodyKind.Kinematic, Shape = server.Physics.CreateVoxels(grid, Vector3.Zero), Mass = 1 });
        server.Physics.SetVelocity(body, Vector3.Zero, new Vector3(0, 0.5f, 0));
        pair.Frames(60);
        long corrections = pair.Prediction.Corrections;

        pair.Client.Game.Input = new Walk { X = -1 };
        pair.Frames(10);
        pair.Client.Game.Input = new Walk { X = -1, Jump = true };
        pair.Frames(50);
        pair.Client.Game.Input = default;
        pair.Frames(60);

        output.WriteLine(pair.Prediction.ToString());
        Assert.Equal(grid.Entity, State(pair.Server).Support);
        Assert.Equal(corrections, pair.Prediction.Corrections);
    }

    [Fact]
    public void A_player_walks_on_a_turning_grid_without_a_correction()
    {
        // The client shows the grid in the past, and predicts its player ahead of the server: it reads the way to walk on the grid where the grid will be.
        WorldPosition origin = WorldPosition.FromBlocks(8, 4, 8);
        using var pair = new PredictionPair(origin.Offset(new Vector3(0.5f, 1.2f, -2f)));
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        PredictionGame server = pair.Server.Game;
        pair.UntilServerSession();
        Grid grid = server.Platform(origin, Quaternion.Identity);
        pair.UntilPredicting();
        BodyHandle body = server.Physics.AddBody(DimensionId.Default, grid.Entity, new BodyDescription { Kind = BodyKind.Kinematic, Shape = server.Physics.CreateVoxels(grid, Vector3.Zero), Mass = 1 });
        server.Physics.SetVelocity(body, Vector3.Zero, new Vector3(0, 0.5f, 0));
        pair.Frames(60);
        long corrections = pair.Prediction.Corrections;

        for (int turn = 0; turn < 4; turn++)
        {
            pair.Client.Game.Input = new Walk { Z = turn % 2 == 0 ? 1 : -1 };
            pair.Frames(30);
        }

        pair.Client.Game.Input = default;
        pair.Frames(60);

        output.WriteLine(pair.Prediction.ToString());
        Assert.Equal(grid.Entity, State(pair.Server).Support);
        Assert.Equal(corrections, pair.Prediction.Corrections);
        Assert.True(Vector3.Distance(Local(pair.Client), Local(pair.Server)) < MovementPrediction.PositionTolerance, "The client and the server do not agree on the place of the player on the grid.");
    }

    [Fact]
    public void A_turning_grid_pushes_a_player_beside_it_where_the_server_does()
    {
        // The corners of the grid sweep the player at its side: the client pushes it where the server does, from the grid at the tick it predicts.
        WorldPosition origin = WorldPosition.FromBlocks(24, 0, 8);
        WorldPosition spawn = origin.Offset(new Vector3(4.5f, 0.05f, 0));
        using var pair = new PredictionPair(spawn);
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        PredictionGame server = pair.Server.Game;
        pair.UntilServerSession();
        Grid grid = server.Platform(origin, Quaternion.Identity);
        pair.UntilPredicting();
        BodyHandle body = server.Physics.AddBody(DimensionId.Default, grid.Entity, new BodyDescription { Kind = BodyKind.Kinematic, Shape = server.Physics.CreateVoxels(grid, Vector3.Zero), Mass = 1 });
        server.Physics.SetVelocity(body, Vector3.Zero, new Vector3(0, 0.5f, 0));
        pair.Frames(60);
        long corrections = pair.Prediction.Corrections;
        WorldPosition before = pair.ClientPosition;

        pair.Frames(600);

        output.WriteLine($"Pushed {pair.ClientPosition.RelativeTo(before).Length()} blocks; {pair.Prediction}");
        Assert.True(pair.ClientPosition.RelativeTo(before).Length() > 0.5f, "The grid did not push the player.");
        Assert.True(State(pair.Server).Support.IsNull, "The player got onto the grid.");
        // 10 seconds swept by the corners: one correction, when a corner slides along the player; 167 with the grid as shown.
        Assert.True(pair.Prediction.Corrections - corrections <= 2, $"{pair.Prediction.Corrections - corrections} corrections.");
        server.Physics.SetVelocity(body, Vector3.Zero, Vector3.Zero);
        pair.Frames(60);
        AssertTogether(pair);
    }

    [Fact]
    public void A_player_passes_from_one_grid_to_another()
    {
        WorldPosition first = WorldPosition.FromBlocks(8, 4, 8);
        WorldPosition second = WorldPosition.FromBlocks(15, 4, 8);
        using var pair = new PredictionPair(first.Offset(new Vector3(0.5f, 1.2f, 0.5f)));
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        pair.UntilServerSession();
        Grid one = pair.Server.Game.Platform(first, Quaternion.Identity);
        Grid two = pair.Server.Game.Platform(second, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
        pair.UntilPredicting();
        Assert.Equal(one.Entity, State(pair.Server).Support);
        long corrections = pair.Prediction.Corrections;

        pair.Client.Game.Input = new Walk { X = 1 };
        pair.Frames(60);   // 4.3 blocks, onto the second grid from X = 12
        pair.Client.Game.Input = default;
        pair.Frames(30);

        Assert.Equal(two.Entity, State(pair.Server).Support);
        Assert.False(State(pair.Client).Support.IsNull);
        Assert.Equal(pair.Client.Game.World.GetParent(pair.Client.Game.Player!.Value), State(pair.Client).Support);
        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Fact]
    public void A_spectator_is_predicted_then_walks_again()
    {
        using PredictionPair pair = Ready();
        long corrections = pair.Prediction.Corrections;
        float ground = Height(pair.ClientPosition);

        // Without a character: the rules move the entity themselves, and the prediction replays them as they are.
        pair.Client.Game.Input = new Walk { Spectate = true };
        pair.Frames(10);
        pair.Client.Game.Input = new Walk { Spectate = true, Jump = true, Z = 0.5f };
        pair.Frames(30);
        Assert.False(pair.Client.Game.Physics.IsCharacter(DimensionId.Default, pair.Client.Game.Player!.Value));
        Assert.True(Height(pair.ClientPosition) - ground > 3, $"The spectator rose {Height(pair.ClientPosition) - ground} blocks.");
        pair.Client.Game.Input = new Walk { Spectate = true };
        pair.Frames(30);
        AssertTogether(pair);

        // A character again: it falls back to the ground.
        pair.Client.Game.Input = default;
        pair.RunUntil(() => State(pair.Client).IsGrounded && State(pair.Server).IsGrounded, "the landing");
        pair.Frames(30);

        Assert.True(pair.Client.Game.Physics.IsCharacter(DimensionId.Default, pair.Client.Game.Player!.Value));
        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Theory]
    [InlineData(1_000_000_008, 1_000_000_008)]
    [InlineData(-1_000_000_008, -1_000_000_008)]
    public void A_player_a_billion_blocks_away_is_predicted_as_at_the_origin(double x, double z)
    {
        using PredictionPair pair = Ready(WorldPosition.FromBlocks(x, 0, z));
        long corrections = pair.Prediction.Corrections;

        pair.Client.Game.Input = new Walk { X = 0.6f, Z = 0.8f };
        pair.Frames(120);
        pair.Client.Game.Input = default;
        pair.Frames(60);

        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);
        Assert.True(pair.ClientPosition.RelativeTo(WorldPosition.FromBlocks(x, 0, z)).Length() > 5);
    }

    [Fact]
    public void Rules_that_give_the_whole_velocity_walk_and_leap_without_a_correction()
    {
        using PredictionPair pair = Ready(leaps: true);
        long corrections = pair.Prediction.Corrections;
        WorldPosition start = pair.ClientPosition;

        float highest = 0;
        for (int i = 0; i < 240; i++)
        {
            pair.Client.Game.Input = new Walk { X = i < 120 ? 0.4f : -0.4f, Z = 0.8f, Jump = true };
            pair.Frame();
            highest = MathF.Max(highest, Height(pair.ClientPosition) - Height(start));
        }

        pair.Client.Game.Input = default;
        pair.Frames(90);

        output.WriteLine($"Leapt {highest} blocks; {pair.Prediction}");
        Assert.True(highest > 1, $"The client leapt {highest} blocks.");
        Assert.True(pair.ClientPosition.RelativeTo(start).Z > 5);
        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Fact]
    public void A_push_of_the_server_makes_one_correction()
    {
        using PredictionPair pair = Ready(leaps: true);
        long corrections = pair.Prediction.Corrections;
        WorldPosition start = pair.ServerPosition;

        pair.Server.Game.Push = new Vector3(-6, 7, 0);
        pair.RunUntil(() => pair.Prediction.Corrections > corrections, "the correction of the push");
        pair.Frames(120);

        output.WriteLine($"Pushed {pair.ServerPosition.RelativeTo(start)}; {pair.Prediction}");
        Assert.True(pair.ServerPosition.RelativeTo(start).X < -1, "The push did not move the player.");
        Assert.Equal(corrections + 1, pair.Prediction.Corrections);
        AssertTogether(pair);
    }

    [Fact]
    public void The_memory_of_the_rules_is_corrected_and_replayed()
    {
        using PredictionPair pair = Ready(leaps: true);
        long corrections = pair.Prediction.Corrections;

        // The server makes the player rest for 60 ticks: nothing else differs, and the client learns it from the memory alone.
        pair.Server.Game.Memory = (60 << 1) | 1;
        pair.RunUntil(() => pair.Prediction.Corrections > corrections, "the correction of the memory");
        pair.Client.Game.Input = new Walk { Jump = true };
        pair.Frames(30);
        Assert.True(State(pair.Client).IsGrounded, "The client leapt before the end of the rest.");

        float ground = Height(pair.ClientPosition);
        float highest = 0;
        for (int i = 0; i < 120; i++)
        {
            pair.Frame();
            highest = MathF.Max(highest, Height(pair.ClientPosition) - ground);
        }

        pair.Client.Game.Input = default;
        pair.Frames(90);

        Assert.True(highest > 1, $"The client leapt {highest} blocks after the rest.");
        Assert.Equal(corrections + 1, pair.Prediction.Corrections);
        Assert.Equal(Memory(pair.Server), Memory(pair.Client));
        AssertTogether(pair);
    }

    [Fact]
    public void A_whole_velocity_on_a_turning_grid_is_restored_as_the_step_left_it()
    {
        // The rules read the velocity along the axes the grid has at the tick replayed, not where the client shows it.
        WorldPosition origin = WorldPosition.FromBlocks(8, 4, 8);
        using var pair = new PredictionPair(origin.Offset(new Vector3(0.5f, 1.2f, 0.5f)), leaps: true);
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        PredictionGame server = pair.Server.Game;
        pair.UntilServerSession();
        Grid grid = server.Platform(origin, Quaternion.Identity);
        pair.UntilPredicting();
        BodyHandle body = server.Physics.AddBody(DimensionId.Default, grid.Entity, new BodyDescription { Kind = BodyKind.Kinematic, Shape = server.Physics.CreateVoxels(grid, Vector3.Zero), Mass = 1 });
        server.Physics.SetVelocity(body, new Vector3(0.2f, 0, 0), new Vector3(0, 0.5f, 0));
        pair.Frames(60);
        AssertStill(pair.Server);
        AssertStill(pair.Client);
        long corrections = pair.Prediction.Corrections;

        server.Push = new Vector3(6, 0, 0);
        pair.RunUntil(() => pair.Prediction.Corrections > corrections, "the correction of the push");
        pair.Frames(90);

        output.WriteLine(pair.Prediction.ToString());
        Assert.Equal(grid.Entity, State(pair.Server).Support);
        Assert.Equal(corrections + 1, pair.Prediction.Corrections);
        Assert.True(Vector3.Distance(Local(pair.Client), Local(pair.Server)) < MovementPrediction.PositionTolerance, "The client and the server do not agree on the place of the player on the grid.");
        AssertStill(pair.Server);
        AssertStill(pair.Client);

        static void AssertStill(PredictionEngine engine)
        {
            Vector3 velocity = State(engine).Velocity;
            Assert.True(new Vector2(velocity.X, velocity.Z).Length() < 1e-3f, $"The player at rest on the grid moves at {velocity} on the {engine.Side}.");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_prediction_allocates_nothing_each_tick_once_stable(bool leaps)
    {
        using PredictionPair pair = Ready(leaps: leaps);
        PredictionGame client = pair.Client.Game;
        EntityId player = pair.Server.Game.Player!.Value;
        int step = 0;
        void Step()
        {
            client.Input = new Walk { X = MathF.Sin(step * 0.05f), Z = MathF.Cos(step * 0.05f) };
            if (++step % 30 == 0)
            {
                // A small push of the server now and then: the client restores, replays and smooths.
                ref WorldTransform transform = ref pair.Server.Game.World.Write(player, pair.Server.Game.Worlds.WorldTransform);
                transform = transform with { Position = transform.Position.Offset(new Vector3(0, 0, 0.2f)) };
            }

            pair.Frame();
        }

        for (int i = 0; i < 240; i++)
        {
            Step();
        }

        // A collection or a lazy initialization of the runtime may land in a round: up to ten rounds.
        PredictionGame server = pair.Server.Game;
        long replayed = pair.Prediction.ReplayedTicks;
        string measured = string.Empty;
        for (int round = 0; round < 10; round++)
        {
            foreach (PredictionGame game in new[] { client, server })
            {
                game.Allocated = 0;
                game.ReceiptAllocated = 0;
                game.Measuring = true;
            }

            for (int i = 0; i < 60; i++)
            {
                Step();
            }

            client.Measuring = server.Measuring = false;
            measured = $"client {client.Allocated}, receipt {client.ReceiptAllocated}, server {server.Allocated}";
            if (client.Allocated == 0 && client.ReceiptAllocated == 0 && server.Allocated == 0)
            {
                break;
            }
        }

        Assert.True(pair.Prediction.ReplayedTicks > replayed, "Nothing was replayed while measuring.");
        Assert.True(client.Allocated == 0 && client.ReceiptAllocated == 0 && server.Allocated == 0, measured);
    }

    [Fact]
    public void A_client_without_rules_shows_its_player_where_the_snapshots_place_it()
    {
        // The rules run on the server alone: the client cannot move the player as the server does, and does not try.
        using var pair = new PredictionPair(clientRules: false);
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        pair.RunUntil(() => pair.Client.Game.Player is not null && pair.Server.Game.Player is not null, "the player on both sides");
        pair.Frames(30);

        pair.Client.Game.Input = new Walk { Z = 1 };
        pair.Frames(60);
        pair.Client.Game.Input = default;
        pair.RunUntil(() => pair.ClientPosition.RelativeTo(pair.ServerPosition).Length() < 1e-3f, "the snapshots placing the player");

        Assert.True(pair.ServerPosition.RelativeTo(WorldPosition.FromBlocks(8, 0, 8)).Z > 2, "The server did not move the player.");
        Assert.False(pair.Client.Game.Physics.IsCharacter(DimensionId.Default, pair.Client.Game.Player!.Value));
        Assert.Equal(default, pair.Prediction);
    }

    [Fact]
    public void A_malformed_state_is_dropped_and_counted()
    {
        using PredictionPair pair = Ready();
        var prediction = (CharacterPrediction)pair.Server.Physics.Prediction!;
        Assert.True(pair.Server.Game.Entities.TryGetNetworkId(DimensionId.Default, pair.Server.Game.Player!.Value, out NetworkEntityId id));
        long rejected = pair.Prediction.Rejected;
        long corrections = pair.Prediction.Corrections;

        byte[][] messages =
        [
            [],
            Message((ref BitWriter w) => w.WriteVarUInt64(1_000_000)),   // cut after the tick
            Message((ref BitWriter w) => Header(ref w, id, flags: 0x80)),     // a flag no version knows
            Message((ref BitWriter w) => Header(ref w, default, flags: 0)),   // no entity
            Message((ref BitWriter w) =>
            {
                Header(ref w, id, flags: 1);
                w.WriteByte(0);
                w.WriteVector3(new Vector3(float.NaN, 0, 0));   // a velocity that is not a number
                for (int i = 0; i < 7; i++)
                {
                    w.WriteSingle(1);
                }

                w.WriteUInt32(1);
                w.WriteUInt32(1);
                for (int i = 0; i < 4; i++)
                {
                    w.WriteSingle(1);
                }
            }),
            Message((ref BitWriter w) =>
            {
                Header(ref w, id, flags: 0);
                w.WriteUInt32(0xDEADBEEF);   // bytes after the end
            }),
        ];
        // The states travel on an unreliable channel: none may be lost, or the count below is never reached.
        pair.SetNetwork(OneWay, Jitter);
        foreach (byte[] message in messages)
        {
            prediction.SendRaw(message);
        }

        pair.Frame();   // the server sends its packets at the end of its frame
        pair.SetNetwork(OneWay, Jitter, loss: 0.05);
        pair.RunUntil(() => pair.Prediction.Rejected - rejected >= messages.Length, "the malformed states");
        pair.Client.Game.Input = new Walk { Z = 1 };
        pair.Frames(60);
        pair.Client.Game.Input = default;
        pair.Frames(30);

        Assert.Equal(messages.Length, pair.Prediction.Rejected - rejected);
        Assert.Equal(corrections, pair.Prediction.Corrections);
        AssertTogether(pair);

        void Header(ref BitWriter writer, NetworkEntityId entity, byte flags)
        {
            writer.WriteVarUInt64(1_000_000);
            writer.WriteVarUInt32((uint)entity.Index);
            writer.WriteBits(entity.Generation, 16);
            writer.WriteByte(flags);
            writer.WriteWorldPosition(pair.ServerPosition);
        }
    }

    private static byte[] Message(BitWriterAction write)
    {
        byte[] buffer = new byte[256];
        var writer = new BitWriter(buffer);
        write(ref writer);
        return buffer.AsSpan(0, writer.BytesWritten).ToArray();
    }

    private static PredictionPair Ready(WorldPosition? spawn = null, bool leaps = false)
    {
        var pair = new PredictionPair(spawn, leaps: leaps);
        try
        {
            pair.SetNetwork(OneWay, Jitter, loss: 0.05);
            pair.UntilPredicting();
            return pair;
        }
        catch
        {
            pair.Dispose();
            throw;
        }
    }

    private static void AssertTogether(PredictionPair pair)
    {
        Vector3 gap = pair.ClientPosition.RelativeTo(pair.ServerPosition);
        Assert.True(gap.Length() < MovementPrediction.PositionTolerance, $"The client stopped {gap} from the server.");
    }

    private static float Height(in WorldPosition position) => position.RelativeTo(WorldPosition.FromBlocks(0, 0, 0)).Y;

    /// <summary>Gets the state of the character of the player; none while it is not a character.</summary>
    private static CharacterState State(PredictionEngine engine) =>
        engine.Game.World.Has(engine.Game.Player!.Value, engine.Game.CharacterStateComponent.Untyped) ? engine.Game.World.Read(engine.Game.Player!.Value, engine.Game.CharacterStateComponent) : default;

    private static uint Memory(PredictionEngine engine) => engine.Game.World.Read(engine.Game.Player!.Value, engine.Game.IntentComponent).Memory;

    private static Vector3 Local(PredictionEngine engine) => engine.Game.World.Read(engine.Game.Player!.Value, engine.Game.Worlds.LocalTransform).Position;

    private static WorldPosition Drawn(PredictionPair pair) =>
        PredictedWalk.DrawnAt(pair.Client.Game.World, pair.Client.Game.Player!.Value, pair.Client.Game.Worlds, pair.Client.Game.CorrectionComponent);

    private static Vector3 Correction(PredictionPair pair)
    {
        EntityId player = pair.Client.Game.Player!.Value;
        return pair.Client.Game.World.Has(player, pair.Client.Game.CorrectionComponent.Untyped) ? pair.Client.Game.World.Read(player, pair.Client.Game.CorrectionComponent).Offset : Vector3.Zero;
    }

    private delegate void BitWriterAction(ref BitWriter writer);
}
