// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Audio;
using Nobara.Blocks;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Motion;
using Nobara.Physics;
using Nobara.Voxel.Sound.Tests.Support;
using Xunit.Abstractions;

namespace Nobara.Voxel.Sound.Tests;

/// <summary>
/// The sounds of steps, landings, and impacts, from the end of the steps of
/// nPhysics to the voices of the device, on a terrain of stone, wood, and
/// dust (see <see cref="Floor"/>).
/// </summary>
public sealed class PhysicsSoundTests(ITestOutputHelper output) : IDisposable
{
    private static readonly WorldPosition Origin = WorldPosition.FromBlocks(0, 0, 0);

    private readonly SoundHarness _harness = new() { WithPhysics = true };

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void ACharacterThatWalksPlaysTheStepSoundOfEachBlockAtItsFeetAtTheRhythmOfItsStride()
    {
        Start();
        EntityId character = _harness.AddCharacter(WorldPosition.FromBlocks(0.5, 0, 4.5));
        _harness.Frames(5);
        Assert.True(_harness.CharacterStateOf(character).IsGrounded);
        Assert.Equal(0, _harness.Plays);

        // 3 blocks per second: 0.1 block per tick, from stone onto wood at x = 8.
        _harness.Walk(character, new Vector3(3, 0, 0));
        var steps = new List<(float X, AudioBuffer Buffer)>();
        for (int frame = 0; frame < 140; frame++)
        {
            foreach (TestVoice voice in _harness.Started(() => { }))
            {
                Vector3 feet = _harness.Feet(character).RelativeTo(Origin);
                AssertNear(feet, voice.Parameters.Position);
                Assert.Equal(0f, feet.Y, 3);
                steps.Add((feet.X, voice.Buffer));
            }
        }

        output.WriteLine("Steps at x = " + string.Join(", ", steps.Select(s => s.X.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))));
        Assert.True(steps.Count >= 8, $"{steps.Count} steps");

        // The first sound after half a stride, then one at each stride.
        Assert.InRange(steps[0].X - 0.5f, (PhysicsSounds.StepDistance / 2) - 0.01f, (PhysicsSounds.StepDistance / 2) + 0.11f);
        for (int i = 1; i < steps.Count; i++)
        {
            Assert.InRange(steps[i].X - steps[i - 1].X, PhysicsSounds.StepDistance - 0.11f, PhysicsSounds.StepDistance + 0.11f);
        }

        // Each block has its sound; the feet straddle the two only near x = 8.
        AudioBuffer[] stone = [.. steps.Where(s => s.X < Floor.WoodX - 0.5f).Select(s => s.Buffer).Distinct()];
        AudioBuffer[] wood = [.. steps.Where(s => s.X > Floor.WoodX + 0.5f).Select(s => s.Buffer).Distinct()];
        Assert.NotEqual(Assert.Single(stone), Assert.Single(wood));
    }

    [Fact]
    public void AStepOnAGridThatIsNotTheTerrainFollowsTheGrid()
    {
        Start();
        uint wood = _harness.State("wood");
        Grid platform = _harness.CreateGrid(WorldPosition.FromBlocks(4, 6, 40), wood, [.. from x in Enumerable.Range(-3, 7) from z in Enumerable.Range(-3, 7) select new BlockCoordinate(x, 0, z)]);
        _harness.Probe.Motion.Add(platform, GridMotionMode.Kinematic);
        EntityId character = _harness.AddCharacter(platform.Transform.TransformPoint(new Vector3(-2.5f, 1, 0.5f)));
        _harness.Frames(10);
        Assert.True(_harness.CharacterStateOf(character).IsGrounded);
        Assert.Equal(0, _harness.Plays);

        _harness.Walk(character, new Vector3(3, 0, 0));
        TestVoice? step = null;
        for (int frame = 0; frame < 30 && step is null; frame++)
        {
            step = _harness.Started(() => { }).SingleOrDefault();
        }

        Assert.NotNull(step);
        Vector3 at = step.Parameters.Position;
        AssertNear(_harness.Feet(character).RelativeTo(Origin), at);

        // The grid moves while the sound plays: the sound goes with it, where a sound of the terrain stays.
        _harness.Walk(character, Vector3.Zero);
        WorldPosition before = platform.Transform.Position;
        _harness.Probe.Motion.SetVelocity(platform, new Vector3(0, 0, 6), Vector3.Zero);
        _harness.Frames(3);
        _harness.Probe.Motion.SetVelocity(platform, Vector3.Zero, Vector3.Zero);
        _harness.Frames(2);
        Vector3 moved = platform.Transform.Position.RelativeTo(before);

        Assert.True(step.Playing);
        Assert.True(moved.Z > 0.3f, $"The grid moved by {moved}.");
        AssertNear(at + moved, step.Parameters.Position);
    }

    [Fact]
    public void ALandingAboveTheFallSpeedPlaysTheFallSoundOfTheBlockLouderWithTheSpeed()
    {
        Start();
        var log = new StepLog();
        _harness.Probe.Physics.SubscribeStepEnd(_harness.Probe.Context, log);

        // A drop of 6 blocks lands above the speed of the full volume; one of 2 blocks, between the two speeds.
        (Heard hard, CharacterLanding hardLanding) = Drop(log, 2.5, 6, 20.5);
        (Heard stone, CharacterLanding stoneLanding) = Drop(log, 5.5, 2, 30.5);
        (Heard wood, CharacterLanding woodLanding) = Drop(log, 10.5, 2, 30.5);

        float volume = PhysicsSounds.VolumeAt(stoneLanding.Speed, PhysicsSounds.FallSpeed, PhysicsSounds.LoudFallSpeed, PhysicsSounds.QuietFallVolume);
        output.WriteLine($"Landings at {hardLanding.Speed:0.00} and {stoneLanding.Speed:0.00} blocks per second: gains {hard.Gain:0.000} and {stone.Gain:0.000}, volume {volume:0.000}.");
        Assert.True(hardLanding.Speed >= PhysicsSounds.LoudFallSpeed, $"speed {hardLanding.Speed}");
        Assert.InRange(stoneLanding.Speed, PhysicsSounds.FallSpeed, PhysicsSounds.LoudFallSpeed);
        Assert.Equal(volume, stone.Gain / hard.Gain, 3);
        Assert.InRange(volume, PhysicsSounds.QuietFallVolume + 0.01f, 0.99f);
        Assert.Equal(_harness.State("stone"), stoneLanding.Ground.State);
        Assert.Equal(_harness.State("wood"), woodLanding.Ground.State);
        Assert.Equal(hard.Buffer, stone.Buffer);
        Assert.NotEqual(stone.Buffer, wood.Buffer);
    }

    [Fact]
    public void ALandingBelowTheFallSpeedIsSilent()
    {
        Start();
        var log = new StepLog();
        _harness.Probe.Physics.SubscribeStepEnd(_harness.Probe.Context, log);

        EntityId character = _harness.AddCharacter(WorldPosition.FromBlocks(2.5, 0.3, 20.5));
        _harness.Frames(30);

        CharacterLanding landing = Assert.Single(log.Landings);
        Assert.Equal(character, landing.Entity);
        output.WriteLine($"Landing at {landing.Speed:0.00} blocks per second.");
        Assert.InRange(landing.Speed, CharacterController.LandingSpeed, PhysicsSounds.FallSpeed);
        Assert.Equal(0, _harness.Plays);
    }

    [Theory]
    [InlineData(4f, 0.5f)]
    [InlineData(7f, 0.75f)]
    [InlineData(10f, 1f)]
    [InlineData(25f, 1f)]
    [InlineData(1f, 0.5f)]
    public void TheVolumeOfALandingRisesFromHalfAtTheFallSpeedToFullAtTheLoudSpeed(float speed, float volume) =>
        Assert.Equal(volume, PhysicsSounds.VolumeAt(speed, PhysicsSounds.FallSpeed, PhysicsSounds.LoudFallSpeed, PhysicsSounds.QuietFallVolume), 5);

    [Theory]
    [InlineData(2f, 0.3f)]
    [InlineData(6f, 0.65f)]
    [InlineData(10f, 1f)]
    [InlineData(40f, 1f)]
    public void TheVolumeOfAnImpactRisesFromAThirdAtTheImpactSpeedToFullAtTheLoudSpeed(float speed, float volume) =>
        Assert.Equal(volume, PhysicsSounds.VolumeAt(speed, PhysicsSounds.ImpactSpeed, PhysicsSounds.LoudImpactSpeed, PhysicsSounds.QuietImpactVolume), 5);

    [Fact]
    public void AGridThatFallsOnTheTerrainPlaysTheImpactSoundOfTheBlockItHitOncePerZone()
    {
        Start();
        uint stone = _harness.State("stone");
        uint wood = _harness.State("wood");
        var log = new StepLog();
        _harness.Probe.Physics.SubscribeStepEnd(_harness.Probe.Context, log);

        // Two grids that hit the stone of one zone of 4 blocks, whatever they are made of; two that hit wood, in two zones.
        Grid[] grids =
        [
            _harness.CreateGrid(WorldPosition.FromBlocks(0.25, 3, 24.25), wood, new BlockCoordinate(0, 0, 0)),
            _harness.CreateGrid(WorldPosition.FromBlocks(2.25, 3, 24.25), stone, new BlockCoordinate(0, 0, 0)),
            _harness.CreateGrid(WorldPosition.FromBlocks(10.25, 3, 24.25), wood, new BlockCoordinate(0, 0, 0)),
            _harness.CreateGrid(WorldPosition.FromBlocks(10.25, 3, 40.25), stone, new BlockCoordinate(0, 0, 0)),
        ];
        foreach (Grid grid in grids)
        {
            _harness.Probe.Motion.Add(grid);
        }

        // A voice forgets its buffer when its sound ends: read it at once.
        var heard = new List<(Vector3 Position, AudioBuffer Buffer)>();
        for (int frame = 0; frame < 60; frame++)
        {
            heard.AddRange(_harness.Started(() => { }).Select(v => (v.Parameters.Position, v.Buffer)));
        }

        ContactEvent[] impacts = [.. log.Impacts.Where(i => i.Grid == _harness.Terrain && i.Speed >= PhysicsSounds.ImpactSpeed)];
        output.WriteLine("Impacts at " + string.Join(", ", impacts.Select(i => $"{i.Block} {i.Speed:0.00}")));
        output.WriteLine("Sounds at " + string.Join(", ", heard.Select(h => h.Position)));
        Assert.True(impacts.Length >= 4, $"{impacts.Length} impacts");
        Assert.Equal(3, heard.Count);
        (Vector3 position, AudioBuffer onStone) = Assert.Single(heard, h => h.Position.X < Floor.WoodX);
        Assert.InRange(position.X, 0, 4);
        Assert.InRange(position.Z, 24, 28);
        AudioBuffer[] onWood = [.. heard.Where(h => h.Position.X >= Floor.WoodX).Select(h => h.Buffer)];
        Assert.Equal(2, onWood.Length);
        Assert.Equal(onWood[0], onWood[1]);
        Assert.NotEqual(onStone, onWood[0]);
    }

    [Fact]
    public void ABlockWithoutSoundsStaysSilentUnderStepsLandingsAndImpacts()
    {
        Start();
        var log = new StepLog();
        _harness.Probe.Physics.SubscribeStepEnd(_harness.Probe.Context, log);
        uint dust = _harness.State("dust");

        EntityId walker = _harness.AddCharacter(WorldPosition.FromBlocks(Floor.DustX + 0.5, 0, 4.5));
        _harness.AddCharacter(WorldPosition.FromBlocks(Floor.DustX + 2.5, 3, 20.5));
        Grid grid = _harness.CreateGrid(WorldPosition.FromBlocks(Floor.DustX + 3.25, 3, 30.25), _harness.State("stone"), new BlockCoordinate(0, 0, 0));
        _harness.Probe.Motion.Add(grid);
        _harness.Frames(5);
        _harness.Walk(walker, new Vector3(3, 0, 0));
        _harness.Frames(60);

        Assert.Contains(log.Steps, s => s.Ground.State == dust);
        Assert.Contains(log.Landings, l => l.Ground.State == dust && l.Speed >= PhysicsSounds.FallSpeed);
        Assert.Contains(log.Impacts, i => i.State == dust && i.Speed >= PhysicsSounds.ImpactSpeed);
        Assert.Equal(0, _harness.Plays);
    }

    [Fact]
    public void ADistributionWithoutPhysicsStartsAndKeepsThePlaceAndBreakSounds()
    {
        var harness = new SoundHarness();
        try
        {
            harness.Start();
            Assert.False(harness.Probe.Context.IsModuleActive(PhysicsSounds.PhysicsModuleId));

            // Stone declares sounds of steps, landings, and impacts too, which no one asks for here.
            Assert.Single(harness.Started(() => harness.Place(harness.Probe.Plain, (new BlockCoordinate(3, 0, 0), harness.State("stone")))));
            harness.Frames(10);
            Assert.Single(harness.Started(() => harness.Break(harness.Probe.Plain, new BlockCoordinate(3, 0, 0))));

            Assert.DoesNotContain(harness.Log.Entries, e => e.Level >= LogLevel.Warning);
        }
        finally
        {
            harness.Dispose();
        }
    }

    [Fact]
    public void ACharacterThatKeepsWalkingAllocatesNothingWithItsSounds()
    {
        Start();
        EntityId character = _harness.AddCharacter(WorldPosition.FromBlocks(2.5, 0, 4.5));
        _harness.Frames(5);
        for (int frame = 0; frame < 120; frame++)
        {
            Shuttle(character, frame);
            _harness.Frames(1);
        }

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        int plays = 0;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            int before = _harness.Plays;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 120 + (60 * round); frame < 180 + (60 * round); frame++)
            {
                Shuttle(character, frame);
                _harness.Frames(1);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
            plays = _harness.Plays - before;
        }

        Assert.Equal(0, allocated);
        Assert.InRange(plays, 3, 5);   // 6 blocks walked, a sound every 1.5 block
    }

    private void Start()
    {
        _harness.Start();
        _harness.ActivateTerrain(WorldPosition.FromBlocks(8, 0, 24), new ChunkArea(2, 1));
        Assert.True(_harness.Probe.Context.IsModuleActive(PhysicsSounds.PhysicsModuleId));
    }

    // Back and forth on the stone, three blocks each way.
    private void Shuttle(EntityId character, int frame) =>
        _harness.Walk(character, new Vector3((frame / 30) % 2 == 0 ? 3 : -3, 0, 0));

    // Drops a character from a height, the listener under it, and gives what the sound of its landing played.
    private (Heard Sound, CharacterLanding Landing) Drop(StepLog log, double x, double height, double z)
    {
        _harness.Probe.Listener!.Teleport(WorldPosition.FromBlocks(x, 0, z), Quaternion.Identity);
        _harness.Frames(1);
        log.Landings.Clear();
        EntityId character = _harness.AddCharacter(WorldPosition.FromBlocks(x, height, z));
        for (int frame = 0; frame < 60; frame++)
        {
            if (_harness.Started(() => { }).SingleOrDefault() is { } voice)
            {
                CharacterLanding landing = Assert.Single(log.Landings);
                Assert.Equal(character, landing.Entity);
                Assert.True(voice.Parameters.Position.Length() < 0.05f, $"The sound is at {voice.Parameters.Position} from the listener.");
                return (new Heard(voice.Parameters.Gain, voice.Buffer), landing);
            }
        }

        Assert.Fail("No fall sound.");
        return default;
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 0.05f, $"Expected {expected}, got {actual}.");

    /// <summary>What a voice played when it started: it forgets it when its sound ends, and its slot serves another sound.</summary>
    private readonly record struct Heard(float Gain, AudioBuffer Buffer);

    /// <summary>Keeps what the steps of nPhysics publish.</summary>
    private sealed class StepLog : IPhysicsStepObserver
    {
        public List<CharacterStep> Steps { get; } = [];

        public List<CharacterLanding> Landings { get; } = [];

        public List<ContactEvent> Impacts { get; } = [];

        public void OnStepEnd(in PhysicsStepEnd step)
        {
            foreach (CharacterStep s in step.CharacterSteps)
            {
                Steps.Add(s);
            }

            foreach (CharacterLanding landing in step.CharacterLandings)
            {
                Landings.Add(landing);
            }

            foreach (ContactEvent impact in step.Impacts)
            {
                Impacts.Add(impact);
            }
        }
    }
}
