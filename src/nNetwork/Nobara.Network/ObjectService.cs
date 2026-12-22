// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The replicated objects of one context: <see cref="INetworkObjects"/>. On a
/// server, the objects, their subscribers, the changes of the frame, and the
/// settlements of intents; on a client, the objects held and the intents not
/// yet settled.
/// </summary>
/// <remarks>
/// <para>
/// Every message travels on <see cref="NetworkChannel.Messages"/>, reliable
/// and ordered. Records (a state, a change, an intent) are written by the
/// generated serialization, each from a byte boundary; those of a byte type
/// are their length (variable-length integer), then the bytes.
/// </para>
/// <list type="bullet">
/// <item><c>network.object_state</c>: the object (variable-length integer), its type (hash of its name, 32 bits), the number of changes (variable-length integer), the state, then the changes.</item>
/// <item><c>network.object_changes</c>: the object, the number of changes, then the changes.</item>
/// <item><c>network.object_end</c>: the object.</item>
/// <item><c>network.intent_settled</c>: the number of the request, and whether it was accepted.</item>
/// <item><c>network.object_frame</c>: nothing. It ends what a frame of the server sent to the connection.</item>
/// <item>A type of intent: the object, the number of the request (variable-length integers), then the intent.</item>
/// </list>
/// <para>
/// A state whose changes exceed one message, or the changes of a frame that
/// exceed one, continue in the next change messages.
/// </para>
/// </remarks>
internal sealed partial class ObjectService : INetworkObjects
{
    /// <summary>The name of the state message.</summary>
    public const string StateName = "network.object_state";

    /// <summary>The name of the change message.</summary>
    public const string ChangesName = "network.object_changes";

    /// <summary>The name of the end message.</summary>
    public const string EndName = "network.object_end";

    /// <summary>The name of the settlement message.</summary>
    public const string SettledName = "network.intent_settled";

    /// <summary>The name of the message that ends a frame.</summary>
    public const string FrameName = "network.object_frame";

    /// <summary>The most records in one message, whatever their size.</summary>
    public const int MaxRecordsPerMessage = 65_536;

    // The object, its type, and the number of changes.
    private const int StateHeaderMaxSize = 5 + 4 + 5;

    // The object and the number of changes, or the object and the request.
    private const int HeaderMaxSize = 5 + 5;

    private readonly NetworkService _network;
    private readonly bool _isServer;
    private readonly List<ReplicatedObjectType> _types = [];
    private readonly Dictionary<uint, ReplicatedObjectType> _typesById = [];
    private readonly Dictionary<string, ReplicatedObjectType> _typesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, ReplicatedObject> _objects = [];
    private readonly List<ReplicatedObject> _dirty = [];
    private readonly Dictionary<NetworkConnection, List<ReplicatedObject.Subscriber>> _byConnection = [];
    private readonly List<Settlement> _settlements = [];

    // The connections that something was queued for since the last frame.
    private readonly HashSet<NetworkConnection> _told = [];
    private readonly Dictionary<uint, ReplicatedObjectType> _held = [];
    private readonly Dictionary<uint, PendingIntent> _pending = [];
    private readonly List<KeyValuePair<uint, ReplicatedObjectType>> _releasing = [];
    private readonly ChangeLog _initialState = new();
    private readonly ChangeLog _initialChanges = new();
    private readonly byte[] _message = new byte[NetworkChannels.MaxReliableMessageSize];
    private ByteMessageType? _stateType;
    private ByteMessageType? _changesType;
    private MessageType<ObjectEnd>? _endType;
    private MessageType<IntentSettlement>? _settledType;
    private ByteMessageType? _frameType;
    private uint _nextId;
    private uint _nextRequest;
    private bool _writing;

    public ObjectService(NetworkService network, bool isServer)
    {
        _network = network;
        _isServer = isServer;
    }

    public IReadOnlyList<ReplicatedObjectType> Types => _types;

    public int Count => _isServer ? _objects.Count : _held.Count;

    /// <summary>Gets the subscriptions on a server, one per subscribed connection and object.</summary>
    public int SubscriptionCount
    {
        get
        {
            int count = 0;
            foreach (List<ReplicatedObject.Subscriber> subscribers in _byConnection.Values)
            {
                count += subscribers.Count;
            }

            return count;
        }
    }

    /// <summary>Gets the intents of a client not yet settled.</summary>
    public int PendingIntentCount => _pending.Count;

    /// <summary>Declares the messages of the objects, at initialization.</summary>
    public void Configure()
    {
        ModuleContext context = _network.Context;
        _stateType = _network.DeclareBytes(StateName, NetworkChannel.Messages, MessageDirection.ServerToClient, NetworkChannels.MaxReliableMessageSize, MessageRate.Unlimited);
        _changesType = _network.DeclareBytes(ChangesName, NetworkChannel.Messages, MessageDirection.ServerToClient, NetworkChannels.MaxReliableMessageSize, MessageRate.Unlimited);
        _endType = _network.Declare<ObjectEnd>(EndName, NetworkChannel.Messages, MessageDirection.ServerToClient, MessageRate.Unlimited);
        _settledType = _network.Declare<IntentSettlement>(SettledName, NetworkChannel.Messages, MessageDirection.ServerToClient, MessageRate.Unlimited);
        _frameType = _network.DeclareBytes(FrameName, NetworkChannel.Messages, MessageDirection.ServerToClient, 1, MessageRate.Unlimited);
        if (!_isServer)
        {
            _network.Subscribe(context, _frameType, (NetworkConnection _, ReadOnlySpan<byte> _) => EndFrame());
            _network.Subscribe(context, _stateType, ReceiveState);
            _network.Subscribe(context, _changesType, ReceiveChanges);
            _network.Subscribe(context, _endType, ReceiveEnd);
            _network.Subscribe(context, _settledType, ReceiveSettlement);
        }
    }

    public ReplicatedObjectType<TState, TChange> Declare<TState, TChange>(string name)
        where TState : unmanaged, INetSerializable<TState>
        where TChange : unmanaged, INetSerializable<TChange>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var type = new ReplicatedObjectType<TState, TChange>(name, _types.Count);
        if (StateHeaderMaxSize + ReplicatedObjectType<TState, TChange>.MaxStateSize > NetworkChannels.MaxReliableMessageSize)
        {
            throw new ArgumentException($"The state of the type of object '{name}' takes up to {ReplicatedObjectType<TState, TChange>.MaxStateSize} bytes, more than a reliable message carries.", nameof(TState));
        }

        if (HeaderMaxSize + type.MaxChangeSize > NetworkChannels.MaxReliableMessageSize)
        {
            throw new ArgumentException($"A change of the type of object '{name}' takes up to {type.MaxChangeSize} bytes, more than a reliable message carries.", nameof(TChange));
        }

        Add(type);
        return type;
    }

    public ObjectIntentType<TIntent> DeclareIntent<TIntent>(ReplicatedObjectType objectType, string name, MessageRate? rate = null)
        where TIntent : unmanaged, INetSerializable<TIntent>
    {
        ArgumentNullException.ThrowIfNull(objectType);
        RequireOwn(objectType);
        int size = ObjectIntentType<TIntent>.MaxIntentSize;
        if (HeaderMaxSize + size > NetworkChannels.MaxReliableMessageSize)
        {
            throw new ArgumentException($"The intent '{name}' takes up to {size} bytes, more than a reliable message carries.", nameof(TIntent));
        }

        ByteMessageType message = _network.DeclareBytes(name, NetworkChannel.Messages, MessageDirection.ClientToServer, HeaderMaxSize + size, rate);
        var type = new ObjectIntentType<TIntent>(objectType, message);
        if (_isServer)
        {
            _network.Subscribe(_network.Context, message, (NetworkConnection sender, ReadOnlySpan<byte> payload) => ReceiveIntent(type, sender, payload));
            message.Rejected = RefuseRejected;
        }

        return type;
    }

    public ReplicatedObject<TState, TChange> Create<TState, TChange>(ModuleContext owner, ReplicatedObjectType<TState, TChange> type, InitialStateWriter<TState, TChange> writeState)
        where TState : unmanaged, INetSerializable<TState>
        where TChange : unmanaged, INetSerializable<TChange>
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(writeState);
        RequireOwn(type);
        if (!_isServer)
        {
            throw new InvalidOperationException("Only a server creates replicated objects; a client receives them.");
        }

        var created = new ReplicatedObject<TState, TChange>(this, NextId(), type, owner, writeState);
        _objects.Add(created.Id.Value, created);
        return created;
    }

    public NetworkSubscription HandleIntents<TIntent>(ModuleContext module, ObjectIntentType<TIntent> type, IntentHandler<TIntent> handler)
        where TIntent : unmanaged, INetSerializable<TIntent>
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(handler);
        RequireOwn(type);
        if (!_isServer)
        {
            throw new InvalidOperationException("Only a server handles intents; a client sends them.");
        }

        return type.SetHandler(module, handler);
    }

    public NetworkSubscription Receive<TState, TChange>(ModuleContext module, ReplicatedObjectType<TState, TChange> type, IReplicatedObjectReceiver<TState, TChange> receiver)
        where TState : unmanaged, INetSerializable<TState>
        where TChange : unmanaged, INetSerializable<TChange>
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(receiver);
        RequireOwn(type);
        if (_isServer)
        {
            throw new InvalidOperationException("Only a client receives replicated objects; a server creates them.");
        }

        return type.SetReceiver(module, receiver);
    }

    public bool IsHeld(ReplicatedObjectId id) => _held.ContainsKey(id.Value);

    [HotPath]
    public uint SendIntent<TIntent>(ObjectIntentType<TIntent> type, ReplicatedObjectId target, in TIntent intent)
        where TIntent : unmanaged, INetSerializable<TIntent>
    {
        ArgumentNullException.ThrowIfNull(type);
        RequireOwn(type);
        if (_isServer)
        {
            throw new InvalidOperationException("Only a client sends intents; a server handles them.");
        }

        if (!CanSend(type, target))
        {
            return 0;
        }

        var writer = new BitWriter(_message);
        uint request = WriteIntentHeader(ref writer, target);
        NetSerializer.Write(ref writer, in intent);
        if (writer.HasError)
        {
            throw new ArgumentException($"A field of the intent '{type.Name}' holds a value that its encoding cannot carry, such as a value out of its range or a float that is not finite.", nameof(intent));
        }

        SendIntent(type, target, request, writer.BytesWritten);
        return request;
    }

    /// <summary>Sends the changes of the frame, then the settlements of the intents, then the end of the frame to each connection told anything.</summary>
    [HotPath]
    public void Flush()
    {
        for (int i = 0; i < _dirty.Count; i++)
        {
            ReplicatedObject changed = _dirty[i];
            changed.IsDirty = false;
            if (!changed.IsDisposed)
            {
                SendPending(changed);
            }

            changed.Pending.Clear();
        }

        _dirty.Clear();
        for (int i = 0; i < _settlements.Count; i++)
        {
            Settlement settlement = _settlements[i];
            _network.Send(settlement.Connection, _settledType!, new IntentSettlement { Request = settlement.Request, Accepted = settlement.Accepted });
            _told.Add(settlement.Connection);
        }

        _settlements.Clear();
        foreach (NetworkConnection connection in _told)
        {
            _network.Send(connection, _frameType!, ReadOnlySpan<byte>.Empty);
        }

        _told.Clear();
    }

    /// <summary>A connection closed: on a server, its subscriptions end without a message; on a client, every object is released.</summary>
    public void OnClosed(NetworkConnection connection)
    {
        if (!_isServer)
        {
            ReleaseAll();
            return;
        }

        _told.Remove(connection);
        if (_byConnection.Remove(connection, out List<ReplicatedObject.Subscriber>? subscribers))
        {
            foreach (ReplicatedObject.Subscriber subscriber in subscribers)
            {
                subscriber.Object.Remove(subscriber, notify: false);
            }
        }
    }

    /// <summary>The session of the world ended: a server disposes its objects, a client releases what it holds.</summary>
    public void OnSessionEnded()
    {
        if (!_isServer)
        {
            ReleaseAll();
            return;
        }

        foreach (ReplicatedObject alive in _objects.Values.ToArray())
        {
            alive.Dispose();
        }

        // The ends of the objects are queued: _told keeps their connections until the frame ends.
        _dirty.Clear();
        _settlements.Clear();
        _byConnection.Clear();
        _nextId = 0;
    }

    /// <summary>Checks that a connection may subscribe to an object.</summary>
    internal void RequireSubscriber(NetworkConnection connection)
    {
        if (!_isServer)
        {
            throw new InvalidOperationException("Only a server subscribes connections to objects.");
        }

        if (connection.State != ConnectionState.Connected || !_network.Connections.Contains(connection))
        {
            throw new InvalidOperationException($"The connection {connection} is not a connected client of this server.");
        }
    }

    internal void Track(ReplicatedObject.Subscriber subscriber)
    {
        if (!_byConnection.TryGetValue(subscriber.Connection, out List<ReplicatedObject.Subscriber>? subscribers))
        {
            subscribers = [];
            _byConnection.Add(subscriber.Connection, subscribers);
        }

        subscribers.Add(subscriber);
    }

    internal void Untrack(ReplicatedObject.Subscriber subscriber)
    {
        if (_byConnection.TryGetValue(subscriber.Connection, out List<ReplicatedObject.Subscriber>? subscribers))
        {
            subscribers.Remove(subscriber);
            if (subscribers.Count == 0)
            {
                _byConnection.Remove(subscriber.Connection);
            }
        }
    }

    internal void SendEnd(NetworkConnection connection, ReplicatedObjectId id)
    {
        _network.Send(connection, _endType!, new ObjectEnd { Object = id.Value });
        _told.Add(connection);
    }

    internal void Forget(ReplicatedObject disposed) => _objects.Remove(disposed.Id.Value);

    [HotPath]
    internal void MarkDirty(ReplicatedObject changed) => _dirty.Add(changed);

    /// <summary>Writes the initial state of an object, and queues it for a new subscriber.</summary>
    internal void SendInitialState<TState, TChange>(ReplicatedObject<TState, TChange> target, NetworkConnection connection, InitialStateWriter<TState, TChange> writeState)
        where TState : unmanaged, INetSerializable<TState>
        where TChange : unmanaged, INetSerializable<TChange>
    {
        BeginInitialState(target);
        try
        {
            TState state = writeState(target, new InitialChanges<TChange>(_initialChanges));
            _initialState.Append(in state);
            SendInitialState(target, connection);
        }
        finally
        {
            EndInitialState();
        }
    }

    /// <summary>Queues the initial state just written for a new subscriber: the state first, with the changes that fit in its message.</summary>
    private void SendInitialState(ReplicatedObject target, NetworkConnection connection)
    {
        int count = Fit(_initialChanges, 0, _initialChanges.Count, StateHeaderMaxSize + _initialState.Length);
        var writer = new BitWriter(_message);
        writer.WriteVarUInt32(target.Id.Value);
        writer.WriteUInt32(target.Type.Id);
        writer.WriteVarUInt32((uint)count);
        writer.WriteBytes(_initialState.Records(0, 1));
        writer.WriteBytes(_initialChanges.Records(0, count));
        _network.Send(connection, _stateType!, _message.AsSpan(0, writer.BytesWritten));
        _told.Add(connection);
        SendRecords(connection, null, target.Id, _initialChanges, count, _initialChanges.Count);
    }

    private void BeginInitialState(ReplicatedObject target)
    {
        if (_writing)
        {
            throw new InvalidOperationException($"A writer of an initial state subscribed a connection to {target}; subscribe after the writer returns.");
        }

        _writing = true;
        _initialState.Clear();
        _initialChanges.Clear();
    }

    private void EndInitialState()
    {
        _writing = false;
        _initialState.Clear();
        _initialChanges.Clear();
    }

    /// <summary>Sends the changes of a frame to the subscribers of an object: written once for those that hold the object since an earlier frame.</summary>
    [HotPath]
    private void SendPending(ReplicatedObject changed)
    {
        ChangeLog log = changed.Pending;
        List<ReplicatedObject.Subscriber> subscribers = changed.SubscriberList;
        SendRecords(null, subscribers, changed.Id, log, 0, log.Count);
        for (int i = 0; i < subscribers.Count; i++)
        {
            ReplicatedObject.Subscriber subscriber = subscribers[i];
            if (subscriber.StartRecord > 0)
            {
                // A new subscriber of the frame: its state holds the changes before it.
                SendRecords(subscriber.Connection, null, changed.Id, log, subscriber.StartRecord, log.Count);
                subscriber.StartRecord = 0;
            }
        }
    }

    /// <summary>Queues records <paramref name="from"/> to <paramref name="to"/> in change messages, for one connection or for the subscribers that start at the first record.</summary>
    [HotPath]
    private void SendRecords(NetworkConnection? connection, List<ReplicatedObject.Subscriber>? subscribers, ReplicatedObjectId id, ChangeLog log, int from, int to)
    {
        while (from < to)
        {
            int count = Fit(log, from, to, HeaderMaxSize);
            var writer = new BitWriter(_message);
            writer.WriteVarUInt32(id.Value);
            writer.WriteVarUInt32((uint)count);
            writer.WriteBytes(log.Records(from, from + count));
            ReadOnlySpan<byte> payload = _message.AsSpan(0, writer.BytesWritten);
            if (connection is not null)
            {
                _network.Send(connection, _changesType!, payload);
                _told.Add(connection);
            }
            else
            {
                for (int i = 0; i < subscribers!.Count; i++)
                {
                    if (subscribers[i].StartRecord == 0)
                    {
                        _network.Send(subscribers[i].Connection, _changesType!, payload);
                        _told.Add(subscribers[i].Connection);
                    }
                }
            }

            from += count;
        }
    }

    /// <summary>Counts the records from <paramref name="from"/> that fit in one message after a header.</summary>
    [HotPath]
    private static int Fit(ChangeLog log, int from, int to, int header)
    {
        int room = NetworkChannels.MaxReliableMessageSize - header;
        int count = 0;
        int start = log.StartOf(from);
        while (from + count < to && count < MaxRecordsPerMessage && log.EndOf(from + count) - start <= room)
        {
            count++;
        }

        return count;
    }

    /// <summary>Validates an intent of a client, hands it to the handler of its type, and queues the settlement.</summary>
    [HotPath]
    private void ReceiveIntent<TIntent>(ObjectIntentType<TIntent> type, NetworkConnection sender, ReadOnlySpan<byte> payload)
        where TIntent : unmanaged, INetSerializable<TIntent>
    {
        var reader = new BitReader(payload);
        uint id = reader.ReadVarUInt32();
        uint request = reader.ReadVarUInt32();
        int header = reader.BitPosition / 8;
        if (reader.HasError || id == 0 || request == 0
            || !ChangeLog.TryRead(payload[header..], out TIntent intent, out int size) || header + size != payload.Length
            || (_objects.TryGetValue(id, out ReplicatedObject? target) && !ReferenceEquals(target.Type, type.ObjectType)))
        {
            _network.RejectPayload(sender, type.Message, Rejection.Malformed);
            RefuseRejected(sender, payload);
            return;
        }

        bool accepted = false;
        if (target is not null && target.IsSubscribed(sender) && type.Handler is { IsCallable: true } handler)
        {
            try
            {
                accepted = handler.Callback(sender, target, in intent);
            }
            catch (Exception exception)
            {
                handler.Module.ReportFault(exception);
                accepted = false;
            }
        }

        // An intent on an object the client no longer holds is refused: it may have crossed the end.
        _settlements.Add(new Settlement(sender, request, accepted));
    }

    /// <summary>Refuses a rejected intent whose request number reads, so that its client hears an answer to each intent it sent.</summary>
    [HotPath]
    private void RefuseRejected(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        reader.ReadVarUInt32();
        uint request = reader.ReadVarUInt32();
        if (!reader.HasError && request != 0)
        {
            _settlements.Add(new Settlement(sender, request, false));
        }
    }

    private void ReceiveState(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        uint id = reader.ReadVarUInt32();
        uint typeId = reader.ReadUInt32();
        uint count = reader.ReadVarUInt32();
        ReadOnlySpan<byte> records = payload[(reader.BitPosition / 8)..];
        if (reader.HasError || id == 0 || count > MaxRecordsPerMessage || _held.ContainsKey(id)
            || !_typesById.TryGetValue(typeId, out ReplicatedObjectType? type) || !type.CheckState(records, (int)count))
        {
            _network.RejectPayload(sender, _stateType!, Rejection.Malformed);
            return;
        }

        _held.Add(id, type);
        type.DeliverState(new ReplicatedObjectId(id), records, (int)count);
    }

    [HotPath]
    private void ReceiveChanges(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        uint id = reader.ReadVarUInt32();
        uint count = reader.ReadVarUInt32();
        ReadOnlySpan<byte> records = payload[(reader.BitPosition / 8)..];
        if (reader.HasError || count > MaxRecordsPerMessage
            || !_held.TryGetValue(id, out ReplicatedObjectType? type) || !type.CheckChanges(records, (int)count))
        {
            _network.RejectPayload(sender, _changesType!, Rejection.Malformed);
            return;
        }

        type.DeliverChanges(new ReplicatedObjectId(id), records, (int)count);
    }

    private void ReceiveEnd(NetworkConnection sender, in ObjectEnd message)
    {
        if (!_held.Remove(message.Object, out ReplicatedObjectType? type))
        {
            _network.RejectPayload(sender, _endType!, Rejection.Malformed);
            return;
        }

        type.Release(new ReplicatedObjectId(message.Object));
    }

    [HotPath]
    private void ReceiveSettlement(NetworkConnection sender, in IntentSettlement message)
    {
        if (!_pending.Remove(message.Request, out PendingIntent pending))
        {
            _network.RejectPayload(sender, _settledType!, Rejection.Malformed);
            return;
        }

        pending.Type.Settle(pending.Target, message.Request, message.Accepted);
    }

    /// <summary>Releases every object a client holds, and forgets its intents.</summary>
    private void ReleaseAll()
    {
        _pending.Clear();
        _releasing.AddRange(_held);
        _held.Clear();
        foreach (KeyValuePair<uint, ReplicatedObjectType> released in _releasing)
        {
            released.Value.Release(new ReplicatedObjectId(released.Key));
        }

        _releasing.Clear();
        EndFrame();
    }

    /// <summary>Tells every receiver that it heard a whole frame.</summary>
    [HotPath]
    private void EndFrame()
    {
        for (int i = 0; i < _types.Count; i++)
        {
            _types[i].EndFrame();
        }
    }

    private void Add(ReplicatedObjectType type)
    {
        if (_typesByName.ContainsKey(type.Name))
        {
            throw new InvalidOperationException($"The type of object '{type.Name}' is declared already.");
        }

        if (_typesById.TryGetValue(type.Id, out ReplicatedObjectType? clash))
        {
            throw new InvalidOperationException($"The types of objects '{type.Name}' and '{clash.Name}' have the same hash; rename one of them.");
        }

        _types.Add(type);
        _typesById.Add(type.Id, type);
        _typesByName.Add(type.Name, type);
    }

    private ReplicatedObjectId NextId()
    {
        do
        {
            _nextId++;
        }
        while (_nextId == 0 || _objects.ContainsKey(_nextId));

        return new ReplicatedObjectId(_nextId);
    }

    /// <summary>Tells whether an intent may leave: the client holds its target, and is connected.</summary>
    [HotPath]
    private bool CanSend(ObjectIntentType type, ReplicatedObjectId target)
    {
        if (!_held.TryGetValue(target.Value, out ReplicatedObjectType? held))
        {
            return false;
        }

        if (!ReferenceEquals(held, type.ObjectType))
        {
            throw new ArgumentException($"The intent '{type.Name}' targets objects of type '{type.ObjectType.Name}', and {target} is of type '{held.Name}'.", nameof(target));
        }

        IReadOnlyList<NetworkConnection> connections = _network.Connections;
        return connections.Count > 0 && connections[0].State == ConnectionState.Connected;
    }

    /// <summary>Writes the target and the next request number, taken once the intent is sent.</summary>
    [HotPath]
    private uint WriteIntentHeader(ref BitWriter writer, ReplicatedObjectId target)
    {
        uint request = _nextRequest + 1;
        if (request == 0)
        {
            request = 1;
        }

        writer.WriteVarUInt32(target.Value);
        writer.WriteVarUInt32(request);
        return request;
    }

    [HotPath]
    private void SendIntent(ObjectIntentType type, ReplicatedObjectId target, uint request, int size)
    {
        _network.Send(_network.Connections[0], type.Message, _message.AsSpan(0, size));
        _nextRequest = request;
        _pending[request] = new PendingIntent(target, type.ObjectType);
    }

    [HotPath]
    private void RequireOwn(ReplicatedObjectType type)
    {
        if (type.Index >= _types.Count || !ReferenceEquals(_types[type.Index], type))
        {
            throw new ArgumentException($"The type of object '{type.Name}' was declared in another context.", nameof(type));
        }
    }

    [HotPath]
    private void RequireOwn(ObjectIntentType type)
    {
        RequireOwn(type.ObjectType);
        IReadOnlyList<MessageType> messages = _network.MessageTypes;
        if (type.Message.Index >= messages.Count || !ReferenceEquals(messages[type.Message.Index], type.Message))
        {
            throw new ArgumentException($"The type of intent '{type.Name}' was declared in another context.", nameof(type));
        }
    }

    [HotPath]
    private readonly record struct Settlement(NetworkConnection Connection, uint Request, bool Accepted);

    [HotPath]
    private readonly record struct PendingIntent(ReplicatedObjectId Target, ReplicatedObjectType Type);
}

/// <summary>Records written one after the other, each from a byte boundary: the changes of an object, or an initial state.</summary>
internal sealed class ChangeLog
{
    private byte[] _bytes = new byte[256];
    private int[] _ends = new int[16];

    /// <summary>Gets the number of records.</summary>
    public int Count
    {
        [HotPath]
        get;
        private set;
    }

    /// <summary>Gets the bytes of every record.</summary>
    public int Length
    {
        [HotPath]
        get => Count == 0 ? 0 : _ends[Count - 1];
    }

    /// <summary>Reads a record: a value written by the generated serialization, then zero bits up to the next byte boundary.</summary>
    /// <param name="bytes">The bytes from the record on.</param>
    /// <param name="value">The value read.</param>
    /// <param name="size">The bytes of the record.</param>
    /// <returns><see langword="false"/> when the record is malformed.</returns>
    [HotPath]
    public static bool TryRead<T>(ReadOnlySpan<byte> bytes, out T value, out int size)
        where T : unmanaged, INetSerializable<T>
    {
        var reader = new BitReader(bytes);
        bool read = NetSerializer.Read(ref reader, out value);
        int padding = (8 - (reader.BitPosition & 7)) & 7;
        if (read && padding > 0 && reader.ReadBits(padding) != 0)
        {
            reader.Fail();
        }

        size = reader.BitPosition / 8;
        return read && !reader.HasError;
    }

    /// <summary>Reads a record of a byte type: its length, then its bytes.</summary>
    /// <param name="bytes">The bytes from the record on.</param>
    /// <param name="max">The most bytes the record may hold.</param>
    /// <param name="value">The bytes of the record, without the length.</param>
    /// <param name="size">The bytes of the record, with the length.</param>
    /// <returns><see langword="false"/> when the record is malformed.</returns>
    [HotPath]
    public static bool TryReadBytes(ReadOnlySpan<byte> bytes, int max, out ReadOnlySpan<byte> value, out int size)
    {
        var reader = new BitReader(bytes);
        uint length = reader.ReadVarUInt32();
        int start = reader.BitPosition / 8;
        if (reader.HasError || length > (uint)max || length > (uint)(bytes.Length - start))
        {
            value = default;
            size = 0;
            return false;
        }

        value = bytes.Slice(start, (int)length);
        size = start + (int)length;
        return true;
    }

    /// <summary>Gets the offset where a record starts.</summary>
    [HotPath]
    public int StartOf(int record) => record == 0 ? 0 : _ends[record - 1];

    /// <summary>Gets the offset where a record ends.</summary>
    [HotPath]
    public int EndOf(int record) => _ends[record];

    /// <summary>Gets the bytes of records <paramref name="from"/> to <paramref name="to"/>, the last excluded.</summary>
    [HotPath]
    public ReadOnlySpan<byte> Records(int from, int to) => _bytes.AsSpan(StartOf(from), StartOf(to) - StartOf(from));

    /// <summary>Writes a record.</summary>
    /// <exception cref="ArgumentException">A field holds a value that its encoding cannot carry.</exception>
    [HotPath]
    public void Append<T>(in T value)
        where T : unmanaged, INetSerializable<T>
    {
        int start = Reserve((NetSerializer.MaxBitCount<T>() + 7) / 8);
        var writer = new BitWriter(_bytes.AsSpan(start));
        NetSerializer.Write(ref writer, in value);
        if (writer.HasError || !writer.AlignToByte())
        {
            throw new ArgumentException($"A field of the {typeof(T).Name} holds a value that its encoding cannot carry, such as a value out of its range or a float that is not finite.", nameof(value));
        }

        _ends[Count] = start + writer.BytesWritten;
        Count++;
    }

    /// <summary>Writes a record of a byte type: its length, then its bytes.</summary>
    [HotPath]
    public void AppendBytes(ReadOnlySpan<byte> value)
    {
        int start = Reserve(ReplicatedByteObjectType.LengthMaxSize + value.Length);
        var writer = new BitWriter(_bytes.AsSpan(start));
        writer.WriteVarUInt32((uint)value.Length);
        writer.WriteBytes(value);
        _ends[Count] = start + writer.BytesWritten;
        Count++;
    }

    /// <summary>Removes every record; the buffers are kept.</summary>
    [HotPath]
    public void Clear() => Count = 0;

    /// <summary>Makes room for one more record.</summary>
    /// <returns>Where it starts.</returns>
    [HotPath]
    private int Reserve(int largest)
    {
        int start = Length;
        if (_bytes.Length - start < largest)
        {
            Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, start + largest));
        }

        if (Count == _ends.Length)
        {
            Array.Resize(ref _ends, _ends.Length * 2);
        }

        return start;
    }
}

/// <summary>The end of a subscription, sent to the client.</summary>
[NetSerializable]
internal partial struct ObjectEnd
{
    /// <summary>The object.</summary>
    [NetVarInt]
    public uint Object;
}

/// <summary>The settlement of an intent, sent to its client after the changes of the frame.</summary>
[NetSerializable]
internal partial struct IntentSettlement
{
    /// <summary>The number of the request.</summary>
    [NetVarInt]
    public uint Request;

    /// <summary>Whether the server accepted the intent.</summary>
    public bool Accepted;
}
