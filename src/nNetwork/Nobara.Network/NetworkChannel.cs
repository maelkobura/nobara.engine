// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// A channel between a client and a server. Each channel has its own
/// guarantee, and a channel never waits for another: a large transfer of
/// chunks does not hold back the messages.
/// </summary>
public enum NetworkChannel : byte
{
    /// <summary>The state of entities and grids. Unreliable and sequenced.</summary>
    Snapshots = 0,

    /// <summary>The inputs of the player. Unreliable and sequenced.</summary>
    Inputs = 1,

    /// <summary>Whole chunks and their differences. Reliable and ordered.</summary>
    Chunks = 2,

    /// <summary>Reserved for level-of-detail tiles, at a lower priority. Reliable and ordered.</summary>
    Lod = 3,

    /// <summary>Reliable messages of modules and subscriptions. Reliable and ordered.</summary>
    Messages = 4,

    /// <summary>Unreliable messages of modules. Unreliable: a message may be lost, or arrive out of order.</summary>
    UnreliableMessages = 5,
}

/// <summary>What a channel guarantees.</summary>
public enum ChannelDelivery
{
    /// <summary>A packet may be lost, duplicated, or arrive after a later one.</summary>
    Unreliable,

    /// <summary>A packet may be lost; one that arrives after a later one is dropped.</summary>
    UnreliableSequenced,

    /// <summary>Every packet arrives once, in the order it was sent.</summary>
    ReliableOrdered,
}

/// <summary>The channels and their guarantees.</summary>
public static class NetworkChannels
{
    /// <summary>The number of channels.</summary>
    public const int Count = 6;

    /// <summary>
    /// The size, in bytes, that nNetwork aims at for one packet: messages
    /// sent in the same frame are grouped up to it. A message larger than it
    /// goes alone; a transport splits it on a reliable channel.
    /// </summary>
    public const int TargetPacketSize = 1200;

    /// <summary>The largest message, in bytes, that a reliable channel carries.</summary>
    public const int MaxReliableMessageSize = 64 * 1024;

    /// <summary>The largest message, in bytes, that an unreliable channel carries: it fits in one packet with its header.</summary>
    public const int MaxUnreliableMessageSize = TargetPacketSize - MessageHeaderMaxSize;

    /// <summary>The largest header of a message in a packet: its type on 4 bytes and its length as a variable-length integer.</summary>
    internal const int MessageHeaderMaxSize = 4 + 3;

    /// <summary>Gets the guarantee of a channel.</summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The guarantee.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="channel"/> is not a channel.</exception>
    [HotPath]
    public static ChannelDelivery GetDelivery(NetworkChannel channel) => channel switch
    {
        NetworkChannel.Snapshots or NetworkChannel.Inputs => ChannelDelivery.UnreliableSequenced,
        NetworkChannel.Chunks or NetworkChannel.Lod or NetworkChannel.Messages => ChannelDelivery.ReliableOrdered,
        NetworkChannel.UnreliableMessages => ChannelDelivery.Unreliable,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown channel."),
    };

    /// <summary>Gets whether every packet of a channel arrives.</summary>
    /// <param name="channel">The channel.</param>
    /// <returns><see langword="true"/> for a reliable channel.</returns>
    [HotPath]
    public static bool IsReliable(NetworkChannel channel) => GetDelivery(channel) == ChannelDelivery.ReliableOrdered;

    /// <summary>Gets whether a value is a channel.</summary>
    /// <param name="channel">The value.</param>
    /// <returns><see langword="true"/> when it names a channel.</returns>
    [HotPath]
    public static bool IsDefined(NetworkChannel channel) => (byte)channel < Count;
}
