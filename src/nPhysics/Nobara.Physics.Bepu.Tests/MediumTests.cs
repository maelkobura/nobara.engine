// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Physics.Bepu.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Physics.Bepu.Tests;

/// <summary>Dynamic bodies and characters in a medium: they float, sink, and drift; bodies fall asleep, and wake when the medium changes.</summary>
[Collection(Serial.Name)]
public sealed class MediumTests
{
    private const double Surface = 16;

    [Theory]
    [InlineData(200)]
    [InlineData(600)]
    [InlineData(850)]
    public void ARaftFloatsAtTheHeightOfItsDensityAndFallsAsleep(float density)
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface));
        BodyHandle raft = scene.Add(WorldPosition.FromBlocks(16, 17, 16), scene.Physics.CreateBox(new Vector3(2, 0.5f, 3)), mass: density * 3);

        scene.Tick(450);

        // Its bottom is under the surface by the share of its height that its density is of the one of the water.
        double drawn = Surface - (scene.Height(raft) - 0.25);
        Assert.Equal(0.5 * density / 1000, drawn, 0.05 * 0.5);
        Assert.True(scene.State(raft).IsAsleep, $"It moves at {scene.State(raft).LinearVelocity}.");
        Assert.True(Tilt(scene, raft) < 0.02f, "The raft is not level.");
    }

    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    [InlineData(800)]
    public void ABallFloatsAsDeepAsItsCap(float density)
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface));
        BodyHandle ball = scene.Add(WorldPosition.FromBlocks(16, 17, 16), scene.Physics.CreateSphere(0.5f), mass: density * MathF.PI / 6);

        scene.Tick(450);

        double drawn = Surface - (scene.Height(ball) - 0.5);
        Assert.Equal(density / 1000, drawn * drawn * (3 - (2 * drawn)), 0.05);
        Assert.True(scene.State(ball).IsAsleep);
    }

    [Fact]
    public void ABodyOfTheDensityOfTheMediumStaysAndADenserOneSinksAtALimitedSpeed()
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface));
        PhysicsShape crate = scene.Physics.CreateBox(Vector3.One);
        BodyHandle same = scene.Add(WorldPosition.FromBlocks(10, 12, 16), crate, mass: 1000);
        BodyHandle stone = scene.Add(WorldPosition.FromBlocks(20, 12, 16), crate, mass: 2500);
        scene.Ground();

        scene.Tick(60);
        Assert.Equal(12, scene.Height(same), 1e-3);

        // It nears the weight left over the drag, 9.81 × (1 - 0.4) / (2 × 0.4) = 7.36, at the rate of the drag, 0.8 per second; a free fall would be at 19.6.
        Assert.Equal(-7.36f * (1 - MathF.Exp(-0.8f * 2)), scene.State(stone).LinearVelocity.Y, 0.05f);
        scene.Tick(180);
        Assert.Equal(1.5, scene.Height(stone), 0.02);   // on the ground
        Assert.True(scene.State(stone).IsAsleep);
        Assert.Equal(12, scene.Height(same), 1e-3);
        Assert.True(scene.State(same).IsAsleep);
    }

    [Fact]
    public void ACurrentCarriesAFloatingBodyAtItsSpeed()
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface) { Water = new MediumSample(1000, 2, new Vector3(1.5f, 0, 0)) });
        BodyHandle crate = scene.Add(WorldPosition.FromBlocks(4, 16, 16), scene.Physics.CreateBox(new Vector3(1, 0.5f, 1)), mass: 250);
        BodyHandle spun = scene.Add(WorldPosition.FromBlocks(4, 10, 16), scene.Physics.CreateBox(Vector3.One), mass: 1000);
        scene.Tick();
        scene.Physics.SetVelocity(spun, Vector3.Zero, new Vector3(0, 3, 0));

        scene.Tick(150);

        Assert.Equal(1.5f, scene.State(crate).LinearVelocity.X, 0.02f);
        Assert.False(scene.State(crate).IsAsleep);
        Assert.True(scene.State(spun).AngularVelocity.Length() < 0.01f, "The drag did not stop the spin.");
    }

    [Fact]
    public void AFloatingBodyTurnsLevelAgain()
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface));
        BodyHandle plank = scene.Add(WorldPosition.FromBlocks(16, 16, 16), scene.Physics.CreateBox(new Vector3(4, 0.3f, 1)), mass: 600, rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.2f));

        scene.Tick(300);

        Assert.True(Tilt(scene, plank) < 0.03f, $"The plank is tilted by {Tilt(scene, plank)}.");
        Assert.Equal(Surface, scene.Height(plank), 0.05);
    }

    [Theory]
    [InlineData(16.6)]
    [InlineData(15.0)]
    public void AChangeOfTheSurfaceWakesASleepingBody(double surface)
    {
        using var scene = new BepuScene();
        var basin = new Basin(Surface);
        Fill(scene, basin);
        BodyHandle crate = Floating(scene);

        basin.Surface = surface;
        scene.Tick(10);
        Assert.False(scene.State(crate).IsAsleep);
        scene.Tick(300);

        Assert.Equal(surface, scene.Height(crate), 0.05);
        Assert.True(scene.State(crate).IsAsleep);
    }

    [Fact]
    public void AMediumThatComesOrGoesWakesASleepingBody()
    {
        using var scene = new BepuScene();
        MediumProviderHandle water = Fill(scene, new Basin(Surface));
        BodyHandle crate = Floating(scene);
        scene.Ground();

        water.Dispose();
        scene.Tick(5);
        Assert.False(scene.State(crate).IsAsleep);
        scene.Tick(120);
        Assert.Equal(1.25, scene.Height(crate), 0.02);
        Assert.True(scene.State(crate).IsAsleep);

        Fill(scene, new Basin(Surface));
        scene.Tick(300);
        Assert.Equal(Surface, scene.Height(crate), 0.05);
    }

    [Fact]
    public void ABodyHeldWhileTheMediumGoesFallsOnceItIsDynamicAgain()
    {
        using var scene = new BepuScene();
        MediumProviderHandle water = Fill(scene, new Basin(Surface));
        BodyHandle crate = Floating(scene);

        scene.Physics.SetKind(crate, BodyKind.Kinematic);
        scene.Tick(2);
        water.Dispose();
        scene.Tick(2);
        scene.Physics.SetKind(crate, BodyKind.Dynamic);
        scene.Tick(30);

        Assert.True(scene.Height(crate) < Surface - 4, $"The crate is at {scene.Height(crate)}.");
    }

    [Fact]
    public void ASurfaceThatDropsAsABodyFallsAsleepWakesIt()
    {
        using var scene = new BepuScene();
        var basin = new Basin(Surface);
        Fill(scene, basin);
        BodyHandle crate = scene.Add(WorldPosition.FromBlocks(16, Surface, 16), scene.Physics.CreateBox(new Vector3(1, 0.5f, 1)), mass: 250);
        for (int i = 0; i < 200 && !scene.State(crate).IsAsleep; i++)
        {
            scene.Tick();
        }

        Assert.True(scene.State(crate).IsAsleep);
        basin.Surface = -100;   // before the first step that finds it asleep
        scene.Tick(40);

        Assert.True(scene.Height(crate) < Surface - 4, $"The crate is at {scene.Height(crate)}.");
    }

    [Fact]
    public void ARaftAcrossTheBorderOfTwoRegionsCarriesACrateOfTheOther()
    {
        using var scene = new BepuScene(harness => harness.ActiveArea = null);
        scene.Probe.Activate(WorldPosition.FromBlocks(16, 16, 16), new ChunkArea(1, 1));
        scene.Probe.Activate(WorldPosition.FromBlocks(112, 16, 16), new ChunkArea(1, 1));   // the border is at x = 64
        Fill(scene, new Basin(Surface));
        BodyHandle raft = scene.Add(WorldPosition.FromBlocks(63, 16, 16), scene.Physics.CreateBox(new Vector3(8, 0.5f, 8)), mass: 32 * 400);
        BodyHandle crate = scene.Add(WorldPosition.FromBlocks(65, 17, 16), scene.Physics.CreateBox(Vector3.One), mass: 100);

        scene.Tick(300);

        Assert.Equal(2, scene.Physics.Worlds.Count);
        Assert.True(scene.Physics.Statistics.Ghosts > 0);
        Assert.Equal(16.05, scene.Height(raft), 0.1);   // two fifths of its height in the water, a little deeper under the crate
        Assert.Equal(scene.Height(raft) + 0.75, scene.Height(crate), 0.1);
    }

    [Fact]
    public void ACharacterOnAGridReadsItsImmersionThere()
    {
        using var scene = new CharacterScene(new ChunkArea(1, 1));
        Grid grid = scene.Platform(scene.Voxels.At(16, 4, 16), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 6));
        scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, new Basin(5.9) { Water = new MediumSample(1000, 2, new Vector3(0, 0, 1.2f)) });
        EntityId character = scene.AddCharacter(grid.Transform.TransformPoint(new Vector3(0.5f, 1.2f, 0.5f)));
        scene.Voxels.Tick(20);

        CharacterState state = scene.State(character);
        Assert.Equal(grid.Entity, state.Support);
        Assert.Equal(0.5f, state.Immersion, 0.01f);   // 0.9 block over the platform, at y = 5
        Assert.False(state.IsHeadImmersed);

        // The rate of the drag is 2 × 50 / 80 = 1.25 per second, against a grip of 5: a fifth of the current, along the axes of the world.
        Assert.Equal(0f, scene.Velocity(character).X, 0.01f);
        Assert.Equal(0.24f, scene.Velocity(character).Z, 0.01f);
    }

    [Fact]
    public void AFrozenCharacterReadsTheMediumThatChanges()
    {
        using var scene = new CharacterScene(new ChunkArea(1, 0));   // the chunks under y = 0 are not loaded: the character is frozen
        var basin = new Basin(6);
        scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, basin);
        EntityId character = scene.AddCharacter(scene.Voxels.At(16.5, 0, 16.5));
        scene.Voxels.Tick(2);
        Assert.Equal((true, 1f), (scene.State(character).IsFrozen, scene.State(character).Immersion));

        basin.Surface = -10;
        scene.Voxels.Tick();
        Assert.Equal((true, 0f), (scene.State(character).IsFrozen, scene.State(character).Immersion));
    }

    [Fact]
    public void ASleepingBodyAsksForItsMediumNowAndThenOnly()
    {
        using var scene = new BepuScene();
        var basin = new Basin(Surface);
        Fill(scene, basin);
        Floating(scene);

        long before = basin.Asked;
        scene.Tick(80);

        Assert.InRange(basin.Asked - before, 1, 10 * 4 * 9);   // ten times, four columns of nine points
    }

    [Theory]
    [InlineData(1_000_000_016, 1_000_000_016)]
    [InlineData(-1_000_000_016, -1_000_000_016)]
    public void ABodyFloatsABillionBlocksAway(double x, double z)
    {
        WorldPosition place = WorldPosition.FromBlocks(x, 16.5, z);
        using var scene = new BepuScene(harness => harness.ActiveCenter = place);
        Fill(scene, new Basin(Surface) { Water = new MediumSample(1000, 2, new Vector3(0.5f, 0, 0)) });
        BodyHandle crate = scene.Add(place, scene.Physics.CreateBox(new Vector3(1, 0.5f, 1)), mass: 250);

        scene.Tick(150);

        Assert.Equal(Surface, scene.Height(crate), 0.025);
        Assert.InRange(scene.State(crate).Transform.Position.RelativeTo(place).X, 1.5f, 2.6f);
    }

    [Fact]
    public void EveryShapeFloats()
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface));
        IPhysicsSystem physics = scene.Physics;
        PhysicsShape cube = physics.CreateBox(Vector3.One);
        (PhysicsShape Shape, float Volume)[] shapes =
        [
            (physics.CreateCylinder(1, 0.5f), MathF.PI / 2),
            (physics.CreateCapsule(0.3f, 1), MathF.PI * 0.09f * 1.4f),
            (physics.CreateConvexHull([new(-1, -0.3f, -1), new(1, -0.3f, -1), new(-1, -0.3f, 1), new(1, -0.3f, 1), new(-1, 0.3f, -1), new(1, 0.3f, -1), new(-1, 0.3f, 1), new(1, 0.3f, 1)]), 2.4f),
            (physics.CreateCompound([new CompoundChild(cube, new Vector3(-1, 0, 0), Quaternion.Identity), new CompoundChild(cube, new Vector3(1, 0, 0), Quaternion.Identity)]), 2),
        ];
        var bodies = new BodyHandle[shapes.Length];
        for (int i = 0; i < shapes.Length; i++)
        {
            bodies[i] = scene.Add(WorldPosition.FromBlocks(4 + (i * 6), 16.5, 16), shapes[i].Shape, mass: shapes[i].Volume * 500);
        }

        scene.Tick(450);

        foreach (BodyHandle body in bodies)
        {
            Assert.Equal(Surface, scene.Height(body), 0.05);   // half the density of the water: their center is at the surface
            Assert.True(scene.State(body).IsAsleep);
        }
    }

    [Fact]
    public void ALightThinBodyInAThickMediumStaysStable()
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface) { Water = new MediumSample(3100, 20, Vector3.Zero) });
        BodyHandle leaf = scene.Add(WorldPosition.FromBlocks(16, 14, 16), scene.Physics.CreateBox(new Vector3(0.5f, 0.1f, 0.5f)), mass: 2.5f);

        for (int i = 0; i < 300; i++)
        {
            scene.Tick();
            Assert.InRange(scene.Height(leaf), 13.9, 16.3);
        }

        Assert.Equal(Surface + 0.05, scene.Height(leaf), 0.02);
    }

    [Fact]
    public void ATickAllocatesNothingWithBodiesInTheMedium()
    {
        using var scene = new BepuScene();
        Fill(scene, new Basin(Surface) { Water = new MediumSample(1000, 2, new Vector3(0.01f, 0, 0)) });
        PhysicsShape crate = scene.Physics.CreateBox(Vector3.One);
        for (int i = 0; i < 40; i++)
        {
            scene.Add(WorldPosition.FromBlocks(2 + (i % 8 * 3), 12 + (i / 8), 2 + (i / 8 * 3)), crate, mass: 300 + (i * 30));
        }

        scene.Tick(30);
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            scene.Tick(10);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void ACharacterThatFallsInSlowsDownAndFloatsWithItsHeadOut()
    {
        using var scene = new CharacterScene(new ChunkArea(1, 1));
        scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, new Basin(6));
        EntityId character = scene.AddCharacter(scene.Voxels.At(16.5, 9, 16.5));
        Assert.Equal((0f, 0f, false), Immersion(scene, character));

        bool under = false;
        float fastest = 0;
        for (int i = 0; i < 300; i++)
        {
            scene.Voxels.Tick();
            under |= scene.State(character).IsHeadImmersed;
            fastest = MathF.Min(fastest, scene.Velocity(character).Y);
        }

        // It displaces its 80 kilograms at 0.8 of its height; its head is at 0.9.
        Assert.True(under, "The character did not dive.");
        Assert.InRange(fastest, -8.5f, -7f);   // a fall of 3 blocks, then the water
        CharacterState state = scene.State(character);
        Assert.Equal(0.8f, state.Immersion, 0.02f);
        Assert.Equal(6 - (0.8f * 1.8f), scene.Offset(character).Y, 0.04f);
        Assert.Equal((1000f, false, false), (state.MediumDensity, state.IsHeadImmersed, state.IsGrounded));
    }

    [Fact]
    public void AHeavyCharacterWalksOnTheBottomSlowerThanInTheAir()
    {
        using var scene = new CharacterScene(new ChunkArea(1, 1));
        var basin = new Basin(6);
        scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, basin);
        CharacterBody diver = CharacterBody.Default;
        diver.Mass = 200;
        EntityId character = scene.Voxels.Probe.CreateEntity(WorldTransform.At(scene.Voxels.At(12.5, 0, 16.5)));
        scene.Physics.AddCharacter(DimensionId.Default, character, diver);
        scene.Voxels.Tick(2);
        Assert.True(scene.State(character).IsGrounded);
        Assert.True(scene.State(character).IsHeadImmersed);

        // The rate of the drag is 2 × 100 / 200 = 1 per second, against a grip of 5: a sixth of the way to the current.
        scene.Walk(character, new Vector3(3, 0, 0));
        scene.Voxels.Tick(5);
        Assert.Equal(2.5f, scene.Velocity(character).X, 0.01f);
        basin.Water = new MediumSample(1000, 2, new Vector3(0, 0, 1.2f));
        scene.Walk(character, Vector3.Zero);
        scene.Voxels.Tick(5);
        Assert.Equal(0.2f, scene.Velocity(character).Z, 0.01f);

        scene.Walk(character, Vector3.Zero, jumpSpeed: 5);
        scene.Voxels.Tick(2);
        Assert.False(scene.State(character).IsGrounded);
        Assert.InRange(scene.Velocity(character).Y, 4f, 4.7f);
    }

    [Fact]
    public void ACharacterInACurrentDriftsAndSteersTowardWhereItWantsToGo()
    {
        using var scene = new CharacterScene(new ChunkArea(1, 1));
        scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, new Basin(6) { Water = new MediumSample(1000, 2, new Vector3(1, 0, 0)) });
        EntityId character = scene.AddCharacter(scene.Voxels.At(12.5, 4.5, 16.5));
        scene.Voxels.Tick(90);
        Assert.Equal(1f, scene.Velocity(character).X, 0.05f);

        // It steers at 2 blocks per square second against a drag of 2 per second at rest: about 1 block per second across.
        scene.Walk(character, new Vector3(1, 0, 3));
        scene.Voxels.Tick(60);
        Assert.InRange(scene.Velocity(character).Z, 0.7f, 1.2f);
    }

    [Fact]
    public void AWholeVelocityFeelsNoMediumAndReadsItsImmersion()
    {
        Vector3 dry = Driven(water: false, out CharacterState free);
        Vector3 wet = Driven(water: true, out CharacterState immersed);

        Assert.Equal(dry, wet);
        Assert.Equal((0f, false), (free.Immersion, free.IsHeadImmersed));
        Assert.Equal((1f, true), (immersed.Immersion, immersed.IsHeadImmersed));

        static Vector3 Driven(bool water, out CharacterState state)
        {
            using var scene = new CharacterScene(new ChunkArea(1, 1));
            if (water)
            {
                scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, new Basin(6) { Water = new MediumSample(1000, 2, new Vector3(3, 0, 0)) });
            }

            EntityId character = scene.AddCharacter(scene.Voxels.At(12.5, 2, 16.5));
            scene.Drive(character, new Vector3(0.7f, 0.3f, -0.4f));
            scene.Voxels.Tick(30);
            state = scene.State(character);
            return scene.Offset(character);
        }
    }

    [Fact]
    public void ACharacterOutOfTheMediumMovesAsWithoutAProvider()
    {
        Vector3[] without = Path(basin: null);
        Vector3[] beside = Path(new Basin(-20));

        Assert.Equal(without, beside);   // to the bit

        static Vector3[] Path(Basin? basin)
        {
            using var scene = new CharacterScene(new ChunkArea(1, 1));
            if (basin is not null)
            {
                scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, basin);
            }

            EntityId character = scene.AddCharacter(scene.Voxels.At(12.3, 1, 16.7));
            var path = new Vector3[120];
            for (int i = 0; i < path.Length; i++)
            {
                scene.Walk(character, new Vector3(1.3f * ((i / 20) - 2), 0, 0.7f), jumpSpeed: i % 40 < 3 ? 6 : 0);
                scene.Voxels.Tick();
                path[i] = scene.Transform(character).Position.Local + scene.Velocity(character);
            }

            return path;
        }
    }

    [Theory]
    [InlineData(-1f, 0f, 0f, 0f)]
    [InlineData(0f, float.NaN, 0f, 0f)]
    [InlineData(0f, 0f, -1f, 0f)]
    [InlineData(0f, 0f, 0f, float.PositiveInfinity)]
    public void ACharacterRefusesValuesOfAMediumOutOfTheirRange(float volume, float drag, float grip, float head)
    {
        using var scene = new BepuScene();
        CharacterBody body = CharacterBody.Default;
        (body.Volume, body.DragScale, body.Grip, body.HeadHeight) = (volume, drag, grip, head);
        EntityId entity = scene.Probe.CreateEntity(WorldTransform.At(WorldPosition.FromBlocks(16, 16, 16)));

        Assert.Throws<ArgumentException>(() => scene.Physics.AddCharacter(DimensionId.Default, entity, body));
    }

    [Fact]
    public void ACharacterInTheMediumAllocatesNothing()
    {
        using var scene = new CharacterScene(new ChunkArea(1, 1));
        scene.Physics.AddMediumProvider(scene.Voxels.Probe.Context, new Basin(6) { Water = new MediumSample(1000, 2, new Vector3(0.1f, 0, 0)) });
        for (int i = 0; i < 20; i++)
        {
            scene.Walk(scene.AddCharacter(scene.Voxels.At(6.5 + i, i % 5, 16.5)), new Vector3(0, 0, i % 2 == 0 ? 1 : -1));
        }

        scene.Voxels.Tick(30);
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            scene.Voxels.Tick(10);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    private static (float Share, float Density, bool Head) Immersion(CharacterScene scene, EntityId character)
    {
        CharacterState state = scene.State(character);
        return (state.Immersion, state.MediumDensity, state.IsHeadImmersed);
    }

    private static MediumProviderHandle Fill(BepuScene scene, Basin basin) => scene.Physics.AddMediumProvider(scene.Probe.Context, basin);

    /// <summary>Adds a crate of half the density of the water, and waits until it sleeps at the surface.</summary>
    private static BodyHandle Floating(BepuScene scene)
    {
        BodyHandle crate = scene.Add(WorldPosition.FromBlocks(16, Surface, 16), scene.Physics.CreateBox(new Vector3(1, 0.5f, 1)), mass: 250);
        scene.Tick(90);
        Assert.True(scene.State(crate).IsAsleep);
        return crate;
    }

    /// <summary>Gets the sine of the angle between the vertical of a body and the one of the world.</summary>
    private static float Tilt(BepuScene scene, BodyHandle body)
    {
        Vector3 up = Vector3.Transform(Vector3.UnitY, scene.State(body).Transform.Rotation);
        return MathF.Sqrt((up.X * up.X) + (up.Z * up.Z));
    }
}
