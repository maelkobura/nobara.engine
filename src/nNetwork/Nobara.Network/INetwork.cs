// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>What a context does on the network.</summary>
public enum NetworkRole
{
    /// <summary>Nothing yet, or nothing since <see cref="INetwork.Stop"/>.</summary>
    None,

    /// <summary>A server context that listens on at least one transport.</summary>
    Server,

    /// <summary>A client context that connects, or is connected, to a server.</summary>
    Client,
}

/// <summary>
/// The network of a context: transports, connections, typed and byte messages, and replicated objects. A
/// module resolves it with <c>context.Resolve&lt;INetwork&gt;()</c>, after
/// declaring a dependency on <c>nobara.network</c>.
/// </summary>
/// <remarks>
/// <para>
/// A server context listens, on one transport or several at once (memory for
/// the host of a listen server, UDP for the others); a client context
/// connects to one server. Call every member on the loop thread of the
/// context.
/// </para>
/// <para>
/// Received messages are handed to their handlers in the phase <c>Input</c>,
/// before the handlers of that phase of the modules that depend on nNetwork
/// (at the start of the frame when the loop has no such phase). Sent messages
/// are queued and grouped into packets, then handed to the transports in the
/// phase <c>PostSimulation</c> (after the receipt of the next frame when the
/// loop has no such phase).
/// </para>
/// </remarks>
public interface INetwork
{
    /// <summary>Gets what the context does on the network.</summary>
    NetworkRole Role { get; }

    /// <summary>Gets the transports of the context.</summary>
    INetworkTransports Transports { get; }

    /// <summary>Gets the pool of buffers of the context, shared by the modules that serialize.</summary>
    NetworkBufferPool Buffers { get; }

    /// <summary>Gets the players who entered the world, and the modules that take part in the handshake: authentication, identity of servers, entry into the world.</summary>
    INetworkPlayers Players { get; }

    /// <summary>Gets, on a server, the areas of interest of the players in the world, indexed by cell; empty on a client.</summary>
    IInterestAreas Areas { get; }

    /// <summary>Gets the session index tables that the server sends during the handshake.</summary>
    ISessionTables SessionTables { get; }

    /// <summary>Gets the open connections, connecting ones included, in the order they began.</summary>
    IReadOnlyList<NetworkConnection> Connections { get; }

    /// <summary>Gets the message types declared in the context, in the order of their declaration.</summary>
    IReadOnlyList<MessageType> MessageTypes { get; }

    /// <summary>
    /// Gets, on a server, the address where it first listened on a transport
    /// that reaches other processes, such as UDP: the server is open to the
    /// network, and the game time of its context cannot pause while it is.
    /// <see langword="null"/> on a client, and on a server that listens in
    /// process only (<see cref="NetworkTransport.IsInProcess"/>).
    /// </summary>
    string? NetworkAddress { get; }

    /// <summary>
    /// Asks the integrated server that this client is connected to through an
    /// in-process transport to open to the network: it starts listening with
    /// UDP, on <c>network.address</c> and <c>network.port</c> of the server,
    /// without reloading its world. Other players can then join, and the game
    /// time of the server no longer pauses; a pause under way is lifted.
    /// </summary>
    /// <returns>The request, which the server answers a few frames later; a request under way, or one that succeeded, is returned again.</returns>
    /// <exception cref="InvalidOperationException">The context is a server, or it is not connected to a server through an in-process transport.</exception>
    NetworkOpening OpenToNetwork();

    /// <summary>
    /// Gets the inputs of the players: their declaration, the inputs a client
    /// sends at each tick, the queue of each client on a server, and the clock
    /// of a client.
    /// </summary>
    INetworkInputs Inputs { get; }

    /// <summary>
    /// Gets the replicated objects: objects outside the ECS, such as an
    /// inventory, that a server sends to the connections subscribed to them,
    /// and the intents of clients on them.
    /// </summary>
    INetworkObjects Objects { get; }

    /// <summary>
    /// Gets the bots of a client context: lightweight clients that connect to
    /// a server and send scripted inputs, without a world.
    /// </summary>
    INetworkBots Bots { get; }

    /// <summary>Starts listening with the UDP transport, on <c>network.address</c> and <c>network.port</c>.</summary>
    /// <returns>The address where the transport listens.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or the UDP transport listens already.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The port cannot be used.</exception>
    string Listen();

    /// <summary>Starts listening with a transport. A server may listen with several transports at once.</summary>
    /// <param name="transport">The name of a registered transport, such as <c>udp</c>.</param>
    /// <param name="address">Where to listen, in the syntax of the transport; for UDP, <c>host:port</c>, with an empty host for every interface and port 0 for any free port.</param>
    /// <returns>The address where the transport listens, with the port it took.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, no transport has that name, or it listens already.</exception>
    /// <exception cref="ArgumentException"><paramref name="address"/> is malformed for the transport.</exception>
    string Listen(string transport, string address);

    /// <summary>
    /// Starts connecting to a server. The connection is
    /// <see cref="ConnectionState.Connecting"/> until the server answers; the
    /// handlers of <see cref="SubscribeConnections"/> hear when it opens, or
    /// when it fails.
    /// </summary>
    /// <param name="address">The address of the server, in the syntax of the transport, such as <c>127.0.0.1:24600</c>.</param>
    /// <param name="transport">The name of a registered transport; UDP by default.</param>
    /// <returns>The connection to the server.</returns>
    /// <exception cref="InvalidOperationException">The context is not a client, it is connected or connecting already, or no transport has that name.</exception>
    /// <exception cref="ArgumentException"><paramref name="address"/> is malformed for the transport.</exception>
    NetworkConnection Connect(string address, string transport = INetworkTransports.UdpName);

    /// <summary>Closes a connection; what is queued for it is dropped. The handlers of <see cref="SubscribeConnections"/> hear it before the method returns.</summary>
    /// <param name="connection">The connection; a closed one is ignored.</param>
    void Disconnect(NetworkConnection connection);

    /// <summary>Closes every connection and stops every transport: the end of a session. <see cref="Role"/> becomes <see cref="NetworkRole.None"/>, and the context may listen or connect again.</summary>
    void Stop();

    /// <summary>Declares a message type. Client and server declare the same types, with the same arguments.</summary>
    /// <typeparam name="TMessage">A struct marked <c>[NetSerializable]</c>.</typeparam>
    /// <param name="name">A name unique in the distribution, prefixed with the short name of the module, such as <c>example.chat</c>.</param>
    /// <param name="channel">The channel that carries the type.</param>
    /// <param name="direction">Which side sends it.</param>
    /// <param name="rate">The rate a server accepts from one connection; <see cref="MessageRate.Default"/> when <see langword="null"/>.</param>
    /// <returns>The type, to subscribe handlers and send messages.</returns>
    /// <exception cref="InvalidOperationException">A type of the same name, or of the same hash, is declared already.</exception>
    /// <exception cref="ArgumentException">
    /// The name is empty, the rate is invalid, or the largest message of the
    /// type exceeds what its channel carries: <see cref="NetworkChannels.MaxUnreliableMessageSize"/>
    /// on an unreliable channel, <see cref="NetworkChannels.MaxReliableMessageSize"/> on a reliable one.
    /// </exception>
    MessageType<TMessage> Declare<TMessage>(string name, NetworkChannel channel, MessageDirection direction, MessageRate? rate = null)
        where TMessage : unmanaged, INetSerializable<TMessage>;

    /// <summary>
    /// Declares a byte message type: its messages are opaque blocks of at most
    /// <paramref name="maxSize"/> bytes, which the module writes and reads
    /// itself, for a payload whose size varies. Byte types share the names,
    /// the hashes, and the checks of the typed ones.
    /// </summary>
    /// <param name="name">A name unique in the distribution, prefixed with the short name of the module, such as <c>example.map</c>.</param>
    /// <param name="channel">The channel that carries the type.</param>
    /// <param name="direction">Which side sends it.</param>
    /// <param name="maxSize">The largest message in bytes, from 1 to what the channel carries: <see cref="NetworkChannels.MaxUnreliableMessageSize"/> on an unreliable channel, <see cref="NetworkChannels.MaxReliableMessageSize"/> on a reliable one. A server rejects a longer message.</param>
    /// <param name="rate">The rate a server accepts from one connection; <see cref="MessageRate.Default"/> when <see langword="null"/>.</param>
    /// <returns>The type, to subscribe handlers and send messages.</returns>
    /// <exception cref="InvalidOperationException">A type of the same name, or of the same hash, is declared already.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxSize"/> is below 1 or exceeds what the channel carries, or the channel or the direction is unknown.</exception>
    /// <exception cref="ArgumentException">The name is empty, or the rate is invalid.</exception>
    ByteMessageType DeclareBytes(string name, NetworkChannel channel, MessageDirection direction, int maxSize, MessageRate? rate = null);

    /// <summary>Subscribes a handler to a message type.</summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="module">The subscribing module: an exception of the handler is charged to it, with its error policy.</param>
    /// <param name="type">The type.</param>
    /// <param name="handler">The handler. Handlers of a type run in the order they subscribed.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    NetworkSubscription Subscribe<TMessage>(ModuleContext module, MessageType<TMessage> type, MessageHandler<TMessage> handler)
        where TMessage : unmanaged, INetSerializable<TMessage>;

    /// <summary>Subscribes a handler to a byte message type.</summary>
    /// <param name="module">The subscribing module: an exception of the handler is charged to it, with its error policy.</param>
    /// <param name="type">The type.</param>
    /// <param name="handler">The handler, which receives the bytes for the duration of the call only. Handlers of a type run in the order they subscribed.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    NetworkSubscription Subscribe(ModuleContext module, ByteMessageType type, ByteMessageHandler handler);

    /// <summary>Subscribes a handler to the opening and the closing of connections.</summary>
    /// <param name="module">The subscribing module: an exception of the handler is charged to it.</param>
    /// <param name="handler">The handler.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    NetworkSubscription SubscribeConnections(ModuleContext module, ConnectionHandler handler);

    /// <summary>Queues a message for one connection.</summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="connection">The connection: a client on a server, the server on a client.</param>
    /// <param name="type">The type of the message.</param>
    /// <param name="message">The message, written before the method returns.</param>
    /// <returns><see langword="false"/> when the connection is not connected; nothing is queued then.</returns>
    /// <exception cref="InvalidOperationException">This side does not send the type.</exception>
    /// <exception cref="ArgumentException">The type was declared in another context, or a field holds a value that its encoding cannot carry.</exception>
    /// <remarks>Allocation-free once the queues of the connection have grown to the traffic.</remarks>
    [HotPath]
    bool Send<TMessage>(NetworkConnection connection, MessageType<TMessage> type, in TMessage message)
        where TMessage : unmanaged, INetSerializable<TMessage>;

    /// <summary>Queues a message for every connected client of a server.</summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="type">The type of the message.</param>
    /// <param name="message">The message, written once before the method returns.</param>
    /// <returns>The number of connections it was queued for.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or the server does not send the type.</exception>
    /// <exception cref="ArgumentException">The type was declared in another context, or a field holds a value that its encoding cannot carry.</exception>
    [HotPath]
    int SendToAll<TMessage>(MessageType<TMessage> type, in TMessage message)
        where TMessage : unmanaged, INetSerializable<TMessage>;

    /// <summary>Queues a byte message for one connection.</summary>
    /// <param name="connection">The connection: a client on a server, the server on a client.</param>
    /// <param name="type">The type of the message.</param>
    /// <param name="payload">The bytes of the message, possibly none, copied before the method returns.</param>
    /// <returns><see langword="false"/> when the connection is not connected; nothing is queued then.</returns>
    /// <exception cref="InvalidOperationException">This side does not send the type.</exception>
    /// <exception cref="ArgumentException">The type was declared in another context, or <paramref name="payload"/> is longer than <see cref="MessageType.MaxSize"/>.</exception>
    /// <remarks>Allocation-free once the queues of the connection have grown to the traffic.</remarks>
    [HotPath]
    bool Send(NetworkConnection connection, ByteMessageType type, ReadOnlySpan<byte> payload);

    /// <summary>Queues a byte message for every connected client of a server.</summary>
    /// <param name="type">The type of the message.</param>
    /// <param name="payload">The bytes of the message, possibly none, copied before the method returns.</param>
    /// <returns>The number of connections it was queued for.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or the server does not send the type.</exception>
    /// <exception cref="ArgumentException">The type was declared in another context, or <paramref name="payload"/> is longer than <see cref="MessageType.MaxSize"/>.</exception>
    [HotPath]
    int SendToAll(ByteMessageType type, ReadOnlySpan<byte> payload);
}
