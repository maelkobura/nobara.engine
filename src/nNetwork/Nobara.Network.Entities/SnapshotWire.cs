// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network.Entities;

/// <summary>
/// The message types of the replication of entities, declared the same way
/// on both sides, and the layout of a snapshot.
/// </summary>
/// <remarks>
/// <para>A snapshot is a byte message on the channel <c>Snapshots</c>:</para>
/// <list type="bullet">
/// <item>its sequence number on 16 bits, the tick of the server as a varint, the dimension as a varint;</item>
/// <item>the destructions: a count, then for each the index as a varint and the generation on 16 bits;</item>
/// <item>the entities: a count, then for each its index as a varint and one bit set for a creation;</item>
/// <item>
/// a creation: the generation on 16 bits, the definition (session table) as
/// a varint, one bit set when the client owns the entity, the number of
/// components as a varint and the index of each (session table), then each
/// value in full;
/// </item>
/// <item>
/// an update: the distance from the sequence number of the baseline as a
/// varint (0 for none: every value follows in full), then for each component
/// the client holds one bit set when it changed, then its value, in
/// difference from the baseline when the component travels so and a baseline
/// is given.
/// </item>
/// </list>
/// </remarks>
internal sealed class SnapshotWire
{
    public const string SnapshotName = "networkentities.snapshot";

    public const string AckName = "networkentities.ack";

    /// <summary>
    /// The snapshots a server keeps for each client, and a client keeps the
    /// states of: a state acknowledged that many snapshots ago is no longer a
    /// baseline, and the entity is sent in full.
    /// </summary>
    public const int HistorySize = 64;

    /// <summary>The most snapshots sent to one client in one tick.</summary>
    public const int MaxSnapshotsPerTick = 8;

    public SnapshotWire(INetwork network)
    {
        Snapshot = network.DeclareBytes(SnapshotName, NetworkChannel.Snapshots, MessageDirection.ServerToClient, NetworkChannels.MaxUnreliableMessageSize, MessageRate.Unlimited);

        // One acknowledgment a frame, at most a few frames per tick.
        Ack = network.Declare<SnapshotAck>(AckName, NetworkChannel.UnreliableMessages, MessageDirection.ClientToServer, new MessageRate(PerSecond: 240, Burst: 240));
    }

    public ByteMessageType Snapshot { get; }

    public MessageType<SnapshotAck> Ack { get; }

    /// <summary>Gets the distance from one sequence number to a later one, modulo 2^16.</summary>
    [HotPath]
    public static int Distance(ushort from, ushort to) => (ushort)(to - from);

    /// <summary>Gets whether a sequence number comes after another, modulo 2^16.</summary>
    [HotPath]
    public static bool IsNewer(ushort sequence, ushort than) => sequence != than && Distance(than, sequence) < 32_768;
}

/// <summary>
/// What a client received: the newest snapshot, and one bit for each of the
/// 64 snapshots before it. Sent each frame where a snapshot arrived, so a lost
/// acknowledgment is made good by the next.
/// </summary>
[NetSerializable]
internal partial struct SnapshotAck
{
    public ushort Latest;

    /// <summary>Bit <c>i</c> set: the snapshot <c>Latest - 1 - i</c> arrived.</summary>
    public ulong Previous;
}
