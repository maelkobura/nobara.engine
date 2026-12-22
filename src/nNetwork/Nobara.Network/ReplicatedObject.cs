// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// A replicated object on a server, created with
/// <see cref="INetworkObjects.Create{TState, TChange}"/>: an object outside the
/// ECS, and the connections subscribed to it.
/// </summary>
/// <remarks>
/// <para>
/// A connection subscribes with <see cref="Subscribe"/>: it receives the
/// initial state at once, then every change published after it. The same
/// connection may hold several subscriptions, such as the owner of an
/// inventory who also opens it as a container; it stays subscribed until the
/// last one is disposed, and receives a single state.
/// </para>
/// <para>
/// A subscription ends when it is disposed, when the connection closes, or
/// when the object is disposed; the client hears the end, except when its
/// connection closed.
/// </para>
/// </remarks>
public abstract class ReplicatedObject : IDisposable
{
    private readonly List<Subscriber> _subscribers = [];
    private readonly List<NetworkConnection> _connections = [];

    private protected ReplicatedObject(ObjectService service, ReplicatedObjectId id, ReplicatedObjectType type, ModuleContext owner)
    {
        Service = service;
        Id = id;
        Type = type;
        Owner = owner;
    }

    /// <summary>Gets the identifier of the object, which its clients know it by.</summary>
    public ReplicatedObjectId Id { get; }

    /// <summary>Gets the type of the object.</summary>
    public ReplicatedObjectType Type { get; }

    /// <summary>Gets the module that created the object.</summary>
    public ModuleContext Owner { get; }

    /// <summary>Gets whether the object was disposed, by its module or at the end of the session.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>Gets the subscribed connections, in the order they subscribed; each one once.</summary>
    public IReadOnlyList<NetworkConnection> Subscribers => _connections;

    /// <summary>Gets the service of the objects.</summary>
    private protected ObjectService Service { get; }

    /// <summary>Gets the subscribers, for the service.</summary>
    internal List<Subscriber> SubscriberList
    {
        [HotPath]
        get => _subscribers;
    }

    /// <summary>Gets or sets whether the object published changes since the last send.</summary>
    internal bool IsDirty { get; set; }

    /// <summary>Gets the changes published since the last send.</summary>
    internal ChangeLog Pending { get; } = new();

    /// <summary>Gets whether a connection is subscribed.</summary>
    /// <param name="connection">The connection.</param>
    /// <returns><see langword="true"/> when it holds at least one subscription.</returns>
    [HotPath]
    public bool IsSubscribed(NetworkConnection connection) => Find(connection) is not null;

    /// <summary>
    /// Subscribes a connection: unless it is subscribed already, the initial
    /// state of the object is written now, and queued for it.
    /// </summary>
    /// <param name="connection">A connected client of the server.</param>
    /// <returns>The subscription; dispose it to unsubscribe.</returns>
    /// <exception cref="ObjectDisposedException">The object was disposed.</exception>
    /// <exception cref="InvalidOperationException">The connection is not connected, or not one of this server.</exception>
    /// <remarks>An exception of the writer of the initial state leaves this method; the connection is not subscribed then.</remarks>
    public ObjectSubscription Subscribe(NetworkConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        Service.RequireSubscriber(connection);
        Subscriber? subscriber = Find(connection);
        if (subscriber is null)
        {
            SendInitialState(connection);
            subscriber = new Subscriber(this, connection) { StartRecord = Pending.Count };
            _subscribers.Add(subscriber);
            _connections.Add(connection);
            Service.Track(subscriber);
        }

        subscriber.Handles++;
        return new ObjectSubscription(subscriber);
    }

    /// <summary>Unsubscribes every connection, which hear the end, and frees the identifier. Calling it again does nothing.</summary>
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        foreach (Subscriber subscriber in _subscribers)
        {
            subscriber.Removed = true;
            Service.Untrack(subscriber);
            Service.SendEnd(subscriber.Connection, Id);
        }

        _subscribers.Clear();
        _connections.Clear();
        Pending.Clear();
        Service.Forget(this);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Type.Name} {Id.Value}";

    /// <summary>Removes a subscriber whose last subscription was disposed, or whose connection closed.</summary>
    /// <param name="subscriber">The subscriber.</param>
    /// <param name="notify">Whether the client hears the end.</param>
    internal void Remove(Subscriber subscriber, bool notify)
    {
        if (subscriber.Removed)
        {
            return;
        }

        subscriber.Removed = true;
        int index = _subscribers.IndexOf(subscriber);
        _subscribers.RemoveAt(index);
        _connections.RemoveAt(index);
        if (notify)
        {
            Service.Untrack(subscriber);
            Service.SendEnd(subscriber.Connection, Id);
        }
    }

    /// <summary>Notes that the object has pending changes to send at the end of the frame.</summary>
    [HotPath]
    private protected void MarkPublished()
    {
        if (!IsDirty)
        {
            IsDirty = true;
            Service.MarkDirty(this);
        }
    }

    /// <summary>Writes the initial state, and queues it for a new subscriber.</summary>
    private protected abstract void SendInitialState(NetworkConnection connection);

    [HotPath]
    private Subscriber? Find(NetworkConnection connection)
    {
        for (int i = 0; i < _subscribers.Count; i++)
        {
            if (ReferenceEquals(_subscribers[i].Connection, connection))
            {
                return _subscribers[i];
            }
        }

        return null;
    }

    /// <summary>A connection subscribed to an object, and its subscriptions.</summary>
    internal sealed class Subscriber(ReplicatedObject target, NetworkConnection connection)
    {
        public ReplicatedObject Object { get; } = target;

        public NetworkConnection Connection { get; } = connection;

        /// <summary>Gets or sets the number of subscriptions not disposed.</summary>
        public int Handles { get; set; }

        /// <summary>Gets or sets the first pending change the subscriber receives: changes published before its initial state are in that state.</summary>
        public int StartRecord { get; set; }

        /// <summary>Gets or sets whether the subscriber was removed.</summary>
        public bool Removed { get; set; }
    }
}

/// <summary>A replicated object whose state and changes are values of <typeparamref name="TState"/> and <typeparamref name="TChange"/>.</summary>
/// <typeparam name="TState">The state of the type.</typeparam>
/// <typeparam name="TChange">The change of the type.</typeparam>
public sealed class ReplicatedObject<TState, TChange> : ReplicatedObject
    where TState : unmanaged, INetSerializable<TState>
    where TChange : unmanaged, INetSerializable<TChange>
{
    private readonly InitialStateWriter<TState, TChange> _writeState;

    internal ReplicatedObject(ObjectService service, ReplicatedObjectId id, ReplicatedObjectType<TState, TChange> type, ModuleContext owner, InitialStateWriter<TState, TChange> writeState)
        : base(service, id, type, owner)
    {
        _writeState = writeState;
    }

    /// <summary>Gets the type of the object.</summary>
    public new ReplicatedObjectType<TState, TChange> Type => (ReplicatedObjectType<TState, TChange>)base.Type;

    /// <summary>
    /// Publishes a change: every subscriber receives it, after the changes
    /// published before it. The changes of a frame leave together, at its
    /// end; an object without subscribers sends nothing.
    /// </summary>
    /// <param name="change">The change, written before the method returns.</param>
    /// <exception cref="ObjectDisposedException">The object was disposed.</exception>
    /// <exception cref="ArgumentException">A field holds a value that its encoding cannot carry.</exception>
    /// <remarks>Allocation-free once the buffer of the object has grown to the traffic.</remarks>
    [HotPath]
    public void Publish(in TChange change)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (SubscriberList.Count == 0)
        {
            return;
        }

        Pending.Append(in change);
        MarkPublished();
    }

    /// <inheritdoc/>
    private protected override void SendInitialState(NetworkConnection connection) =>
        Service.SendInitialState(this, connection, _writeState);
}

/// <summary>
/// The subscription of a connection to a <see cref="ReplicatedObject"/>.
/// Dispose it to unsubscribe; the connection stays subscribed while it holds
/// another subscription to the object.
/// </summary>
public sealed class ObjectSubscription : IDisposable
{
    private readonly ReplicatedObject.Subscriber _subscriber;
    private bool _disposed;

    internal ObjectSubscription(ReplicatedObject.Subscriber subscriber) => _subscriber = subscriber;

    /// <summary>Gets the object.</summary>
    public ReplicatedObject Object => _subscriber.Object;

    /// <summary>Gets the subscribed connection.</summary>
    public NetworkConnection Connection => _subscriber.Connection;

    /// <summary>Gets whether the subscription ended: disposed, or its connection closed, or its object disposed.</summary>
    public bool IsRevoked => _disposed || _subscriber.Removed;

    /// <summary>Ends the subscription. Calling it again does nothing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_subscriber.Removed)
        {
            return;
        }

        _subscriber.Handles--;
        if (_subscriber.Handles == 0)
        {
            _subscriber.Object.Remove(_subscriber, notify: true);
        }
    }
}
