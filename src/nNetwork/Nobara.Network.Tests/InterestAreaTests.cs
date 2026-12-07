// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.Network.Tests;

public sealed class InterestAreaTests
{
    private static readonly DimensionId Overworld = DimensionId.Default;
    private static readonly DimensionId Caves = new(3);
    private static readonly WorldPosition Origin = new(0, 0, 0, Vector3.Zero);

    [Fact]
    public void Creates_the_area_at_the_entry_of_the_player_with_the_cells_of_the_default_view()
    {
        var entry = new WorldEntry(Caves, new WorldPosition(10, 2, -5, new Vector3(4, 5, 6)));
        var found = new List<bool>();
        using Pair pair = Start(entry, out Recorder recorder, server: p => p.Network.SubscribeConnections(p.Context, c =>
        {
            if (c.State == ConnectionState.Connected)
            {
                found.Add(p.Network.Areas.TryGet(c, out InterestArea? area) && area.CellCount > 0);
            }
        }));

        Assert.True(pair.Server.Network.Areas.TryGet(pair.ServerConnection, out InterestArea? area));
        Assert.Same(pair.ServerConnection.Player, area.Player);
        Assert.Same(pair.ServerConnection, area.Connection);
        Assert.Equal(Caves, area.Dimension);
        Assert.Equal(entry.Position, area.Position);
        Assert.Equal(new AreaCell(10, 2, -5), area.Center);
        Assert.Equal(new AreaExtent(8, 4), area.View);
        Assert.Equal(new AreaExtent(4, 2), area.Simulation);
        Assert.Null(area.ViewLimit);
        Assert.Equal(1, pair.Server.Network.Areas.Margin);

        HashSet<AreaCell> expected = Cylinder(area.Center, area.View);
        Assert.Equal(expected.Count, area.View.Count);
        Assert.Equal(expected.Count, area.CellCount);
        Assert.All(recorder.Cells, c => Assert.True(c.Entered));
        Assert.Equal(expected, recorder.Cells.Select(c => c.Cell).ToHashSet());
        Assert.Equal(expected.Count, recorder.Cells.Count);
        Assert.Equal([AreaChange.Created], recorder.Changes);
        Assert.Equal([true], found);
    }

    [Fact]
    public void Lets_the_handlers_of_the_creation_resize_the_area_before_its_cells_enter()
    {
        var entry = new WorldEntry(Overworld, Origin);
        using Pair pair = Start(entry, out Recorder recorder, server: p => p.Network.Areas.SubscribeAreas(p.Context, (area, change) =>
        {
            if (change == AreaChange.Created)
            {
                Assert.Equal(0, area.CellCount);
                area.SetView(new AreaExtent(2, 1));
            }
        }));

        Assert.Equal(new AreaExtent(2, 1).Count, recorder.Cells.Count);
        Assert.All(recorder.Cells, c => Assert.True(c.Entered));
        Assert.Equal([AreaChange.Created, AreaChange.Resized], recorder.Changes);
    }

    [Fact]
    public void Makes_cells_enter_and_leave_when_the_center_moves_to_another_cell()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out Recorder recorder);
        InterestArea area = pair.Server.Network.Areas.Areas[0];
        HashSet<AreaCell> before = Cylinder(area.Center, area.View);
        recorder.Clear();

        area.Move(new WorldPosition(3, 0, 0, Vector3.Zero));

        var center = new AreaCell(3, 0, 0);
        HashSet<AreaCell> kept = Cylinder(center, new AreaExtent(9, 5));
        HashSet<AreaCell> expected = Cylinder(center, area.View);
        expected.UnionWith(before.Where(kept.Contains));
        Assert.Equal(center, area.Center);
        Assert.Equal(expected.Count, area.CellCount);
        Assert.All(expected, c => Assert.True(area.Contains(c)));
        Assert.Equal(before.Except(expected).ToHashSet(), recorder.Left);
        Assert.Equal(expected.Except(before).ToHashSet(), recorder.Entered);
        Assert.NotEmpty(recorder.Left);

        // The cells that left come first.
        int lastLeft = recorder.Cells.FindLastIndex(c => !c.Entered);
        int firstEntered = recorder.Cells.FindIndex(c => c.Entered);
        Assert.True(lastLeft < firstEntered);
        Assert.Equal([AreaChange.Moved], recorder.Changes);
    }

    [Fact]
    public void Keeps_every_cell_when_the_player_goes_one_cell_away_and_back()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out Recorder recorder);
        InterestArea area = pair.Server.Network.Areas.Areas[0];
        recorder.Clear();

        for (int i = 0; i < 3; i++)
        {
            area.Move(WorldPosition.FromBlocks(33, 0, 0));
            area.Move(WorldPosition.FromBlocks(31, 0, 0));
        }

        Assert.Empty(recorder.Left);
        Assert.Equal(new AreaExtent(8, 4).Count + recorder.Entered.Count, area.CellCount);
        Assert.Equal(new AreaCell(0, 0, 0), area.Center);
        Assert.Equal(6, recorder.Changes.Count);
    }

    [Fact]
    public void Does_nothing_when_the_position_stays_in_the_same_cell()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out Recorder recorder);
        InterestArea area = pair.Server.Network.Areas.Areas[0];
        recorder.Clear();

        var position = new WorldPosition(0, 0, 0, new Vector3(31, 31, 31));
        area.Move(position);

        Assert.Equal(position, area.Position);
        Assert.Empty(recorder.Cells);
        Assert.Empty(recorder.Changes);
    }

    [Fact]
    public void Empties_the_area_then_fills_it_again_in_another_dimension()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out Recorder recorder);
        IInterestAreas areas = pair.Server.Network.Areas;
        InterestArea area = areas.Areas[0];
        int count = area.CellCount;
        recorder.Clear();

        area.MoveTo(Caves, Origin);

        Assert.Equal(Caves, area.Dimension);
        Assert.Equal(count, area.CellCount);
        Assert.Equal(count * 2, recorder.Cells.Count);
        Assert.All(recorder.Cells.Take(count), c => Assert.False(c.Entered));
        Assert.All(recorder.Cells.Skip(count), c => Assert.True(c.Entered));
        Assert.Equal(0, areas.CountAreas(Overworld, default));
        Assert.Equal(1, areas.CountAreas(Caves, default));
        Assert.Equal([AreaChange.Moved], recorder.Changes);
    }

    [Fact]
    public void Shrinks_the_area_with_a_cap_on_the_view_and_grows_it_back_when_lifted()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out Recorder recorder);
        InterestArea area = pair.Server.Network.Areas.Areas[0];
        int full = area.CellCount;
        recorder.Clear();

        area.LimitView(2);

        // Cells within the margin of one cell stay.
        Assert.Equal(2, area.ViewLimit);
        Assert.Equal(new AreaExtent(2, 4), area.EffectiveView);
        Assert.Equal(new AreaExtent(3, 4).Count, area.CellCount);
        Assert.Equal(full - area.CellCount, recorder.Left.Count);
        Assert.Empty(recorder.Entered);

        recorder.Clear();
        area.LimitView(null);

        Assert.Equal(full, area.CellCount);
        Assert.Equal(full - new AreaExtent(3, 4).Count, recorder.Entered.Count);
        Assert.Empty(recorder.Left);
        Assert.Equal([AreaChange.Resized], recorder.Changes);

        recorder.Clear();
        area.SetView(new AreaExtent(4, 2));
        area.SetSimulation(new AreaExtent(2, 1));

        Assert.Equal(new AreaExtent(5, 3).Count, area.CellCount);
        Assert.Equal(new AreaExtent(2, 1), area.Simulation);
        Assert.Equal([AreaChange.Resized, AreaChange.Resized], recorder.Changes);
    }

    [Fact]
    public void Refuses_an_extent_or_a_cap_out_of_range()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out _);
        IInterestAreas areas = pair.Server.Network.Areas;
        InterestArea area = areas.Areas[0];

        Assert.Throws<ArgumentOutOfRangeException>(() => area.SetView(new AreaExtent(65, 4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => area.SetSimulation(new AreaExtent(4, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => area.LimitView(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => area.LimitView(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => areas.DefaultView = new AreaExtent(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => areas.DefaultSimulation = new AreaExtent(0, 65));
    }

    [Fact]
    public void Finds_the_areas_that_share_a_cell()
    {
        var hub = new LinkHub();
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out _, hub: hub, entries: identity => identity.Name == "Other"
            ? new WorldEntry(Overworld, new WorldPosition(5, 0, 0, Vector3.Zero))
            : new WorldEntry(Overworld, Origin));
        using NetworkHarness other = Join(pair, hub, "Other");
        IInterestAreas areas = pair.Server.Network.Areas;

        Assert.Equal(2, areas.Areas.Count);
        Assert.Equal(2, areas.CountAreas(Overworld, new AreaCell(2, 0, 0)));
        Assert.Equal(1, areas.CountAreas(Overworld, new AreaCell(-8, 0, 0)));
        Assert.Equal(1, areas.CountAreas(Overworld, new AreaCell(13, 0, 0)));
        Assert.Equal(0, areas.CountAreas(Overworld, new AreaCell(14, 0, 0)));
        Assert.Equal(0, areas.CountAreas(Caves, new AreaCell(2, 0, 0)));

        var results = new List<InterestArea> { areas.Areas[0] };
        areas.GetAreas(Overworld, new AreaCell(2, 0, 4), results);

        Assert.Equal([areas.Areas[0], areas.Areas[0], areas.Areas[1]], results);
    }

    [Fact]
    public void Removes_the_area_and_its_cells_when_the_connection_closes()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out Recorder recorder);
        var service = (NetworkService)pair.Server.Network;
        InterestArea area = service.Areas.Areas[0];
        NetworkConnection connection = pair.ServerConnection;
        recorder.Clear();

        pair.Server.Network.Disconnect(connection);

        Assert.Empty(service.Areas.Areas);
        Assert.False(service.Areas.TryGet(connection, out _));
        Assert.Equal(0, ((InterestAreaService)service.Areas).IndexedCellCount);
        Assert.Equal(0, area.CellCount);
        Assert.Empty(recorder.Cells);
        Assert.Equal([AreaChange.Removed], recorder.Changes);
        Assert.Throws<InvalidOperationException>(() => area.Move(Origin));
        Assert.Throws<InvalidOperationException>(() => area.LimitView(1));
    }

    [Fact]
    public void Charges_a_failing_handler_to_its_module_and_runs_the_others()
    {
        int entered = 0;
        using Pair pair = Start(
            new WorldEntry(Overworld, Origin),
            out _,
            server: p =>
            {
                p.Network.Areas.SubscribeCells(p.Context, (_, _, _) => throw new InvalidOperationException("broken handler"));
                p.Network.Areas.SubscribeCells(p.Context, (_, _, e) => entered += e ? 1 : 0);
            },
            configure: h => h.GamePolicy = F.Policy.Log);

        Assert.Equal(new AreaExtent(8, 4).Count, entered);
        Assert.Contains(pair.Server.Log.Entries, e => e.Exception?.Message == "broken handler" && e.Message.Contains(NetworkHarness.GameId, StringComparison.Ordinal));
    }

    [Fact]
    public void Refuses_a_change_of_an_area_from_a_handler_of_cells()
    {
        var refused = new List<Exception>();
        using Pair pair = Start(
            new WorldEntry(Overworld, Origin),
            out _,
            server: p => p.Network.Areas.SubscribeCells(p.Context, (area, _, _) =>
            {
                try
                {
                    area.LimitView(1);
                }
                catch (InvalidOperationException exception)
                {
                    refused.Add(exception);
                }
            }));

        Assert.Equal(new AreaExtent(8, 4).Count, pair.Server.Network.Areas.Areas[0].CellCount);
        Assert.Null(pair.Server.Network.Areas.Areas[0].ViewLimit);
        Assert.Equal(new AreaExtent(8, 4).Count, refused.Count);
    }

    [Theory]
    [InlineData(1e9)]
    [InlineData(-1e9)]
    public void Works_a_billion_blocks_away_from_the_origin(double blocks)
    {
        using Pair pair = Start(new WorldEntry(Overworld, WorldPosition.FromBlocks(blocks, blocks, -blocks)), out Recorder recorder);
        InterestArea area = pair.Server.Network.Areas.Areas[0];
        var center = new AreaCell((int)Math.Floor(blocks / 32), (int)Math.Floor(blocks / 32), (int)Math.Floor(-blocks / 32));

        Assert.Equal(center, area.Center);
        Assert.Equal(Cylinder(center, area.View), recorder.Entered);
        Assert.Equal(1, pair.Server.Network.Areas.CountAreas(Overworld, center with { X = center.X + 8 }));

        recorder.Clear();
        area.Move(WorldPosition.FromBlocks(blocks + (32 * 3), blocks, -blocks));

        Assert.Equal(center with { X = center.X + 3 }, area.Center);
        Assert.NotEmpty(recorder.Left);
        Assert.All(recorder.Left, c => Assert.True(c.X - (long)center.X < 0));
    }

    [Fact]
    public void Leaves_out_the_cells_beyond_the_bounds_of_the_coordinates()
    {
        var corner = new WorldPosition(int.MaxValue, int.MinValue, int.MaxValue, Vector3.Zero);
        using Pair pair = Start(new WorldEntry(Overworld, corner), out Recorder recorder);
        InterestArea area = pair.Server.Network.Areas.Areas[0];

        Assert.Equal(new AreaCell(int.MaxValue, int.MinValue, int.MaxValue), area.Center);
        Assert.True(area.CellCount < area.View.Count);
        Assert.Equal(area.CellCount, recorder.Entered.Count);
    }

    [Fact]
    public void Moving_in_the_same_cell_allocates_nothing()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out _);
        InterestArea area = pair.Server.Network.Areas.Areas[0];
        var first = new WorldPosition(0, 0, 0, new Vector3(1, 2, 3));
        var second = new WorldPosition(0, 0, 0, new Vector3(30, 2, 3));
        area.Move(first);

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                area.Move(in first);
                area.Move(in second);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Has_no_area_on_a_client()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out _);

        Assert.Empty(pair.Client.Network.Areas.Areas);
        Assert.False(pair.Client.Network.Areas.TryGet(pair.ClientConnection!, out _));
    }

    [Fact]
    public void Reads_the_margin_from_the_configuration()
    {
        using Pair pair = Start(new WorldEntry(Overworld, Origin), out Recorder recorder, configure: h => h.Setting(NetworkSettings.AreaMargin, "0"));
        InterestArea area = pair.Server.Network.Areas.Areas[0];
        recorder.Clear();

        area.Move(WorldPosition.FromBlocks(32, 0, 0));

        Assert.Equal(0, pair.Server.Network.Areas.Margin);
        Assert.NotEmpty(recorder.Left);
        Assert.Equal(area.View.Count, area.CellCount);
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(1, 0, 5)]
    [InlineData(2, 1, 39)]
    [InlineData(8, 4, 1773)]
    public void Counts_the_cells_of_a_cylinder(int radius, int height, int count)
    {
        var extent = new AreaExtent(radius, height);

        Assert.Equal(count, extent.Count);
        Assert.Equal(count, Cylinder(default, extent).Count);
        Assert.False(extent.Contains(long.MaxValue / 2, 0, 0));
    }

    private static HashSet<AreaCell> Cylinder(AreaCell center, AreaExtent extent)
    {
        var cells = new HashSet<AreaCell>();
        for (long x = -extent.Radius; x <= extent.Radius; x++)
        {
            for (long z = -extent.Radius; z <= extent.Radius; z++)
            {
                for (long y = -extent.Height; y <= extent.Height; y++)
                {
                    if ((x * x) + (z * z) <= (long)extent.Radius * extent.Radius)
                    {
                        cells.Add(new AreaCell((int)(center.X + x), (int)(center.Y + y), (int)(center.Z + z)));
                    }
                }
            }
        }

        return cells;
    }

    private static Pair Start(
        WorldEntry entry,
        out Recorder recorder,
        Action<Probe>? server = null,
        Action<NetworkHarness>? configure = null,
        LinkHub? hub = null,
        Func<PlayerIdentity, WorldEntry>? entries = null)
    {
        var record = new Recorder();
        recorder = record;
        return MessageTests.Link(
            hub ?? new LinkHub(),
            server: p =>
            {
                p.Network.Players.SetWorldEntryProvider(p.Context, new FixedEntry(entries ?? (_ => entry)));
                p.Network.Areas.SubscribeAreas(p.Context, (_, change) => record.Changes.Add(change));
                p.Network.Areas.SubscribeCells(p.Context, (_, cell, entered) => record.Cells.Add((cell, entered)));
                server?.Invoke(p);
            },
            configure: configure,
            encrypt: false);
    }

    /// <summary>Connects a second client to the server of a pair, under another name.</summary>
    private static NetworkHarness Join(Pair pair, LinkHub hub, string name)
    {
        var other = new NetworkHarness(Side.Client) { Setup = p => p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub)) };
        try
        {
            other.Setting(NetworkSettings.Encryption, "false");
            other.Setting(NetworkSettings.PlayerName, name);
            other.Start();
            other.Network.Connect("server", "link");
            for (int i = 0; i < 20 && pair.Server.Network.Areas.Areas.Count < 2; i++)
            {
                other.Frame();
                pair.Server.Frame();
            }

            return other;
        }
        catch
        {
            other.Dispose();
            throw;
        }
    }

    private sealed class FixedEntry(Func<PlayerIdentity, WorldEntry> entry) : IWorldEntryProvider
    {
        public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) => ValueTask.FromResult(entry(player));
    }

    private sealed class Recorder
    {
        public List<(AreaCell Cell, bool Entered)> Cells { get; } = [];

        public List<AreaChange> Changes { get; } = [];

        public HashSet<AreaCell> Entered => Cells.Where(c => c.Entered).Select(c => c.Cell).ToHashSet();

        public HashSet<AreaCell> Left => Cells.Where(c => !c.Entered).Select(c => c.Cell).ToHashSet();

        public void Clear()
        {
            Cells.Clear();
            Changes.Clear();
        }
    }
}
