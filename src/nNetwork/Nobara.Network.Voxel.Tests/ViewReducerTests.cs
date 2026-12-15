// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>
/// The caps the server sets on the views of its clients as its chunks approach
/// the limit of nVoxel. Three clients: Alice and Bob side by side, Carol far
/// from them, so the most isolated.
/// </summary>
public sealed class ViewReducerTests
{
    /// <summary>The view of the server in these tests.</summary>
    private static readonly AreaExtent View = new(5, 1);

    /// <summary>The limit of chunks of the server in these tests, the smallest nVoxel takes.</summary>
    private const int Limit = 1000;

    /// <summary>The smallest view radius the reducer leaves: the simulation radius of the tests is 1, so 2.</summary>
    private const int Floor = 2;

    [Fact]
    public void Shrinks_the_most_isolated_view_first_one_cell_a_step_down_to_its_floor()
    {
        using var pair = Start(out InterestArea[] areas);
        World server = pair.Server.World;
        InterestArea carol = areas[2];
        AreaCell center = carol.Center;
        int loaded = server.Loading.LoadedChunks;
        Assert.True(loaded < Limit * ViewReducer.RestoreAt, $"The areas alone hold {loaded} chunks.");

        // Enough chunks elsewhere that the load stays above the threshold once every view is at its floor.
        List<ChunkTicket> filler = Fill(server, 1000);
        List<(int Area, int Radius)> changes = RunWatching(pair, areas, () => areas.All(a => a.ViewLimit == Floor), "every view at its floor");

        // One area a step, one cell a step: Carol down to her floor before Alice or Bob lose anything.
        Assert.Equal(3 * (View.Radius - Floor), changes.Count);
        Assert.Equal([2, 2, 2], changes.Take(3).Select(c => c.Area));
        Assert.Equal([4, 3, 2], changes.Take(3).Select(c => c.Radius));
        Assert.All(changes.Skip(3), c => Assert.NotEqual(2, c.Area));
        Assert.Equal(3, server.Loading.AreaTickets.Count(t => t.OwnerId == NetworkVoxelModule.ModuleId && t.Level == TicketLevel.Loaded && t.Area == new ChunkArea(Floor, View.Height)));
        WaitForLog(pair.Server, "lost one cell", changes.Count);

        // Still above the threshold, but every view is at its floor: nothing moves, and nothing is allocated.
        Assert.True(server.Loading.LoadedChunks >= Limit * ViewReducer.ReduceAt);
        Assert.Empty(RunWatching(pair, areas, frames: 3 * ViewReducer.Interval));
        AssertNoAllocation(pair, areas);

        // The server unloads the chunks beyond the cap; the client forgets those beyond the cap and the margin.
        var beyond = new ChunkCoordinate(center.X + View.Radius, center.Y, center.Z);
        pair.RunUntil(() => !server.Loading.GetStatus(server.Terrain, beyond).IsLoaded, "the unloading of a chunk beyond the cap");
        StreamEngine client = pair.Clients[2];
        Received received = client.World.Received;
        pair.RunUntil(() => received.Areas.Count != 0 && received.Areas[^1].ViewRadius == Floor, "the capped area on the client");
        Assert.NotEmpty(received.Unloads);
        int margin = pair.Server.Network.Areas.Margin;
        Assert.All(received.Held, c => Assert.True(Math.Abs(c.X - center.X) <= Floor + margin && Math.Abs(c.Z - center.Z) <= Floor + margin, $"{c} is still held."));
        Assert.Equal(Floor, pair.Statistics(client).ViewLimit);

        foreach (ChunkTicket ticket in filler)
        {
            ticket.Dispose();
        }
    }

    [Fact]
    public void Widens_the_views_back_once_the_load_falls()
    {
        using var pair = Start(out InterestArea[] areas);
        World server = pair.Server.World;
        List<ChunkTicket> filler = Fill(server, 1000);
        RunWatching(pair, areas, () => areas.All(a => a.ViewLimit == Floor), "every view at its floor");
        foreach (ChunkTicket ticket in filler)
        {
            ticket.Dispose();
        }

        List<(int Area, int Radius)> changes = RunWatching(pair, areas, () => areas.All(a => a.ViewLimit is null), "every cap lifted");

        // One area a step, one cell a step, the most reduced first, until each view is whole again.
        Assert.Equal(3 * (View.Radius - Floor), changes.Count);
        Assert.Equal([3, 3, 3, 4, 4, 4, 5, 5, 5], changes.Select(c => c.Radius));
        Assert.Equal(3, changes.Select(c => c.Area).Distinct().Count());
        WaitForLog(pair.Server, "gained one cell", changes.Count);
        Assert.True(server.Loading.LoadedChunks <= Limit * ViewReducer.RestoreAt);
        Assert.Equal(3, server.Loading.AreaTickets.Count(t => t.OwnerId == NetworkVoxelModule.ModuleId && t.Level == TicketLevel.Loaded && t.Area == new ChunkArea(View.Radius, View.Height)));

        pair.Settle();
        foreach (StreamEngine client in pair.Clients)
        {
            Assert.Null(pair.Statistics(client).ViewLimit);
            Assert.Equal(View.Radius, client.World.Received.Areas[^1].ViewRadius);
        }
    }

    [Fact]
    public void Leaves_the_views_alone_between_the_two_thresholds()
    {
        using var pair = Start(out InterestArea[] areas);
        World server = pair.Server.World;

        int target = (int)(Limit * (ViewReducer.RestoreAt + ViewReducer.ReduceAt) / 2);
        List<ChunkTicket> filler = Fill(server, target - server.Loading.LoadedChunks);
        pair.RunUntil(() => server.Loading.PendingChunks == 0, "the filler chunks");

        // A cap the reducer did not set is not lifted either while the load stays in the band.
        areas[0].LimitView(4);
        pair.Settle();
        int loaded = server.Loading.LoadedChunks;
        Assert.InRange(loaded, (Limit * ViewReducer.RestoreAt) + 1, (Limit * ViewReducer.ReduceAt) - 1);

        Assert.Empty(RunWatching(pair, areas, frames: 4 * ViewReducer.Interval));
        Assert.Equal(4, areas[0].ViewLimit);
        Assert.Null(areas[1].ViewLimit);
        Assert.Null(areas[2].ViewLimit);
        Assert.DoesNotContain(pair.Server.Log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("one cell", StringComparison.Ordinal));

        foreach (ChunkTicket ticket in filler)
        {
            ticket.Dispose();
        }
    }

    [Fact]
    public void Counts_the_chunks_still_to_load_with_those_in_memory()
    {
        using var pair = Start(out InterestArea[] areas, server => server.Loading.AddProvider(server.Context, new Withheld(), priority: 1));
        World server = pair.Server.World;

        // Chunks that tickets hold but that never load: only those still to load take the load to the threshold.
        List<ChunkTicket> filler = Fill(server, 1000);
        RunWatching(pair, areas, () => areas.Any(a => a.ViewLimit is not null), "a capped view");
        Assert.True(server.Loading.LoadedChunks < Limit * ViewReducer.RestoreAt, $"The server holds {server.Loading.LoadedChunks} chunks.");
        Assert.True(server.Loading.PendingChunks >= 1000);
        WaitForLog(pair.Server, "waits for 1000", 1);

        // Released, they leave the count at once, and the views widen back.
        foreach (ChunkTicket ticket in filler)
        {
            ticket.Dispose();
        }

        RunWatching(pair, areas, () => areas.All(a => a.ViewLimit is null), "every cap lifted");
        Assert.Equal(0, server.Loading.PendingChunks);
    }

    [Fact]
    public void Looks_at_the_load_without_allocating_while_no_view_changes()
    {
        using var pair = Start(out InterestArea[] areas);
        AssertNoAllocation(pair, areas);
    }

    /// <summary>Starts the server with a small limit of chunks, and Alice, Bob and Carol with every chunk of their areas sent.</summary>
    private static StreamPair Start(out InterestArea[] areas, Action<World>? server = null)
    {
        var pair = new StreamPair(server: server, configure: s => s
            .Setting(VoxelSettings.ViewRadius, View.Radius.ToString(System.Globalization.CultureInfo.InvariantCulture), distribution: false)
            .Setting(VoxelSettings.ChunkLimit, Limit.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        try
        {
            pair.Connect("Alice");
            pair.Connect("Bob");
            pair.Connect("Carol");
            areas = pair.Clients.Select(pair.AreaOf).ToArray();
            Assert.All(areas, a => Assert.Equal(View, a.View));

            // Alice and Bob three cells apart, within two view radii of each other; Carol a hundred cells away.
            areas[1].Move(Cells(3, 0));
            areas[2].Move(Cells(100, 0));
            pair.Settle();
            return pair;
        }
        catch
        {
            pair.Dispose();
            throw;
        }
    }

    /// <summary>Holds chunks loaded far from every area, one ticket each, so that the load moves by exactly that many chunks.</summary>
    private static List<ChunkTicket> Fill(World server, int count)
    {
        var tickets = new List<ChunkTicket>(count);
        for (int i = 0; i < count; i++)
        {
            tickets.Add(server.Loading.AddTicket(server.Context, server.Terrain, new ChunkCoordinate(-500 + (i % 40), 0, -500 + (i / 40)), TicketLevel.Loaded));
        }

        return tickets;
    }

    /// <summary>Runs frames until a condition holds, or for a number of frames, and records each change of the view radius of an area: its index and its new radius.</summary>
    private static List<(int Area, int Radius)> RunWatching(StreamPair pair, InterestArea[] areas, Func<bool>? until = null, string what = "the condition", int frames = int.MaxValue)
    {
        var changes = new List<(int, int)>();
        int[] last = areas.Select(a => a.EffectiveView.Radius).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int frame = 0; frame < frames && (until is null || !until()); frame++)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"Timed out waiting for {what}.");
            pair.Frame();
            int changed = 0;
            for (int i = 0; i < areas.Length; i++)
            {
                int radius = areas[i].EffectiveView.Radius;
                if (radius != last[i])
                {
                    Assert.Equal(1, Math.Abs(radius - last[i]));
                    changes.Add((i, radius));
                    last[i] = radius;
                    changed++;
                }
            }

            // Three areas: a step touches one, at least one in ten.
            Assert.True(changed <= 1, $"{changed} areas changed in one tick.");
            if (frame % 8 == 7)
            {
                Thread.Sleep(1);
            }
        }

        return changes;
    }

    /// <summary>Asserts that the tick system of the extension and the update of the caps allocate nothing over rounds of several looks at the load, as long as no view changes.</summary>
    private static void AssertNoAllocation(StreamPair pair, InterestArea[] areas)
    {
        World server = pair.Server.World;

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            server.Allocated = 0;
            server.ReceiptAllocated = 0;
            server.Measuring = true;
            Assert.Empty(RunWatching(pair, areas, frames: 3 * ViewReducer.Interval));
            server.Measuring = false;
            allocated = server.Allocated + server.ReceiptAllocated;
        }

        Assert.Equal(0, allocated);
    }

    /// <summary>Waits for a number of information lines of the server that contain a text; the sink may receive them after the frame.</summary>
    private static void WaitForLog(StreamEngine server, string text, int count)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (server.Log.Entries.Count(e => e.Level == LogLevel.Information && e.Message.Contains(text, StringComparison.Ordinal)) < count)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Fewer than {count} lines with \"{text}\" were logged.");
            Thread.Sleep(10);
        }

        Assert.Equal(count, server.Log.Entries.Count(e => e.Level == LogLevel.Information && e.Message.Contains(text, StringComparison.Ordinal)));
    }

    /// <summary>The position of the entry moved by whole cells along X and Z.</summary>
    private static WorldPosition Cells(int x, int z) => WorldPosition.FromBlocks(16 + (32 * x), 16, 16 + (32 * z));

    /// <summary>Keeps for later every chunk of the terrain far on the negative side, where the filler chunks lie, so that they never load.</summary>
    private sealed class Withheld : IChunkContentProvider
    {
        public ChunkOffer Offer(in ChunkRequest request) => request.IsTerrain && request.Chunk.X < -400 ? ChunkOffer.Later : ChunkOffer.Declined;

        public void Produce(in ChunkRequest request, ChunkContent content)
        {
        }
    }
}
