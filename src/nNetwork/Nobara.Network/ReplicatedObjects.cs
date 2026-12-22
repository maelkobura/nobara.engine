// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The identifier of a replicated object, given by the server and valid for
/// the session of its world: an identifier is not reused before the next
/// session.
/// </summary>
public readonly struct ReplicatedObjectId : IEquatable<ReplicatedObjectId>
{
    /// <summary>Initializes an identifier.</summary>
    /// <param name="value">The value; 0 is no object.</param>
    [HotPath]
    public ReplicatedObjectId(uint value) => Value = value;

    /// <summary>Gets the identifier of no object.</summary>
    public static ReplicatedObjectId None => default;

    /// <summary>Gets the value; 0 is no object.</summary>
    public uint Value
    {
        [HotPath]
        get;
    }

    /// <summary>Gets whether this is no object.</summary>
    public bool IsNone => Value == 0;

    /// <summary>Compares two identifiers.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool operator ==(ReplicatedObjectId left, ReplicatedObjectId right) => left.Value == right.Value;

    /// <summary>Compares two identifiers.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether they differ.</returns>
    public static bool operator !=(ReplicatedObjectId left, ReplicatedObjectId right) => left.Value != right.Value;

    /// <inheritdoc/>
    public bool Equals(ReplicatedObjectId other) => Value == other.Value;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ReplicatedObjectId other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => (int)Value;

    /// <inheritdoc/>
    public override string ToString() => "object " + Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// The replicated objects of a context: objects outside the ECS, such as an
/// inventory, a quest, or a group, that a server sends to the connections
/// that subscribe to them. Resolve it through <see cref="INetwork.Objects"/>.
/// </summary>
/// <remarks>
/// <para>
/// A module declares a type of object on both sides, with two structs marked
/// <c>[NetSerializable]</c>: a state, sent once to each new subscriber, and a
/// change, sent after it. The server creates objects of the type, adds and
/// removes their subscribers, and publishes their changes; each subscriber
/// receives the initial state, then every change published after it, in
/// order, on the channel <see cref="NetworkChannel.Messages"/>. A client hears
/// all of it through the receiver of the type.
/// </para>
/// <para>
/// A client never changes an object: it sends intents, which the handler of
/// their type validates on the server. The server answers each intent with
/// a settlement, accepted or refused, sent after the changes of the frame.
/// </para>
/// <para>Call every member on the loop thread of the context.</para>
/// </remarks>
public interface INetworkObjects
{
    /// <summary>Gets the types of objects declared in the context, in the order of their declaration.</summary>
    IReadOnlyList<ReplicatedObjectType> Types { get; }

    /// <summary>Gets the number of objects: alive on a server, held on a client.</summary>
    int Count { get; }

    /// <summary>
    /// Declares a type of replicated object. Client and server declare the
    /// same types, with the same arguments, at initialization.
    /// </summary>
    /// <typeparam name="TState">A struct marked <c>[NetSerializable]</c>: what a new subscriber receives before the changes, such as the layout and the version of an inventory.</typeparam>
    /// <typeparam name="TChange">A struct marked <c>[NetSerializable]</c>: one change of an object, such as the new content of one slot.</typeparam>
    /// <param name="name">A name unique among the types of objects of the distribution, prefixed with the short name of the module, such as <c>example.quest</c>.</param>
    /// <returns>The type.</returns>
    /// <exception cref="InvalidOperationException">A type of the same name, or of the same hash, is declared already.</exception>
    /// <exception cref="ArgumentException">The name is empty, or a state or a change takes more than a reliable message carries.</exception>
    ReplicatedObjectType<TState, TChange> Declare<TState, TChange>(string name)
        where TState : unmanaged, INetSerializable<TState>
        where TChange : unmanaged, INetSerializable<TChange>;

    /// <summary>
    /// Declares a type of intent on a type of object: what a client asks the
    /// server to do to an object. A type of object may have several types of
    /// intents. Client and server declare the same ones.
    /// </summary>
    /// <typeparam name="TIntent">A struct marked <c>[NetSerializable]</c>, such as the move of a stack from one slot to another.</typeparam>
    /// <param name="objectType">The type of the objects the intent targets.</param>
    /// <param name="name">A name unique in the distribution among the message types, since each type of intent is one, prefixed with the short name of the module, such as <c>example.quest_abandon</c>.</param>
    /// <param name="rate">The rate a server accepts from one connection; <see cref="MessageRate.Default"/> when <see langword="null"/>.</param>
    /// <returns>The type of intent.</returns>
    /// <exception cref="InvalidOperationException">A message type of the same name, or of the same hash, is declared already.</exception>
    /// <exception cref="ArgumentException">The name is empty, the rate is invalid, <paramref name="objectType"/> was declared in another context, or an intent takes more than a reliable message carries.</exception>
    ObjectIntentType<TIntent> DeclareIntent<TIntent>(ReplicatedObjectType objectType, string name, MessageRate? rate = null)
        where TIntent : unmanaged, INetSerializable<TIntent>;

    /// <summary>
    /// Declares a type of replicated object whose state and changes are
    /// opaque blocks of bytes, which the module writes and reads itself, for
    /// content whose size varies. It shares the names and the rules of the
    /// typed ones.
    /// </summary>
    /// <param name="name">A name unique among the types of objects of the distribution, prefixed with the short name of the module, such as <c>example.shelf</c>.</param>
    /// <param name="maxStateSize">The largest state in bytes, at least 1.</param>
    /// <param name="maxChangeSize">The largest change in bytes, at least 1.</param>
    /// <returns>The type.</returns>
    /// <exception cref="InvalidOperationException">A type of the same name, or of the same hash, is declared already.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is below 1.</exception>
    /// <exception cref="ArgumentException">The name is empty, or a state or a change takes more than a reliable message carries, less a few bytes of header.</exception>
    ReplicatedByteObjectType DeclareBytes(string name, int maxStateSize, int maxChangeSize);

    /// <summary>
    /// Declares a type of intent whose intents are opaque blocks of bytes, on
    /// a type of object of either form. Client and server declare the same
    /// ones.
    /// </summary>
    /// <param name="objectType">The type of the objects the intent targets.</param>
    /// <param name="name">A name unique in the distribution among the message types, prefixed with the short name of the module.</param>
    /// <param name="maxSize">The largest intent in bytes, at least 1. A server rejects a longer one.</param>
    /// <param name="rate">The rate a server accepts from one connection; <see cref="MessageRate.Default"/> when <see langword="null"/>.</param>
    /// <returns>The type of intent.</returns>
    /// <exception cref="InvalidOperationException">A message type of the same name, or of the same hash, is declared already.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxSize"/> is below 1.</exception>
    /// <exception cref="ArgumentException">The name is empty, the rate is invalid, <paramref name="objectType"/> was declared in another context, or an intent takes more than a reliable message carries.</exception>
    ByteObjectIntentType DeclareByteIntent(ReplicatedObjectType objectType, string name, int maxSize, MessageRate? rate = null);

    /// <summary>Creates an object on a server, without subscribers.</summary>
    /// <typeparam name="TState">The state of the type.</typeparam>
    /// <typeparam name="TChange">The change of the type.</typeparam>
    /// <param name="owner">The module that owns the object.</param>
    /// <param name="type">The type of the object.</param>
    /// <param name="writeState">Writes the initial state for a new subscriber, when it subscribes.</param>
    /// <returns>The object, with a new identifier.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    /// <remarks>The objects still alive when the session of the world ends are disposed by nNetwork.</remarks>
    ReplicatedObject<TState, TChange> Create<TState, TChange>(ModuleContext owner, ReplicatedObjectType<TState, TChange> type, InitialStateWriter<TState, TChange> writeState)
        where TState : unmanaged, INetSerializable<TState>
        where TChange : unmanaged, INetSerializable<TChange>;

    /// <summary>Creates a byte object on a server, without subscribers.</summary>
    /// <param name="owner">The module that owns the object.</param>
    /// <param name="type">The type of the object.</param>
    /// <param name="writeState">Writes the initial state for a new subscriber, when it subscribes.</param>
    /// <returns>The object, with a new identifier.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    /// <remarks>The objects still alive when the session of the world ends are disposed by nNetwork.</remarks>
    ReplicatedByteObject Create(ModuleContext owner, ReplicatedByteObjectType type, InitialByteStateWriter writeState);

    /// <summary>
    /// Sets the handler of a type of intent on a server: it validates each
    /// intent of a subscriber, and applies it by publishing changes. An
    /// intent without a handler is refused.
    /// </summary>
    /// <typeparam name="TIntent">The intent.</typeparam>
    /// <param name="module">The module that handles the intents: an exception of the handler is charged to it, and the intent is refused.</param>
    /// <param name="type">The type of intent.</param>
    /// <param name="handler">The handler.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or the type has a handler already.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    NetworkSubscription HandleIntents<TIntent>(ModuleContext module, ObjectIntentType<TIntent> type, IntentHandler<TIntent> handler)
        where TIntent : unmanaged, INetSerializable<TIntent>;

    /// <summary>Sets the handler of a type of byte intent on a server; an intent without a handler is refused.</summary>
    /// <param name="module">The module that handles the intents: an exception of the handler is charged to it, and the intent is refused.</param>
    /// <param name="type">The type of intent.</param>
    /// <param name="handler">The handler, which decodes the intent and checks it.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or the type has a handler already.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    NetworkSubscription HandleIntents(ModuleContext module, ByteObjectIntentType type, ByteIntentHandler handler);

    /// <summary>Sets the receiver of a type of object on a client: it hears the objects of the type that the server sends.</summary>
    /// <typeparam name="TState">The state of the type.</typeparam>
    /// <typeparam name="TChange">The change of the type.</typeparam>
    /// <param name="module">The receiving module: an exception of the receiver is charged to it.</param>
    /// <param name="type">The type.</param>
    /// <param name="receiver">The receiver. Without one, the client holds the objects of the type and drops what they carry.</param>
    /// <returns>The subscription; dispose it to remove the receiver.</returns>
    /// <exception cref="InvalidOperationException">The context is not a client, or the type has a receiver already.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    NetworkSubscription Receive<TState, TChange>(ModuleContext module, ReplicatedObjectType<TState, TChange> type, IReplicatedObjectReceiver<TState, TChange> receiver)
        where TState : unmanaged, INetSerializable<TState>
        where TChange : unmanaged, INetSerializable<TChange>;

    /// <summary>Sets the receiver of a type of byte object on a client.</summary>
    /// <param name="module">The receiving module: an exception of the receiver is charged to it.</param>
    /// <param name="type">The type.</param>
    /// <param name="receiver">The receiver. Without one, the client holds the objects of the type and drops what they carry.</param>
    /// <returns>The subscription; dispose it to remove the receiver.</returns>
    /// <exception cref="InvalidOperationException">The context is not a client, or the type has a receiver already.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context.</exception>
    NetworkSubscription Receive(ModuleContext module, ReplicatedByteObjectType type, IReplicatedByteObjectReceiver receiver);

    /// <summary>Gets whether a client holds an object: it received its state, and not yet its end.</summary>
    /// <param name="id">The object.</param>
    /// <returns><see langword="true"/> when the client holds it; always <see langword="false"/> on a server.</returns>
    bool IsHeld(ReplicatedObjectId id);

    /// <summary>
    /// Sends an intent on an object that the client holds, to its server.
    /// Nothing changes on the client: the server validates the intent,
    /// publishes the changes it makes, then settles it.
    /// </summary>
    /// <typeparam name="TIntent">The intent.</typeparam>
    /// <param name="type">The type of intent.</param>
    /// <param name="target">The object.</param>
    /// <param name="intent">The intent, written before the method returns.</param>
    /// <returns>The number of the request, which the settlement gives back; 0 when nothing was sent, because the client does not hold the object or is not connected.</returns>
    /// <exception cref="InvalidOperationException">The context is not a client.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context, <paramref name="target"/> is of another type than the one of the intent, or a field of the intent holds a value that its encoding cannot carry.</exception>
    /// <remarks>Allocation-free once the queues of the connection have grown to the traffic.</remarks>
    [HotPath]
    uint SendIntent<TIntent>(ObjectIntentType<TIntent> type, ReplicatedObjectId target, in TIntent intent)
        where TIntent : unmanaged, INetSerializable<TIntent>;

    /// <summary>Sends a byte intent on an object that the client holds, to its server, as the typed form does.</summary>
    /// <param name="type">The type of intent.</param>
    /// <param name="target">The object.</param>
    /// <param name="intent">The bytes, copied before the method returns.</param>
    /// <returns>The number of the request, which the settlement gives back; 0 when nothing was sent, because the client does not hold the object or is not connected.</returns>
    /// <exception cref="InvalidOperationException">The context is not a client.</exception>
    /// <exception cref="ArgumentException"><paramref name="type"/> was declared in another context, <paramref name="target"/> is of another type than the one of the intent, or the intent is longer than its type declares.</exception>
    /// <remarks>Allocation-free once the queues of the connection have grown to the traffic.</remarks>
    [HotPath]
    uint SendIntent(ByteObjectIntentType type, ReplicatedObjectId target, ReadOnlySpan<byte> intent);
}

/// <summary>Writes the initial state of an object for a new subscriber.</summary>
/// <typeparam name="TState">The state of the type.</typeparam>
/// <typeparam name="TChange">The change of the type.</typeparam>
/// <param name="target">The object.</param>
/// <param name="changes">Where to add the changes that follow the state, such as one per filled slot; none at all is fine.</param>
/// <returns>The state.</returns>
/// <remarks>
/// Called on the loop thread when a connection subscribes, inside
/// <see cref="ReplicatedObject.Subscribe"/>: an exception leaves that method,
/// and the connection is not subscribed. It does not publish changes of the
/// object, and does not subscribe a connection to any object, which throws
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public delegate TState InitialStateWriter<TState, TChange>(ReplicatedObject<TState, TChange> target, InitialChanges<TChange> changes)
    where TState : unmanaged, INetSerializable<TState>
    where TChange : unmanaged, INetSerializable<TChange>;

/// <summary>Validates and applies an intent of a client, on the server, in the phase <c>Input</c>.</summary>
/// <typeparam name="TIntent">The intent.</typeparam>
/// <param name="sender">The client, a subscriber of <paramref name="target"/>.</param>
/// <param name="target">The object, of the type of the intent.</param>
/// <param name="intent">The intent, decoded but not validated.</param>
/// <returns><see langword="true"/> when the intent is accepted, and applied; <see langword="false"/> when it is refused.</returns>
public delegate bool IntentHandler<TIntent>(NetworkConnection sender, ReplicatedObject target, in TIntent intent)
    where TIntent : unmanaged, INetSerializable<TIntent>;

/// <summary>
/// What a client hears of the objects of a type, on the loop thread, in the
/// phase <c>Input</c>.
/// </summary>
/// <typeparam name="TState">The state of the type.</typeparam>
/// <typeparam name="TChange">The change of the type.</typeparam>
public interface IReplicatedObjectReceiver<TState, TChange>
    where TState : unmanaged, INetSerializable<TState>
    where TChange : unmanaged, INetSerializable<TChange>
{
    /// <summary>The client subscribed to an object: its initial state, followed by its initial changes through <see cref="OnChanged"/>.</summary>
    /// <param name="id">The object.</param>
    /// <param name="state">The state.</param>
    void OnSubscribed(ReplicatedObjectId id, in TState state);

    /// <summary>A change of an object, in the order the server published them.</summary>
    /// <param name="id">The object.</param>
    /// <param name="change">The change.</param>
    [HotPath]
    void OnChanged(ReplicatedObjectId id, in TChange change);

    /// <summary>
    /// The client no longer holds an object: the server unsubscribed it, or
    /// the connection closed, or the session ended. Free what the object
    /// held; no change of it follows.
    /// </summary>
    /// <remarks>
    /// At the end of a session, nNetwork releases the objects after the
    /// handlers of <c>SessionEnded</c> of the modules that depend on it: a
    /// receiver that freed its state there hears objects it no longer knows.
    /// </remarks>
    /// <param name="id">The object.</param>
    void OnUnsubscribed(ReplicatedObjectId id);

    /// <summary>
    /// The server settled an intent on an object of the type, after the
    /// changes it made. It may come after <see cref="OnUnsubscribed"/>. An
    /// intent the server rejected, for its rate for example, is refused.
    /// </summary>
    /// <param name="id">The object the intent targeted.</param>
    /// <param name="request">The number <see cref="INetworkObjects.SendIntent{TIntent}"/> returned.</param>
    /// <param name="accepted">Whether the server accepted the intent.</param>
    [HotPath]
    void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted);

    /// <summary>
    /// Everything the server sent about its objects in one of its frames has
    /// been heard: states, changes, ends, and settlements, whatever the
    /// number of packets and their arrival. A receiver that shows several
    /// objects together, or predicts intents, applies what it heard here, and
    /// never shows half of a frame. It also comes once the objects are
    /// released because the connection closed or the session ended.
    /// </summary>
    /// <remarks>It is called for the objects of every type, so possibly when nothing of this type was heard.</remarks>
    [HotPath]
    void OnFrameReceived()
    {
    }
}

/// <summary>Where an <see cref="InitialStateWriter{TState, TChange}"/> adds the changes that follow the state.</summary>
/// <typeparam name="TChange">The change of the type.</typeparam>
public readonly ref struct InitialChanges<TChange>
    where TChange : unmanaged, INetSerializable<TChange>
{
    private readonly ChangeLog? _log;

    internal InitialChanges(ChangeLog log) => _log = log;

    /// <summary>Adds a change, sent after the state, in the order of the calls.</summary>
    /// <param name="change">The change.</param>
    /// <exception cref="ArgumentException">A field holds a value that its encoding cannot carry.</exception>
    /// <exception cref="InvalidOperationException">The changes were not given by nNetwork.</exception>
    public void Add(in TChange change)
    {
        if (_log is null)
        {
            throw new InvalidOperationException("These changes were not given by nNetwork.");
        }

        _log.Append(in change);
    }
}

/// <summary>A type of replicated object, declared with <see cref="INetworkObjects.Declare{TState, TChange}"/>.</summary>
public abstract class ReplicatedObjectType
{
    private protected ReplicatedObjectType(string name, int index)
    {
        Name = name;
        Id = MessageType.Hash(name);
        Index = index;
    }

    /// <summary>Gets the name of the type.</summary>
    public string Name { get; }

    /// <summary>Gets the identifier of the type on the wire: a hash of its name.</summary>
    public uint Id { get; }

    /// <summary>Gets the struct of the state.</summary>
    public abstract Type StateClrType { get; }

    /// <summary>Gets the struct of a change.</summary>
    public abstract Type ChangeClrType { get; }

    /// <summary>Gets the position of the type in its context.</summary>
    internal int Index { get; }

    /// <summary>Gets the largest change, in bytes.</summary>
    internal abstract int MaxChangeSize { get; }

    /// <summary>Gets whether a receiver is set and its module active.</summary>
    internal abstract bool HasReceiver { get; }

    /// <inheritdoc/>
    public override string ToString() => Name;

    /// <summary>Checks that a state message holds the state, then <paramref name="count"/> changes, and nothing after them.</summary>
    [HotPath]
    internal abstract bool CheckState(ReadOnlySpan<byte> records, int count);

    /// <summary>Hands a checked state, then its changes, to the receiver.</summary>
    internal abstract void DeliverState(ReplicatedObjectId id, ReadOnlySpan<byte> records, int count);

    /// <summary>Checks that a span holds <paramref name="count"/> changes, and nothing after them.</summary>
    [HotPath]
    internal abstract bool CheckChanges(ReadOnlySpan<byte> records, int count);

    /// <summary>Hands checked changes to the receiver.</summary>
    [HotPath]
    internal abstract void DeliverChanges(ReplicatedObjectId id, ReadOnlySpan<byte> records, int count);

    /// <summary>Tells the receiver that the client no longer holds an object.</summary>
    internal abstract void Release(ReplicatedObjectId id);

    /// <summary>Tells the receiver that an intent was settled.</summary>
    [HotPath]
    internal abstract void Settle(ReplicatedObjectId id, uint request, bool accepted);

    /// <summary>Tells the receiver that a frame of the server was heard whole.</summary>
    [HotPath]
    internal abstract void EndFrame();
}

/// <summary>A type of replicated object with its state and its change.</summary>
/// <typeparam name="TState">A struct marked <c>[NetSerializable]</c>: the state.</typeparam>
/// <typeparam name="TChange">A struct marked <c>[NetSerializable]</c>: a change.</typeparam>
public sealed class ReplicatedObjectType<TState, TChange> : ReplicatedObjectType
    where TState : unmanaged, INetSerializable<TState>
    where TChange : unmanaged, INetSerializable<TChange>
{
    private ReceiverEntry? _receiver;

    internal ReplicatedObjectType(string name, int index)
        : base(name, index)
    {
    }

    /// <inheritdoc/>
    public override Type StateClrType => typeof(TState);

    /// <inheritdoc/>
    public override Type ChangeClrType => typeof(TChange);

    /// <summary>Gets the largest state, in bytes.</summary>
    internal static int MaxStateSize => (NetSerializer.MaxBitCount<TState>() + 7) / 8;

    /// <inheritdoc/>
    internal override int MaxChangeSize => (NetSerializer.MaxBitCount<TChange>() + 7) / 8;

    /// <inheritdoc/>
    internal override bool HasReceiver => _receiver is { IsCallable: true };

    /// <summary>Sets the receiver.</summary>
    internal NetworkSubscription SetReceiver(ModuleContext module, IReplicatedObjectReceiver<TState, TChange> receiver)
    {
        if (_receiver is { IsRevoked: false })
        {
            throw new InvalidOperationException($"The type of object '{Name}' has a receiver already, from module '{_receiver.Module.Module.Id}'.");
        }

        _receiver = new ReceiverEntry(this, module, receiver);
        return _receiver;
    }

    /// <inheritdoc/>
    [HotPath]
    internal override bool CheckState(ReadOnlySpan<byte> records, int count) =>
        ChangeLog.TryRead(records, out TState _, out int length) && CheckChanges(records[length..], count);

    /// <inheritdoc/>
    internal override void DeliverState(ReplicatedObjectId id, ReadOnlySpan<byte> records, int count)
    {
        if (_receiver is not { IsCallable: true } receiver)
        {
            return;
        }

        ChangeLog.TryRead(records, out TState state, out int length);
        try
        {
            receiver.Receiver.OnSubscribed(id, in state);
        }
        catch (Exception exception)
        {
            receiver.Module.ReportFault(exception);
        }

        Deliver(receiver, id, records[length..], count);
    }

    /// <inheritdoc/>
    [HotPath]
    internal override bool CheckChanges(ReadOnlySpan<byte> records, int count)
    {
        int length = 0;
        for (int i = 0; i < count; i++)
        {
            if (!ChangeLog.TryRead(records[length..], out TChange _, out int size))
            {
                return false;
            }

            length += size;
        }

        return length == records.Length;
    }

    /// <inheritdoc/>
    [HotPath]
    internal override void DeliverChanges(ReplicatedObjectId id, ReadOnlySpan<byte> records, int count)
    {
        if (_receiver is { IsCallable: true } receiver)
        {
            Deliver(receiver, id, records, count);
        }
    }

    /// <inheritdoc/>
    internal override void Release(ReplicatedObjectId id)
    {
        if (_receiver is not { IsCallable: true } receiver)
        {
            return;
        }

        try
        {
            receiver.Receiver.OnUnsubscribed(id);
        }
        catch (Exception exception)
        {
            receiver.Module.ReportFault(exception);
        }
    }

    /// <inheritdoc/>
    [HotPath]
    internal override void Settle(ReplicatedObjectId id, uint request, bool accepted)
    {
        if (_receiver is not { IsCallable: true } receiver)
        {
            return;
        }

        try
        {
            receiver.Receiver.OnIntentSettled(id, request, accepted);
        }
        catch (Exception exception)
        {
            receiver.Module.ReportFault(exception);
        }
    }

    /// <inheritdoc/>
    [HotPath]
    internal override void EndFrame()
    {
        if (_receiver is not { IsCallable: true } receiver)
        {
            return;
        }

        try
        {
            receiver.Receiver.OnFrameReceived();
        }
        catch (Exception exception)
        {
            receiver.Module.ReportFault(exception);
        }
    }

    [HotPath]
    private static void Deliver(ReceiverEntry receiver, ReplicatedObjectId id, ReadOnlySpan<byte> records, int count)
    {
        int offset = 0;
        for (int i = 0; i < count && receiver.IsCallable; i++)
        {
            ChangeLog.TryRead(records[offset..], out TChange change, out int size);
            offset += size;
            try
            {
                receiver.Receiver.OnChanged(id, in change);
            }
            catch (Exception exception)
            {
                receiver.Module.ReportFault(exception);
            }
        }
    }

    private sealed class ReceiverEntry(ReplicatedObjectType<TState, TChange> type, ModuleContext module, IReplicatedObjectReceiver<TState, TChange> receiver) : NetworkSubscription
    {
        public ModuleContext Module { get; } = module;

        public IReplicatedObjectReceiver<TState, TChange> Receiver { get; } = receiver;

        public bool IsCallable
        {
            [HotPath]
            get => !IsRevoked && Module.IsModuleActive(Module.Module.Id);
        }

        private protected override void OnRevoke()
        {
            if (ReferenceEquals(type._receiver, this))
            {
                type._receiver = null;
            }
        }
    }
}

/// <summary>A type of intent on a type of object, declared with <see cref="INetworkObjects.DeclareIntent{TIntent}"/>.</summary>
public abstract class ObjectIntentType
{
    private protected ObjectIntentType(ReplicatedObjectType objectType, ByteMessageType message)
    {
        ObjectType = objectType;
        Message = message;
    }

    /// <summary>Gets the type of the objects the intent targets.</summary>
    public ReplicatedObjectType ObjectType { get; }

    /// <summary>Gets the name of the type of intent.</summary>
    public string Name => Message.Name;

    /// <summary>Gets the struct of the intent.</summary>
    public abstract Type IntentClrType { get; }

    /// <summary>Gets the message type that carries the intents, with its rate.</summary>
    internal ByteMessageType Message { get; }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>A type of intent whose intents are values of <typeparamref name="TIntent"/>.</summary>
/// <typeparam name="TIntent">A struct marked <c>[NetSerializable]</c>.</typeparam>
public sealed class ObjectIntentType<TIntent> : ObjectIntentType
    where TIntent : unmanaged, INetSerializable<TIntent>
{
    internal ObjectIntentType(ReplicatedObjectType objectType, ByteMessageType message)
        : base(objectType, message)
    {
    }

    /// <inheritdoc/>
    public override Type IntentClrType => typeof(TIntent);

    /// <summary>Gets the largest intent, in bytes.</summary>
    internal static int MaxIntentSize => (NetSerializer.MaxBitCount<TIntent>() + 7) / 8;

    /// <summary>Gets the handler, set on a server.</summary>
    internal HandlerEntry? Handler { get; private set; }

    internal NetworkSubscription SetHandler(ModuleContext module, IntentHandler<TIntent> handler)
    {
        if (Handler is { IsRevoked: false })
        {
            throw new InvalidOperationException($"The type of intent '{Name}' has a handler already, from module '{Handler.Module.Module.Id}'.");
        }

        Handler = new HandlerEntry(this, module, handler);
        return Handler;
    }

    internal sealed class HandlerEntry(ObjectIntentType<TIntent> type, ModuleContext module, IntentHandler<TIntent> handler) : NetworkSubscription
    {
        public ModuleContext Module { get; } = module;

        public IntentHandler<TIntent> Callback { get; } = handler;

        public bool IsCallable
        {
            [HotPath]
            get => !IsRevoked && Module.IsModuleActive(Module.Module.Id);
        }

        private protected override void OnRevoke()
        {
            if (ReferenceEquals(type.Handler, this))
            {
                type.Handler = null;
            }
        }
    }
}
