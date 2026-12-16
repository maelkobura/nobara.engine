// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Tests;

/// <summary>The clock of a client, fed by hand: the feedback of a server without the network.</summary>
public sealed class ClockControllerTests
{
    private const double Target = 2;
    private const double RoundTrip = 4;

    [Fact]
    public void The_first_feedback_sets_the_numbers_ahead_of_the_server()
    {
        var clock = new ClockController(Target);

        clock.OnFeedback(serverTick: 100, margin: 0, measured: false, localTick: 10, roundTripTicks: RoundTrip);

        Assert.True(clock.IsSynchronized);
        Assert.Equal(1, clock.Jumps);
        Assert.Equal(100UL + (ulong)RoundTrip + (ulong)Target + 1, clock.ToNetwork(11));
    }

    [Fact]
    public void A_clock_left_behind_while_it_sends_nothing_jumps_back_ahead()
    {
        var clock = new ClockController(Target);
        clock.OnFeedback(serverTick: 100, margin: 0, measured: false, localTick: 10, roundTripTicks: RoundTrip);

        // The client stalls for 150 ticks and skips them; the server goes on. With no input sent, no margin comes back.
        ulong localTick = 30;
        ulong serverTick = 270;
        Assert.True(clock.ToNetwork(localTick) < serverTick);

        clock.OnFeedback(serverTick, margin: 0, measured: false, localTick, RoundTrip);

        Assert.Equal(2, clock.Jumps);
        Assert.Equal(serverTick + (ulong)RoundTrip + (ulong)Target + 1, clock.ToNetwork(localTick + 1));
    }

    [Fact]
    public void Feedback_without_a_margin_leaves_a_clock_ahead_of_the_server_alone()
    {
        var clock = new ClockController(Target);
        clock.OnFeedback(serverTick: 100, margin: 0, measured: false, localTick: 10, roundTripTicks: RoundTrip);
        long offset = clock.Offset;

        // Both sides tick on: the numbers stay ahead of the server, whatever the latency.
        for (ulong step = 1; step <= 60; step++)
        {
            clock.OnFeedback(100 + step, margin: 0, measured: false, 10 + step, RoundTrip);
        }

        Assert.Equal(offset, clock.Offset);
        Assert.Equal(1, clock.Jumps);
        Assert.Equal(1, clock.Cadence);
    }

    [Fact]
    public void Feedback_without_a_margin_waits_for_a_round_trip_after_a_jump()
    {
        var clock = new ClockController(Target);
        clock.OnFeedback(serverTick: 100, margin: 0, measured: false, localTick: 10, roundTripTicks: RoundTrip);

        // Within the round trip after the jump, a feedback sent before it still describes the old numbers.
        clock.OnFeedback(serverTick: 500, margin: 0, measured: false, localTick: 11, roundTripTicks: RoundTrip);

        Assert.Equal(1, clock.Jumps);
    }
}
