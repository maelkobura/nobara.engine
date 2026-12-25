// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Physics.Bepu.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Physics.Bepu.Tests;

/// <summary>Dynamic bodies in a medium: they float, sink, drift, fall asleep, and wake when the medium changes.</summary>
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
