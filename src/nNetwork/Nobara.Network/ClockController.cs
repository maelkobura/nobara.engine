// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The clock of a client: the offset of its network tick numbers over the
/// ticks of its context, and the cadence that keeps its inputs a few ticks
/// ahead of the server.
/// </summary>
/// <remarks>
/// <para>
/// The server measures, for each packet of inputs, the margin: how many ticks
/// before their tick the newest input arrived. The clock smooths those
/// margins and compares them with its target. A small error changes the
/// cadence in proportion, within <see cref="MaxAdjustment"/>; the error then
/// fades over a few seconds, with no visible jump. An error beyond
/// <see cref="JumpThreshold"/>, such as at the first feedback or after a long
/// stall, moves the tick numbers at once.
/// </para>
/// <para>
/// A client that sends no inputs gets feedback without a margin. The clock
/// then only checks that its numbers are not behind the tick the server ran:
/// after a stall of a client with nothing to send, such as one whose entity
/// has not arrived yet, no margin would ever bring them back, and every input
/// it sends later would be late.
/// </para>
/// <para>
/// After a jump, the margins already in flight describe the old numbers: the
/// clock ignores them for a round trip.
/// </para>
/// </remarks>
internal sealed class ClockController(double targetLead)
{
    /// <summary>The cadence change for each tick of error.</summary>
    public const double Gain = 0.02;

    /// <summary>The largest change of cadence, either way.</summary>
    public const double MaxAdjustment = 0.05;

    /// <summary>The error, in ticks, beyond which the tick numbers jump.</summary>
    public const double JumpThreshold = 10;

    /// <summary>The weight of a new margin in the smoothed one.</summary>
    public const double Smoothing = 0.15;

    private ulong _ignoreUntil;

    /// <summary>Gets the lead the clock aims for, in ticks.</summary>
    public double TargetLead { get; } = targetLead;

    /// <summary>Gets whether a first feedback set the tick numbers.</summary>
    public bool IsSynchronized { get; private set; }

    /// <summary>Gets what to add to a tick of the context to get its number on the network.</summary>
    public long Offset { get; private set; }

    /// <summary>Gets the smoothed margin, in ticks.</summary>
    public double Lead { get; private set; }

    /// <summary>Gets the factor on the speed of the ticks.</summary>
    public double Cadence { get; private set; } = 1;

    /// <summary>Gets how many times the tick numbers jumped, the first synchronization included.</summary>
    public long Jumps { get; private set; }

    /// <summary>Gets the network number of a tick of the context.</summary>
    [HotPath]
    public ulong ToNetwork(ulong localTick) => (ulong)((long)localTick + Offset);

    /// <summary>
    /// Takes a feedback of the server.
    /// </summary>
    /// <param name="serverTick">The last tick the server ran when it sent the feedback.</param>
    /// <param name="margin">The margin of the inputs it received since the previous feedback, when <paramref name="measured"/>.</param>
    /// <param name="measured">Whether the server received inputs since its previous feedback.</param>
    /// <param name="localTick">The last tick the context ran.</param>
    /// <param name="roundTripTicks">The round trip, in ticks.</param>
    [HotPath]
    public void OnFeedback(ulong serverTick, int margin, bool measured, ulong localTick, double roundTripTicks)
    {
        if (!IsSynchronized)
        {
            Synchronize(serverTick, localTick, roundTripTicks);
            IsSynchronized = true;
            return;
        }

        if (localTick < _ignoreUntil)
        {
            return;
        }

        if (!measured)
        {
            // No margin to measure: numbers behind the tick the server ran are wrong whatever the latency.
            if ((long)ToNetwork(localTick) < (long)serverTick)
            {
                Synchronize(serverTick, localTick, roundTripTicks);
            }

            return;
        }

        Lead += (margin - Lead) * Smoothing;
        double error = Lead - TargetLead;
        if (Math.Abs(error) > JumpThreshold)
        {
            // Too far: move the numbers at once, so that the next margins land on the target. The smoothed margin only
            // started to move: the newest one measures how far, or a stall would take a jump for each part of it.
            Offset -= (long)Math.Round(margin - TargetLead);
            Lead = TargetLead;
            Cadence = 1;
            Jumps++;
            Settle(localTick, roundTripTicks);
            return;
        }

        // Too far ahead (positive error): slow down; too late: speed up.
        Cadence = 1 - Math.Clamp(error * Gain, -MaxAdjustment, MaxAdjustment);
    }

    /// <summary>Sets the tick numbers from the tick of the server, as at the first feedback: a jump.</summary>
    [HotPath]
    private void Synchronize(ulong serverTick, ulong localTick, double roundTripTicks)
    {
        // The feedback is half a round trip old, and an input sent now arrives half a round trip later: the next
        // tick of the context gets the number the server will reach then, plus the target.
        long next = (long)serverTick + (long)Math.Ceiling(roundTripTicks + TargetLead) + 1;
        Offset = next - ((long)localTick + 1);
        Lead = TargetLead;
        Cadence = 1;
        Jumps++;
        Settle(localTick, roundTripTicks);
    }

    [HotPath]
    private void Settle(ulong localTick, double roundTripTicks) =>
        _ignoreUntil = localTick + (ulong)Math.Ceiling(roundTripTicks) + 2;
}
