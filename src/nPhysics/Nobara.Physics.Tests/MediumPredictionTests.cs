// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Physics.Tests.Samples;
using Nobara.Physics.Tests.Support;
using Xunit.Abstractions;

namespace Nobara.Physics.Tests;

/// <summary>
/// The prediction of a player that goes through a pool: a server and a client
/// that know the same water, over a link with 100 ms of round trip, jitter
/// and loss; and a character stepped again from a state in the water.
/// </summary>
[Collection(nameof(PredictionTests))]
public sealed class MediumPredictionTests(ITestOutputHelper output)
{
    // The spawn of the player, from which the pools are placed: four blocks before the water, on the ground.
    private static readonly WorldPosition Spawn = WorldPosition.FromBlocks(8, 0, 6);

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 0, true)]
    [InlineData(1_000_000_000, 1_000_000_000, false)]
    [InlineData(-1_000_000_000, -1_000_000_000, true)]
    public void A_player_crosses_a_pool_without_a_correction(double x, double z, bool swims)
    {
        WorldPosition spawn = WorldPosition.FromBlocks(8 + x, 0, 6 + z);
        using PredictionPair pair = Ready(spawn, swims);
        Flood(pair.Server, spawn);
        Flood(pair.Client, spawn);
        long corrections = pair.Prediction.Corrections;

        float deepest = 0;
        float highest = 0;
        bool floated = false;
        pair.Client.Game.Input = new Walk { Z = 1 };
        for (int i = 0; i < 900 && pair.ServerPosition.RelativeTo(spawn).Z < 12; i++)
        {
            pair.Client.Game.Input = new Walk { Z = 1, Jump = swims && i % 60 < 40 };
            pair.Frame();
            CharacterState state = State(pair.Client);
            deepest = MathF.Max(deepest, state.Immersion);
            floated |= state.Immersion > 0 && !state.IsGrounded;
            highest = MathF.Max(highest, pair.ClientPosition.RelativeTo(spawn).Y);
        }

        pair.Client.Game.Input = default;
        pair.Frames(60);

        output.WriteLine($"Deepest {deepest}, highest {highest}, at {pair.ServerPosition.RelativeTo(spawn)}; {pair.Prediction}");
        Assert.True(pair.ServerPosition.RelativeTo(spawn).Z >= 12, "The player did not cross the pool.");
        Assert.True(deepest > (swims ? SwimRules.SwimDepth : 0.99f) && floated, $"The player was not lifted by the water: {deepest}.");
        Assert.True(highest > 0.5f, "The player did not leave the bottom.");
        Assert.Equal(corrections, pair.Prediction.Corrections);
        Assert.Equal((0f, false), (State(pair.Client).Immersion, State(pair.Client).IsHeadImmersed));
        AssertTogether(pair);
    }

    [Fact]
    public void A_medium_that_changes_on_the_server_first_is_corrected_then_agrees()
    {
        using PredictionPair pair = Ready(Spawn, swims: false);
        long corrections = pair.Prediction.Corrections;

        Flood(pair.Server, Spawn.Offset(new Vector3(0, 0, -6)));
        pair.RunUntil(() => pair.Prediction.Corrections > corrections, "the correction of the flood");
        Flood(pair.Client, Spawn.Offset(new Vector3(0, 0, -6)));
        pair.Frames(60);

        corrections = pair.Prediction.Corrections;
        pair.Frames(360);   // until the player no longer bobs
        Assert.Equal(corrections, pair.Prediction.Corrections);
        Assert.Equal(State(pair.Server).MediumDensity, State(pair.Client).MediumDensity);
        Assert.True(State(pair.Client).Immersion > 0.5f);
        AssertTogether(pair);
    }

    [Fact]
    public void A_character_stepped_again_from_a_state_in_the_water_does_the_same_to_the_bit()
    {
        using var harness = new PhysicsHarness();
        using Engine engine = harness.Start();
        PhysicsProbe probe = harness.Probe;
        var simulation = (PhysicsSimulation)probe.Physics;
        WorldPosition start = WorldPosition.FromBlocks(16, 12, 16);
        using MediumProviderHandle water = probe.Physics.AddMediumProvider(probe.Context, new Pool(start.Offset(new Vector3(-4, -20, -4)), new Vector3(8, 19, 8)) { Water = new MediumSample(1000, 2, new Vector3(0.7f, 0, 0.2f)) });
        EntityId entity = probe.CreateEntity(WorldTransform.At(start));
        probe.Physics.AddCharacter(DimensionId.Default, entity, CharacterBody.Default);
        harness.Tick(engine, 20);
        Assert.True(simulation.TryCaptureMotion(probe.World, entity, out CharacterMotion kept));
        CharacterState before = Read(probe, entity);
        Assert.InRange(before.Immersion, 0.01f, 1f);
        harness.Tick(engine, 40);
        Assert.True(simulation.TryCaptureMotion(probe.World, entity, out CharacterMotion first));
        CharacterState after = Read(probe, entity);

        Assert.True(simulation.RestoreMotion(DimensionId.Default, probe.World, entity, kept));
        Assert.Equal((before.Immersion, before.MediumDensity, before.IsHeadImmersed), (Read(probe, entity).Immersion, Read(probe, entity).MediumDensity, Read(probe, entity).IsHeadImmersed));
        for (int i = 0; i < 40; i++)
        {
            Assert.True(simulation.StepCharacter(probe.World, entity, (float)TimeSpan.FromSeconds(1.0 / 30).TotalSeconds));
        }

        Assert.True(simulation.TryCaptureMotion(probe.World, entity, out CharacterMotion second));
        Assert.Equal(first.Position, second.Position);
        Assert.Equal(first.Velocity, second.Velocity);
        Assert.Equal(after.Immersion, Read(probe, entity).Immersion);
    }

    [Fact]
    public void A_farmer_runs_out_of_air_with_its_head_under_water_and_breathes_again()
    {
        var tick = new TickTime(1, TimeSpan.FromSeconds(1));
        float air = FarmerBreath.After(new CharacterState { IsHeadImmersed = true }, FarmerBreath.Full, tick);
        Assert.Equal(FarmerBreath.Full - 1, air);
        Assert.Equal(0, FarmerBreath.After(new CharacterState { IsHeadImmersed = true, Immersion = 1 }, 0.5f, tick));
        Assert.Equal(FarmerBreath.Full, FarmerBreath.After(new CharacterState { Immersion = 0.8f }, air, tick));
    }

    /// <summary>Puts a pool four blocks past the spawn of the player: 16 blocks wide, 3 deep, 6 long, over the ground.</summary>
    private static void Flood(PredictionEngine engine, WorldPosition spawn) =>
        engine.Game.Physics.AddMediumProvider(engine.Game.Context, new Pool(spawn.Offset(new Vector3(-8, 0, 4)), new Vector3(16, 3, 6)));

    private static PredictionPair Ready(WorldPosition spawn, bool swims)
    {
        var pair = new PredictionPair(spawn, swims: swims);
        try
        {
            pair.SetNetwork(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(15), loss: 0.05);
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

    private static CharacterState State(PredictionEngine engine) => engine.Game.World.Read(engine.Game.Player!.Value, engine.Game.CharacterStateComponent);

    private static CharacterState Read(PhysicsProbe probe, EntityId entity)
    {
        Assert.True(probe.Entities.TryGetComponent(out ComponentType<CharacterState> component));
        return probe.World.Read(entity, component);
    }
}
