// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Network;
using Nobara.Network.Entities.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>What the debug window of a client learns about the simulation of its server.</summary>
public sealed class FluidInspectionTests
{
    private const string Address = "server";

    [Fact]
    public void AReportTellsWhatTheSimulationDoesAroundAPlace()
    {
        using var world = new FluidWorld(holds: false);
        world.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X < 0)]);
        world.Pour("water", -2, 0, 0);
        world.Pour("water", -10, 5, 0);
        FluidReport poured = world.Simulation.Report(world.Terrain, world.At(-2, 0, 0));

        // Its way depends on the chunk to the east, which is not in memory.
        Assert.Equal(new ReportedCell(world.At(-2, 0, 0), world.Get(-2, 0, 0), 0, FlowState.Asleep), poured.Cells[0]);

        world.Harness.Tick(12);
        FluidReport running = world.Simulation.Report(world.Terrain, world.At(-2, 0, 0));
        Assert.Contains(running.Cells, c => c.State == FlowState.Active);
        Assert.Equal(running.Activity.ActiveCells, running.Chunks.Sum(c => c.ActiveCells));
        Assert.All(running.Cells, c => Assert.True(Math.Abs(c.Position.X + 2) <= FluidReport.Radius));

        world.Settle();
        FluidReport settled = world.Simulation.Report(world.Terrain, world.At(-2, 0, 0));
        Assert.Empty(settled.Chunks);
        Assert.Contains(settled.Cells, c => c.State == FlowState.Waiting);
        Assert.DoesNotContain(settled.Cells, c => c.State == FlowState.Active);
        Assert.Empty(world.Simulation.Report(null, default).Cells);

        FluidReport? read = FluidReport.Read(running.ToBytes());
        Assert.NotNull(read);
        Assert.Equal((running.Activity, running.Backlog), (read.Activity, read.Backlog));
        Assert.Equal(running.Chunks, read.Chunks);
        Assert.Equal(running.Cells, read.Cells);
        Assert.Null(FluidReport.Read(running.ToBytes().AsSpan()[..^3]));
    }

    [Fact]
    public void AReportCountsTheVolumeTheResidueAndTheReservoirs()
    {
        using var world = new FluidWorld(FluidHarness.Water + FluidHarness.Oil);
        (IFluidLayer layer, Fluid oil) = (world.Harness.Layer, world.Harness.Fluid("oil"));
        layer.Fill(world.Terrain, world.At(0, 0, 0), oil, 5);
        layer.Fill(world.Terrain, world.At(20, 0, 20), oil, 255);
        world.Set(null, (-20, -1, 0), (-19, -1, 0));
        layer.Set(world.Terrain, world.At(-20, -1, 0), new FluidCell(oil, 255, isReservoir: true));
        world.Settle();

        FluidReport report = world.Simulation.Report(world.Terrain, default, withCells: false);
        Assert.Empty(report.Cells);
        Assert.Equal(new FluidBalance(5, 0, 255, 0), report.Balance);
        Assert.Equal((510, 1), (report.Volume, report.Reservoirs));

        // A chunk that changes is counted again; the others are not.
        layer.Drain(world.Terrain, world.At(-19, -1, 0), 100, out _);
        layer.Set(world.Terrain, world.At(-20, -1, 0), FluidCell.Empty);
        report = world.Simulation.Report(world.Terrain, default);
        Assert.Equal((410, 0), (report.Volume, report.Reservoirs));

        // A block that empties a cell without a write to the layer counts too.
        layer.Set(world.Terrain, world.At(-20, -1, 0), new FluidCell(oil, 255, isReservoir: true));
        Assert.Equal(1, world.Simulation.Report(world.Terrain, default).Reservoirs);
        world.Set("stone", (-20, -1, 0));
        report = world.Simulation.Report(world.Terrain, default);
        Assert.Equal(0, report.Reservoirs);

        FluidReport? read = FluidReport.Read(report.ToBytes());
        Assert.Equal((report.Balance, report.Volume, report.Reservoirs), (read!.Balance, read.Volume, read.Reservoirs));
        Assert.Equal((0, 0), (world.Simulation.Report(null, default).Volume, world.Simulation.Report(null, default).Reservoirs));
    }

    [Fact]
    public void AReportHoldsTheNearestCellsAndFitsInAMessage()
    {
        using var world = new FluidWorld();
        FluidCell water = new(world.Harness.Fluid("water"), 255, isSource: true);
        for (int i = 0; i < 25 * 25 * 8; i++) world.Harness.Layer.Set(world.Terrain, world.At((i % 25) - 12, i / 625, (i / 25 % 25) - 12), water);

        FluidReport report = world.Simulation.Report(world.Terrain, world.At(0, 3, 0));

        Assert.Equal(FluidReport.MaximumCells, report.Cells.Count);
        Assert.All(report.Cells, c => Assert.InRange(Math.Max(Math.Abs(c.Position.X), Math.Abs(c.Position.Z)), 0, 10));
        Assert.InRange(report.ToBytes().Length, 0, FluidReport.MaximumSize);
        Assert.True(FluidReport.MaximumSize <= NetworkChannels.MaxReliableMessageSize);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClientGetsAReportFromAServerInDevelopmentModeOnly(bool developmentMode)
    {
        var hub = new LinkHub();
        using var world = new FluidWorld(FluidHarness.Water, developmentMode: developmentMode, hub: hub);
        using FluidHarness client = FluidHarness.Start(FluidHarness.Water, side: Side.Client, hub: hub);
        FluidInspection inspection = Assert.IsType<FluidInspection>(client.Module.Inspection);
        Assert.False(inspection.Ask(cells: true));

        INetwork server = world.Harness.Context.Resolve<INetwork>();
        INetwork network = client.Context.Resolve<INetwork>();
        server.Listen(TestLink.TransportName, Address);
        network.Connect(Address, TestLink.TransportName);
        for (int i = 0; i < 600 && network.Connections is not [{ State: ConnectionState.Connected }]; i++) Frame();
        Assert.True(server.Areas.TryGet(server.Connections[0], out InterestArea? area));
        area!.Move(WorldPosition.FromBlocks(1, 0, 1));
        world.Pour("water", 0, 0, 0);
        world.Settle();

        Assert.True(inspection.Ask(cells: false));
        for (int i = 0; i < 10; i++) Frame();
        Assert.Equal(developmentMode, inspection.Last is not null);
        if (!developmentMode) return;
        Assert.Empty(inspection.Last!.Cells);
        Assert.Equal(world.Simulation.Budget, inspection.Last.Backlog.Budget);

        inspection.Ask(cells: true);
        for (int i = 0; i < 10; i++) Frame();
        Assert.Equal(113, inspection.Last.Cells.Count);
        Assert.Contains(inspection.Last.Cells, c => c.Position == new BlockCoordinate(0, 0, 0) && c.Cell.IsSource && c.Directions == 15);

        void Frame()
        {
            client.Tick();
            world.Harness.Tick();
        }
    }
}
