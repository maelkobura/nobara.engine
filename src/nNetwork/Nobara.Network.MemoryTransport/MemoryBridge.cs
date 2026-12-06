// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.MemoryTransport;

/// <summary>
/// Where the memory transports of a process meet: the server context listens
/// on an address, and the client context connects to it. The core gives one
/// bridge per process to the extension (<c>ModuleContext.GetProcessBridge</c>);
/// the loop threads of both contexts use it, under a short lock.
/// </summary>
/// <remarks>
/// The bridge knows the listening transport and the links it has not taken
/// yet, nothing else: a link that both sides have closed is no longer
/// referenced from here.
/// </remarks>
internal sealed class MemoryBridge
{
    private readonly Lock _gate = new();
    private readonly Queue<MemoryLink> _pending = new();
    private MemoryNetworkTransport? _listener;
    private string _address = string.Empty;
    private int _maxConnections;
    private int _accepted;
    private int _nextLink;

    /// <summary>Gets whether a transport of the process listens.</summary>
    public bool HasListener
    {
        get
        {
            lock (_gate)
            {
                return _listener is not null;
            }
        }
    }

    /// <summary>Gets the links that the listening transport accepted and has not closed, taken or not.</summary>
    public int AcceptedCount
    {
        get
        {
            lock (_gate)
            {
                return _accepted;
            }
        }
    }

    /// <summary>Gets the links that wait for the listening transport to take them.</summary>
    public int PendingCount
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>Makes a transport the listener of the process.</summary>
    /// <param name="listener">The transport.</param>
    /// <param name="address">The address it listens on.</param>
    /// <param name="maxConnections">The most links it accepts at once.</param>
    /// <exception cref="InvalidOperationException">Another transport of the process listens.</exception>
    public void Listen(MemoryNetworkTransport listener, string address, int maxConnections)
    {
        lock (_gate)
        {
            if (_listener is not null)
            {
                throw new InvalidOperationException(
                    $"A memory transport of this process listens on '{_address}' already: a process hosts one integrated server at a time.");
            }

            _listener = listener;
            _address = address;
            _maxConnections = maxConnections;
            _accepted = 0;
        }
    }

    /// <summary>Stops listening, and hands over the links the listener had not taken.</summary>
    /// <param name="listener">The transport that listened; another one is ignored.</param>
    /// <param name="pending">Receives the links that were not taken, for the listener to close them.</param>
    public void Unlisten(MemoryNetworkTransport listener, List<MemoryLink> pending)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_listener, listener))
            {
                return;
            }

            pending.AddRange(_pending);
            _pending.Clear();
            _listener = null;
            _address = string.Empty;
            _accepted = 0;
        }
    }

    /// <summary>Opens a link to the transport that listens on an address.</summary>
    /// <param name="address">The address.</param>
    /// <param name="failure">Why no link was opened, when the method returns <see langword="null"/>.</param>
    /// <returns>The link, or <see langword="null"/> when nothing listens on the address or the listener is full.</returns>
    public MemoryLink? Connect(string address, out DisconnectReason failure)
    {
        lock (_gate)
        {
            if (_listener is null || !string.Equals(address, _address, StringComparison.Ordinal))
            {
                failure = DisconnectReason.ConnectionFailed;
                return null;
            }

            if (_accepted >= _maxConnections)
            {
                failure = DisconnectReason.Rejected;
                return null;
            }

            var link = new MemoryLink(++_nextLink, address);
            _accepted++;
            _pending.Enqueue(link);
            failure = default;
            return link;
        }
    }

    /// <summary>Hands the links that wait to the listening transport.</summary>
    /// <param name="listener">The transport that listens; another one receives nothing.</param>
    /// <param name="into">Receives the links.</param>
    [Nobara.Core.HotPath]
    public void TakePending(MemoryNetworkTransport listener, List<MemoryLink> into)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_listener, listener))
            {
                return;
            }

            while (_pending.TryDequeue(out MemoryLink? link))
            {
                into.Add(link);
            }
        }
    }

    /// <summary>The listening transport closed a link it had taken: it may accept another one.</summary>
    /// <param name="listener">The transport.</param>
    [Nobara.Core.HotPath]
    public void Forget(MemoryNetworkTransport listener)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_listener, listener) && _accepted > 0)
            {
                _accepted--;
            }
        }
    }
}

/// <summary>
/// A connection between two memory transports: one pipe each way, and the
/// endpoint of each side, made together when the client connects so that the
/// server takes the link without allocating.
/// </summary>
internal sealed class MemoryLink
{
    /// <summary>Initializes a link.</summary>
    /// <param name="number">The number of the link in its process, for logs.</param>
    /// <param name="address">The address the client connected to.</param>
    public MemoryLink(int number, string address)
    {
        Number = number;
        Client = new MemoryEndpoint(this, ToClient, ToServer, address);
        Server = new MemoryEndpoint(this, ToServer, ToClient, "memory:" + number.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Gets the number of the link in its process.</summary>
    public int Number { get; }

    /// <summary>Gets the pipe from the client to the server.</summary>
    public MemoryPipe ToServer { get; } = new();

    /// <summary>Gets the pipe from the server to the client.</summary>
    public MemoryPipe ToClient { get; } = new();

    /// <summary>Gets the endpoint of the client.</summary>
    public MemoryEndpoint Client { get; }

    /// <summary>Gets the endpoint of the server.</summary>
    public MemoryEndpoint Server { get; }
}

/// <summary>
/// One side of a connection: the pipes it reads and writes, and its counters.
/// Only the loop thread of the transport that holds it touches it, once the
/// transport took it.
/// </summary>
internal sealed class MemoryEndpoint
{
    /// <summary>Initializes the endpoint of one side of a link.</summary>
    public MemoryEndpoint(MemoryLink link, MemoryPipe inbound, MemoryPipe outbound, string remoteAddress)
    {
        Link = link;
        Inbound = inbound;
        Outbound = outbound;
        RemoteAddress = remoteAddress;
        Announce = true;
    }

    /// <summary>Initializes the endpoint of a connection that could not be made.</summary>
    public MemoryEndpoint(DisconnectReason failure, string remoteAddress)
    {
        Failure = failure;
        RemoteAddress = remoteAddress;
    }

    /// <summary>Gets the link; <see langword="null"/> for a connection that could not be made.</summary>
    public MemoryLink? Link { get; }

    /// <summary>Gets the pipe this side reads; <see langword="null"/> for a connection that could not be made.</summary>
    public MemoryPipe? Inbound { get; }

    /// <summary>Gets the pipe this side writes; <see langword="null"/> for a connection that could not be made.</summary>
    public MemoryPipe? Outbound { get; }

    /// <summary>Gets the address of the other side, for logs.</summary>
    public string RemoteAddress { get; }

    /// <summary>Gets why the connection could not be made.</summary>
    public DisconnectReason Failure { get; }

    /// <summary>Gets or sets the number of the other side on the transport that holds the endpoint.</summary>
    public int Peer { get; set; }

    /// <summary>Gets or sets whether the connection is open.</summary>
    public bool Open { get; set; } = true;

    /// <summary>Gets or sets whether the next poll announces the connection; nothing is sent before.</summary>
    public bool Announce { get; set; }

    public long PacketsSent { get; set; }

    public long PacketsReceived { get; set; }

    public long BytesSent { get; set; }

    public long BytesReceived { get; set; }

    public long PacketsLost { get; set; }
}
