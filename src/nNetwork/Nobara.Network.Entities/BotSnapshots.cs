// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network.Entities;

/// <summary>
/// Acknowledges the snapshots that the bots of a client context receive, as a
/// client does, without applying them: the server then sends a bot the same
/// deltas as a player.
/// </summary>
internal sealed class BotSnapshots
{
    private readonly INetwork _network;
    private readonly SnapshotWire _wire;
    private Acks[] _acks = new Acks[16];

    private BotSnapshots(INetwork network, SnapshotWire wire)
    {
        _network = network;
        _wire = wire;
    }

    /// <summary>Handles the snapshots of the bots of a client context.</summary>
    /// <param name="context">The context of nNetwork.Entities, a client.</param>
    /// <param name="network">The network of the context.</param>
    /// <param name="wire">The messages of the replication.</param>
    /// <returns>The registration; dispose it to stop.</returns>
    public static IDisposable Register(ModuleContext context, INetwork network, SnapshotWire wire)
    {
        var snapshots = new BotSnapshots(network, wire);
        return network.Bots.Handle(context, wire.Snapshot, snapshots.OnSnapshot);
    }

    [HotPath]
    private void OnSnapshot(NetworkBot bot, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        ushort sequence = reader.ReadUInt16();
        if (reader.HasError || bot.Connection is not { } connection)
        {
            return;
        }

        if (bot.Index >= _acks.Length)
        {
            Array.Resize(ref _acks, Math.Max(bot.Index + 1, _acks.Length * 2));
        }

        // The same window of 64 snapshots as a client keeps, acknowledged at once.
        ref Acks acks = ref _acks[bot.Index];
        if (!acks.Started || acks.Connection != connection.Id)
        {
            acks = new Acks { Started = true, Connection = connection.Id, Latest = sequence };
        }
        else if (SnapshotWire.IsNewer(sequence, acks.Latest))
        {
            int shift = SnapshotWire.Distance(acks.Latest, sequence);
            acks.Previous = shift switch
            {
                > 64 => 0,
                64 => 1UL << 63,
                _ => (acks.Previous << shift) | (1UL << (shift - 1)),
            };
            acks.Latest = sequence;
        }
        else if (sequence != acks.Latest)
        {
            int back = SnapshotWire.Distance(sequence, acks.Latest);
            if (back <= 64)
            {
                acks.Previous |= 1UL << (back - 1);
            }
        }

        _network.Send(connection, _wire.Ack, new SnapshotAck { Latest = acks.Latest, Previous = acks.Previous });
    }

    private struct Acks
    {
        public bool Started;
        public int Connection;
        public ushort Latest;
        public ulong Previous;
    }
}
