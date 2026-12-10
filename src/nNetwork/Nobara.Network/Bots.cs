// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Nobara.Core;
using Nobara.Core.Mathematics;

namespace Nobara.Network;

/// <summary>
/// The bots of a client context: lightweight clients, each a full connection
/// to a server (handshake, offline authentication, numbered inputs,
/// acknowledgments) driven by a script of inputs, without a client world.
/// </summary>
/// <remarks>
/// <para>
/// The context hosts the bots: it gives them the modules, the resources, the
/// session tables, and the input type of its distribution, so that a server
/// admits them as it admits its players, and treats them the same way. The
/// context does not connect itself; its world stays empty. The bots run on
/// its loop thread: they receive in the phase where nNetwork receives, and
/// send their inputs where it sends. Each bot has its own UDP socket, which
/// LiteNetLib reads on that thread, without a thread of its own.
/// </para>
/// <para>
/// What a bot receives is counted, not applied: the messages of modules reach
/// no handler of the context, only the handlers registered with
/// <see cref="Handle"/>, which extensions use to acknowledge what a client
/// acknowledges. Call it on the loop thread.
/// </para>
/// </remarks>
public interface INetworkBots
{
    /// <summary>Gets every bot started in the context, connected or not, in the order they started.</summary>
    IReadOnlyList<NetworkBot> Bots { get; }

    /// <summary>Gets the number of bots whose handshake ended and that are still connected.</summary>
    int ConnectedCount { get; }

    /// <summary>
    /// Starts bots that connect to a server, a few each frame
    /// (<see cref="BotOptions.StartsPerFrame"/>), and send the inputs a script
    /// gives them once their clock is synchronized with the server.
    /// </summary>
    /// <typeparam name="TInput">The input type of the distribution.</typeparam>
    /// <param name="type">The input type, as the context declared it.</param>
    /// <param name="script">Gives the input of each bot at each tick.</param>
    /// <param name="options">The address of the server, the number of bots, their names.</param>
    /// <returns>The new bots, still connecting.</returns>
    /// <exception cref="InvalidOperationException">The context is a server.</exception>
    IReadOnlyList<NetworkBot> Start<TInput>(InputType<TInput> type, IBotScript<TInput> script, BotOptions options)
        where TInput : unmanaged, INetSerializable<TInput>;

    /// <summary>Disconnects a bot from its server; it stays in <see cref="Bots"/>, disconnected.</summary>
    /// <param name="bot">The bot.</param>
    void Stop(NetworkBot bot);

    /// <summary>Disconnects every bot, and forgets the bots that have not started yet.</summary>
    void StopAll();

    /// <summary>
    /// Registers what a bot does with a message of a type it receives, instead
    /// of counting it only: an extension acknowledges its snapshots this way.
    /// </summary>
    /// <param name="module">The context of the registering module.</param>
    /// <param name="type">A type the server sends.</param>
    /// <param name="handler">Called on the loop thread with the bot and the payload of the message.</param>
    /// <returns>The registration; revoke it to stop.</returns>
    NetworkSubscription Handle(ModuleContext module, MessageType type, BotMessageHandler handler);

    /// <summary>Gets the measurements of every bot and their totals, at this frame.</summary>
    /// <returns>The measurements, which can be written as JSON.</returns>
    BotMeasurements Measure();
}

/// <summary>Handles a message that a bot received.</summary>
/// <param name="bot">The bot.</param>
/// <param name="payload">The payload of the message; valid during the call only.</param>
public delegate void BotMessageHandler(NetworkBot bot, ReadOnlySpan<byte> payload);

/// <summary>Gives the inputs of bots, as the distribution defines them.</summary>
/// <typeparam name="TInput">The input type of the distribution.</typeparam>
/// <remarks>Called on the loop thread, once per tick and per synchronized bot. It should not allocate.</remarks>
public interface IBotScript<TInput>
    where TInput : unmanaged, INetSerializable<TInput>
{
    /// <summary>Gives the input of a bot at a tick of the server.</summary>
    /// <param name="bot">The bot, with what it knows: its index, its name, where the server placed it.</param>
    /// <param name="tick">The tick of the server the input is for.</param>
    /// <returns>The input.</returns>
    [HotPath]
    TInput Next(NetworkBot bot, ulong tick);
}

/// <summary>How to start bots.</summary>
public sealed class BotOptions
{
    /// <summary>Gets the address of the server, <c>host:port</c>.</summary>
    public required string Address { get; init; }

    /// <summary>Gets the number of bots to start.</summary>
    public int Count { get; init; } = 1;

    /// <summary>
    /// Gets the names of the bots, one per bot; when absent, a bot is named
    /// <see cref="NamePrefix"/> followed by its number on four digits from
    /// <see cref="FirstNumber"/>, such as <c>bot-0001</c>. A name gives the
    /// identity of its bot in offline mode, the same from one run to the next.
    /// </summary>
    public IReadOnlyList<string>? Names { get; init; }

    /// <summary>Gets the start of the names of the bots, when <see cref="Names"/> is absent.</summary>
    public string NamePrefix { get; init; } = "bot-";

    /// <summary>Gets the number of the first bot, when <see cref="Names"/> is absent.</summary>
    public int FirstNumber { get; init; } = 1;

    /// <summary>Gets the most bots that start connecting in one frame, so that the handshakes of many bots spread over frames.</summary>
    public int StartsPerFrame { get; init; } = 10;
}

/// <summary>
/// A bot of a client context: a connection to a server, a script of inputs,
/// and counters, without a world.
/// </summary>
public sealed class NetworkBot
{
    internal NetworkBot(int index, string name)
    {
        Index = index;
        Name = name;
    }

    /// <summary>Gets the index of the bot among the bots of its context, from 0, in the order they started.</summary>
    public int Index { get; }

    /// <summary>Gets the name the bot gives the server.</summary>
    public string Name { get; }

    /// <summary>Gets the connection of the bot, once it started connecting.</summary>
    public NetworkConnection? Connection { get; internal set; }

    /// <summary>Gets whether the handshake ended and the bot is still connected.</summary>
    public bool IsConnected => Connection is { State: ConnectionState.Connected };

    /// <summary>Gets the identity the server gave the bot, once connected.</summary>
    public PlayerIdentity? Identity => Connection?.Player?.Identity;

    /// <summary>Gets where the server placed the bot when it entered the world.</summary>
    public WorldEntry? Entry
    {
        [HotPath]
        get => Connection?.Player?.Entry;
    }

    /// <summary>Gets whether the clock of the bot follows the server: it sends inputs from then on.</summary>
    public bool IsSynchronized => Clock.IsSynchronized;

    /// <summary>Gets the measurements of the bot.</summary>
    public BotStatistics Statistics
    {
        get
        {
            if (Connection is not { } connection)
            {
                return default;
            }

            return new BotStatistics(
                connection.GetChannelStatistics(NetworkChannel.Snapshots).BytesReceived,
                connection.GetChannelStatistics(NetworkChannel.Chunks).BytesReceived + connection.GetChannelStatistics(NetworkChannel.Lod).BytesReceived,
                connection.GetChannelStatistics(NetworkChannel.Messages).BytesReceived + connection.GetChannelStatistics(NetworkChannel.UnreliableMessages).BytesReceived,
                connection.GetChannelStatistics(NetworkChannel.Inputs).BytesReceived,
                TotalSent(connection),
                connection.State == ConnectionState.Connected ? connection.RoundTripTime : TimeSpan.Zero,
                InputsSent,
                Clock.Jumps,
                MessagesHandled);
        }
    }

    /// <summary>Gets the inputs the bot submitted, kept until the server acknowledges them.</summary>
    internal ClientInputStream? Stream { get; set; }

    /// <summary>Gets the clock of the inputs of the bot.</summary>
    internal ClockController Clock { get; set; } = new(2);

    /// <summary>Gets what writes the inputs of the bot.</summary>
    internal BotDriver? Driver { get; set; }

    /// <summary>Gets the inputs the bot submitted.</summary>
    internal long InputsSent { get; set; }

    /// <summary>Gets the messages a handler registered with <see cref="INetworkBots.Handle"/> received.</summary>
    internal long MessagesHandled { get; set; }

    /// <summary>Gets the address of the server, until the bot starts connecting.</summary>
    internal string Address { get; set; } = string.Empty;

    /// <inheritdoc/>
    public override string ToString() => $"bot '{Name}'";

    private static long TotalSent(NetworkConnection connection)
    {
        long bytes = 0;
        for (int c = 0; c < NetworkChannels.Count; c++)
        {
            bytes += connection.GetChannelStatistics((NetworkChannel)c).BytesSent;
        }

        return bytes;
    }
}

/// <summary>The measurements of a bot, or the totals of several.</summary>
/// <param name="SnapshotBytes">The bytes received on the channel of snapshots.</param>
/// <param name="ChunkBytes">The bytes received on the channels of chunks and of distant terrain.</param>
/// <param name="MessageBytes">The bytes received on the channels of messages, reliable and not.</param>
/// <param name="InputBytes">The bytes received on the channel of inputs: the feedback of the server.</param>
/// <param name="BytesSent">The bytes sent, every channel.</param>
/// <param name="RoundTrip">The round trip to the server; for totals, the mean of the connected bots.</param>
/// <param name="InputsSent">The inputs submitted.</param>
/// <param name="ClockCorrections">The jumps of the clock of the inputs, when they reached the server too far from their tick.</param>
/// <param name="MessagesHandled">The messages a registered handler received.</param>
[HotPath]
public readonly record struct BotStatistics(
    long SnapshotBytes,
    long ChunkBytes,
    long MessageBytes,
    long InputBytes,
    long BytesSent,
    TimeSpan RoundTrip,
    long InputsSent,
    long ClockCorrections,
    long MessagesHandled)
{
    /// <summary>Gets the bytes received, every channel.</summary>
    public long BytesReceived => SnapshotBytes + ChunkBytes + MessageBytes + InputBytes;
}

/// <summary>The measurements of the bots of a context at one frame.</summary>
/// <param name="Bots">The name and the measurements of each bot, in the order they started.</param>
/// <param name="Connected">The bots connected.</param>
/// <param name="Totals">The sums of every bot; the round trip is the mean of the connected bots.</param>
/// <param name="MaxRoundTrip">The longest round trip of a connected bot.</param>
public sealed record BotMeasurements(IReadOnlyList<(string Name, BotStatistics Statistics)> Bots, int Connected, BotStatistics Totals, TimeSpan MaxRoundTrip)
{
    /// <summary>Writes the measurements as a JSON object, for the tools that check them.</summary>
    /// <param name="writer">Receives the object.</param>
    public void WriteJson(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteNumber("bots", Bots.Count);
        writer.WriteNumber("connected", Connected);
        writer.WriteNumber("maxRoundTripMs", MaxRoundTrip.TotalMilliseconds);
        writer.WritePropertyName("totals");
        Write(writer, Totals);
        writer.WriteStartArray("each");
        foreach ((string name, BotStatistics statistics) in Bots)
        {
            writer.WriteStartObject();
            writer.WriteString("name", name);
            writer.WritePropertyName("statistics");
            Write(writer, statistics);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, in BotStatistics statistics)
    {
        writer.WriteStartObject();
        writer.WriteNumber("snapshotBytes", statistics.SnapshotBytes);
        writer.WriteNumber("chunkBytes", statistics.ChunkBytes);
        writer.WriteNumber("messageBytes", statistics.MessageBytes);
        writer.WriteNumber("inputBytes", statistics.InputBytes);
        writer.WriteNumber("bytesReceived", statistics.BytesReceived);
        writer.WriteNumber("bytesSent", statistics.BytesSent);
        writer.WriteNumber("roundTripMs", statistics.RoundTrip.TotalMilliseconds);
        writer.WriteNumber("inputsSent", statistics.InputsSent);
        writer.WriteNumber("clockCorrections", statistics.ClockCorrections);
        writer.WriteNumber("messagesHandled", statistics.MessagesHandled);
        writer.WriteEndObject();
    }
}

/// <summary>Writes the input of a bot at a tick, through the script of its type.</summary>
internal abstract class BotDriver
{
    /// <summary>Writes the input of a bot at a tick into a slot of its stream.</summary>
    /// <param name="bot">The bot.</param>
    /// <param name="tick">The tick of the server.</param>
    /// <param name="slot">Receives the input, the size of the input type.</param>
    [HotPath]
    public abstract void Write(NetworkBot bot, ulong tick, Span<byte> slot);
}

/// <summary>Writes the inputs of a type given by a script.</summary>
/// <typeparam name="TInput">The input type.</typeparam>
internal sealed class BotDriver<TInput>(IBotScript<TInput> script) : BotDriver
    where TInput : unmanaged, INetSerializable<TInput>
{
    /// <inheritdoc/>
    [HotPath]
    public override void Write(NetworkBot bot, ulong tick, Span<byte> slot)
    {
        TInput input = script.Next(bot, tick);
        System.Runtime.InteropServices.MemoryMarshal.Write(slot, in input);
    }
}
