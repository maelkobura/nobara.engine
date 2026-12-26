// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Save;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using Nobara.World.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>The areas that a server generates before anyone goes there.</summary>
public sealed class PregenerationTests
{
    // The band goes from the chunk -2 to the chunk 2.
    private const int Height = 5;

    private readonly MemoryStorageBackend _backend = new();

    [Fact]
    public void AnAreaGeneratedInAdvanceIsTheOneOfAVisitAndIsNotGeneratedAgain()
    {
        ChunkCoordinate[] visited = GeneratedWorld.Box(1, -2, 2, 10, -10);
        using (GeneratedWorld world = Open())
        {
            using Pregeneration area = Start(world, new PregenerationArea { CenterX = 330, CenterZ = -310, Radius = 2 });
            Assert.Equal((13 * Height, 0), (area.Total, area.Done));
            Finish(world, area);
            Assert.Equal((area.Total, 0, 0), (area.Generated, area.Skipped, area.Failed));
            Assert.Empty(Service(world).Areas);

            // Nobody asked for the last save point, and nothing stays in memory.
            world.RunUntil(() => world.Loading.LoadedChunks == 0 && !world.Saves.IsSaving && world.Saves.LastPoint is { Succeeded: true });
        }

        using var reference = new GeneratedWorld();
        using GeneratedWorld again = Open();
        Assert.Equal(reference.Load(visited), again.Load(visited));
        Assert.Equal(0, again.Statistics.StagesScheduled);
    }

    [Fact]
    public void TheChunksOfTheSaveAreSkippedWithoutBeingLoaded()
    {
        using (GeneratedWorld world = Open())
        {
            world.Load(GeneratedWorld.Box(1, -2, 2));
            world.Save();
        }

        using GeneratedWorld second = Open();
        var loaded = new HashSet<ChunkCoordinate>();
        second.Loading.SubscribeResidency(second.Context, change => loaded.Add(change.Chunk));
        Pregeneration all = Start(second, new PregenerationArea { Radius = 1 });
        Pregeneration more = Start(second, new PregenerationArea { Radius = 2 });
        Assert.Equal([all, more], Service(second).Areas);
        second.Tick();
        Assert.Equal((PregenerationState.Running, PregenerationState.Waiting), (all.State, more.State));
        Finish(second, all);
        Assert.Equal((5 * Height, 0), (all.Skipped, all.Generated));
        Assert.Empty(loaded);
        Assert.Equal(0, second.Statistics.StagesScheduled);

        // The square of 9 columns is saved, the 4 points of the circle are not.
        Finish(second, more);
        Assert.Equal((9 * Height, 4 * Height), (more.Skipped, more.Generated));
        Assert.Equal(4 * Height, loaded.Count);
    }

    [Fact]
    public void AnAreaKeepsToItsHeightsAndItsRate()
    {
        using GeneratedWorld world = Open();
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 3, MinY = 0, MaxY = 40, ChunksPerSecond = 15 });
        Assert.Equal(29 * 2, area.Total);

        // Half a chunk each tick, whatever the server could do.
        for (int tick = 1; tick <= 60; tick++)
        {
            world.Tick();
            Thread.Sleep(1);
            Assert.InRange(area.Done, 0, tick / 2);
        }

        Finish(world, area);
        Assert.Equal(area.Total, area.Generated);
    }

    [Fact]
    public void AnAreaThatIsCanceledLeavesNothingBehind()
    {
        using GeneratedWorld world = Open();
        Pregeneration area = Start(world, new PregenerationArea { Radius = 200 });
        Pregeneration next = Start(world, new PregenerationArea { CenterX = 100_000, Radius = 0 });
        world.RunUntil(() => area.Generated > 20);
        area.Dispose();
        long done = area.Done;
        Finish(world, next);
        Assert.Equal((PregenerationState.Canceled, done), (area.State, area.Done));
        Assert.Equal(Height, next.Generated);
        world.RunUntil(() => world.Loading is { LoadedChunks: 0, PendingChunks: 0 });

        // The end of the session cancels what is under way, and leaves no count of the world above zero.
        area = Start(world, new PregenerationArea { Radius = 200 });
        world.RunUntil(() => area.Generated > 20);
        world.Sessions.End();
        world.RunUntil(() => world.Sessions.State == SessionState.None);
        Assert.Equal(PregenerationState.Canceled, area.State);
        Assert.DoesNotContain(world.Harness.Log.Entries, e => e.Level >= LogLevel.Error);
        Assert.Throws<InvalidOperationException>(() => Start(world, new PregenerationArea { Radius = 1 }));
    }

    [Fact]
    public void TheMemoryDoesNotGrowWithTheArea()
    {
        using GeneratedWorld world = Open(w => w.Harness.Defaults[VoxelSettings.UnloadDelay] = "5");
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 12 });
        int most = 0;
        world.RunUntil(() =>
        {
            most = Math.Max(most, world.Loading.LoadedChunks);
            Assert.InRange(world.Statistics.ProtoChunks, 0, 1024);
            return area.HasEnded;
        });
        Assert.Equal(area.Total, area.Generated);
        Assert.InRange(most, 1, (int)area.Total / 2);
        world.RunUntil(() => world.Loading.LoadedChunks == 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AConnectionSuspendsTheAreaUnlessTheServerAllowsPlayers(bool isAllowed)
    {
        var hub = new LinkHub();
        using GeneratedWorld server = Open(w =>
        {
            Link(w.Harness, hub);
            if (isAllowed) w.Harness.Defaults[WorldSettings.Pregeneration] = "withPlayers";
        });
        INetwork network = server.Context.Resolve<INetwork>();
        network.Listen("link", "server");
        Pregeneration area = Start(server, new PregenerationArea { CenterX = 100_000, Radius = 6, ChunksPerSecond = 600 });
        server.RunUntil(() => area.Generated > 20);

        using var client = new WorldHarness();
        Link(client, hub);
        client.With(GeneratedWorld.Worlds(server.Band));
        using Engine engine = client.Start(Side.Client);
        INetwork clientNetwork = client.PlayContext.Resolve<INetwork>();
        clientNetwork.Connect("server", "link");
        client.PlayContext.Resolve<IWorldSessions>().Start();
        Run(() => clientNetwork.Connections is [{ State: ConnectionState.Connected }]);
        if (isAllowed)
        {
            Run(() => area.HasEnded);
            Assert.Equal((PregenerationState.Completed, area.Total), (area.State, area.Generated));
            Assert.Single(network.Connections);
            return;
        }

        Assert.Equal(PregenerationState.Suspended, area.State);
        long done = area.Done;
        int ticks = 0;
        Run(() => ++ticks > 60);
        Assert.Equal(done, area.Done);
        Assert.InRange(done, 1, area.Total - 1);

        // The player is away: a module lets the area go on, then stops it when they are back.
        Service(server).SetMode(PregenerationMode.WithPlayers);
        Run(() => area.Done > done + 10);
        Assert.Equal(PregenerationState.Running, area.State);
        Service(server).SetMode(null);
        Run(() => area.State == PregenerationState.Suspended);
        Assert.Single(network.Connections);
        Assert.InRange(area.Done, done + 11, area.Total - 1);

        clientNetwork.Disconnect(clientNetwork.Connections[0]);
        Run(() => area.HasEnded);
        Assert.Equal((PregenerationState.Completed, area.Total), (area.State, area.Generated));

        void Run(Func<bool> condition) => server.RunUntil(() =>
        {
            client.Tick(engine);
            return condition();
        });
    }

    [Fact]
    public void AModuleSuspendsTheAreasAndLetsThemGoOn()
    {
        using GeneratedWorld world = Open();
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 5 });
        world.RunUntil(() => area.Generated > 20);
        Service(world).SetMode(PregenerationMode.Off);
        world.Tick();
        Assert.Equal(PregenerationState.Suspended, area.State);
        Pregeneration late = Start(world, new PregenerationArea { CenterX = 50_000, Radius = 0 });
        long done = area.Done;
        for (int tick = 0; tick < 60; tick++) world.Tick();
        Assert.Equal((done, 0L), (area.Done, late.Done));
        Assert.Equal([area, late], Service(world).Areas);

        Service(world).SetMode(null);
        Finish(world, area);
        Assert.Equal(area.Total, area.Generated);
        Finish(world, late);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheServerChoosesWhetherModulesManageTheMode(bool areTrusted)
    {
        using GeneratedWorld world = Open(w =>
        {
            w.Harness.Defaults[WorldSettings.Pregeneration] = "off";
            if (!areTrusted) w.Harness.Defaults[WorldSettings.ModulesManagePregeneration] = "false";
        });
        IPregeneration service = Service(world);
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 1 });
        world.Tick(30);
        Assert.Equal((PregenerationMode.Off, PregenerationState.Suspended, 0L), (service.Mode, area.State, area.Done));
        Assert.Equal(areTrusted, service.SetMode(PregenerationMode.WithPlayers));
        Assert.Throws<ArgumentOutOfRangeException>(() => service.SetMode((PregenerationMode)9));
        if (areTrusted)
        {
            Finish(world, area);
            return;
        }

        world.Tick(30);
        Assert.Equal((PregenerationMode.Off, PregenerationState.Suspended, 0L), (service.Mode, area.State, area.Done));
    }

    [Fact]
    public void TheModeOfAModuleEndsWithTheSession()
    {
        using GeneratedWorld other = new();
        Service(other).SetMode(PregenerationMode.WithPlayers);
        Assert.Equal(PregenerationMode.WithPlayers, Service(other).Mode);
        other.Sessions.End();
        other.RunUntil(() => other.Sessions.State == SessionState.None);
        Assert.Equal(PregenerationMode.WithoutPlayers, Service(other).Mode);
    }

    [Fact]
    public void AnAreaWhoseChunksFailIsGivenUp()
    {
        using GeneratedWorld world = Open(w =>
        {
            w.Harness.TerrainPolicy = F.Policy.Log;
            w.Declare = stages => stages.Add("example.terrain.broken", new StageOptions { Writes = [GenerationData.Blocks] }, _ => new ActionStage((in StageChunk _) => throw new InvalidOperationException("Broken.")));
        });
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 50 });
        world.RunUntil(() => area.HasEnded);
        Assert.Equal((PregenerationState.GivenUp, 0L), (area.State, area.Generated));
        Assert.InRange(area.Failed, IPregeneration.MaxFailures, 1024);
        Assert.Contains("cannot be generated", area.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AChunkThatSomethingElseHoldsDoesNotStopTheArea()
    {
        using GeneratedWorld world = Open();
        IPregeneration service = Service(world);
        service.GetType().GetProperty("ResidentLimit")!.SetValue(service, 8);
        using ChunkTicket spawn = world.Loading.AddTicket(world.Context, world.Terrain, new ChunkCoordinate(0, 2, 0), TicketLevel.Loaded);
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 3 });
        Finish(world, area);
        Assert.Equal(area.Total, area.Generated);
        world.RunUntil(() => world.Loading.LoadedChunks == 1);
    }

    [Fact]
    public void TheLastSavePointFollowsTheOneUnderWay()
    {
        using (GeneratedWorld world = Open())
        {
            using Pregeneration area = Start(world, new PregenerationArea { Radius = 2 });
            world.RunUntil(() =>
            {
                // The game saves at every tick: a point is always under way when the area ends.
                _ = world.Saves.RequestPoint();
                return area.HasEnded;
            });
            Assert.True(world.Saves.IsSaving);
            world.Tick(2);
            world.RunUntil(() => !world.Saves.IsSaving);
        }

        using GeneratedWorld again = Open();
        using Pregeneration same = Start(again, new PregenerationArea { Radius = 2 });
        Finish(again, same);
        Assert.Equal(same.Total, same.Skipped);
    }

    [Fact]
    public void AnAreaMayLeaveTheSavePointsToTheGame()
    {
        using GeneratedWorld world = Open();
        world.Save();
        SavePointResult? before = world.Saves.LastPoint;
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 2, RequestsSavePoints = false });
        Finish(world, area);
        for (int tick = 0; tick < 60; tick++)
        {
            world.Tick();
            Assert.False(world.Saves.IsSaving);
        }

        Assert.Same(before, world.Saves.LastPoint);
        world.Save();
        using Pregeneration same = Start(world, new PregenerationArea { Radius = 2 });
        Finish(world, same);
        Assert.Equal(same.Total, same.Skipped);
    }

    [Fact]
    public void AnAreaIsGivenUpWhenItsChunksCannotBeSaved()
    {
        using GeneratedWorld world = Open();
        world.Save();
        _backend.AvailableSpace = 0;
        using Pregeneration small = Start(world, new PregenerationArea { Radius = 0 });
        using Pregeneration large = Start(world, new PregenerationArea { Radius = 200 });
        world.RunUntil(() => large.HasEnded);
        Assert.Equal((PregenerationState.Completed, PregenerationState.GivenUp), (small.State, large.State));
        Assert.Contains("a save point failed", large.Problem, StringComparison.Ordinal);
        _backend.AvailableSpace = null;
    }

    [Fact]
    public void AnAreaEndsWithTheModuleOfItsGenerator()
    {
        bool isBroken = false;
        using GeneratedWorld world = Open(w =>
        {
            w.Harness.TerrainPolicy = F.Policy.Disable;
            w.Declare = stages => stages.Add("example.terrain.fragile", new StageOptions { Writes = [GenerationData.Blocks] }, _ => new ActionStage((in StageChunk _) =>
            {
                if (Volatile.Read(ref isBroken)) throw new InvalidOperationException("Broken.");
            }));
        });
        using Pregeneration area = Start(world, new PregenerationArea { Radius = 50 });
        using Pregeneration waiting = Start(world, new PregenerationArea { Radius = 60 });
        world.RunUntil(() => area.Generated > 20);
        Volatile.Write(ref isBroken, true);
        world.RunUntil(() => area.HasEnded && waiting.HasEnded);
        Assert.Equal((PregenerationState.GivenUp, PregenerationState.GivenUp), (area.State, waiting.State));
        Assert.Contains("is off", area.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatCannotBeGeneratedInAdvanceIsRefused()
    {
        using (var unsaved = new GeneratedWorld())
        {
            Assert.Throws<InvalidOperationException>(() => Start(unsaved, new PregenerationArea { Radius = 1 }));
        }

        using GeneratedWorld world = Open();
        IPregeneration service = Service(world);
        Assert.Throws<ArgumentException>(() => service.Start(world.Context, new DimensionId(9), new PregenerationArea { Radius = 1 }));
        foreach (PregenerationArea area in new PregenerationArea[]
        {
            new() { Radius = -1 },
            new() { Radius = IPregeneration.MaxRadius + 1 },
            new() { Radius = 1, ChunksPerSecond = 0 },
            new() { Radius = 1, MinY = 96 },
            new() { Radius = 1, MaxY = -65 },
            new() { Radius = 1, MinY = 40, MaxY = 0 },
            new() { Radius = 40, CenterX = int.MaxValue - 1000 },
        })
        {
            Assert.ThrowsAny<ArgumentException>(() => service.Start(world.Context, DimensionId.Default, area));
        }

        Assert.Empty(service.Areas);
    }

    private static IPregeneration Service(GeneratedWorld world) => world.Context.Resolve<IPregeneration>();

    private static Pregeneration Start(GeneratedWorld world, PregenerationArea area) => Service(world).Start(world.Context, DimensionId.Default, area);

    private static void Finish(GeneratedWorld world, Pregeneration area)
    {
        world.RunUntil(() => area.HasEnded);
        Assert.Equal((PregenerationState.Completed, area.Total), (area.State, area.Done));
        world.Tick(2);
    }

    private static void Link(WorldHarness harness, LinkHub hub)
    {
        harness.Hub = hub;
        harness.Defaults[NetworkSettings.Encryption] = "false";
        harness.Defaults[NetworkSettings.PlayerName] = "Alice";
        harness.Defaults[VoxelSettings.ViewRadius] = "2";
        harness.Defaults[VoxelSettings.ViewHeight] = "1";
        harness.Defaults[VoxelSettings.SimulationRadius] = "1";
        harness.Defaults[VoxelSettings.SimulationHeight] = "1";
    }

    private GeneratedWorld Open(Action<GeneratedWorld>? configure = null) => new(world =>
    {
        (world.Harness.Backend, world.World) = (_backend, "Alpha");
        configure?.Invoke(world);
    });
}
