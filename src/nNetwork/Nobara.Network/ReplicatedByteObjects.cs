// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>Writes the initial state of a byte object for a new subscriber.</summary>
/// <param name="target">The object.</param>
/// <param name="initial">Where to set the state, and to add the changes that follow it.</param>
/// <remarks>It runs as an <see cref="InitialStateWriter{TState, TChange}"/> does, with the same limits.</remarks>
public delegate void InitialByteStateWriter(ReplicatedByteObject target, InitialBytes initial);

/// <summary>Validates and applies a byte intent of a client, on the server, in the phase <c>Input</c>.</summary>
/// <param name="sender">The client, a subscriber of <paramref name="target"/>.</param>
/// <param name="target">The object, of the type of the intent.</param>
/// <param name="intent">The bytes of the intent, not decoded; valid during the call only.</param>
/// <returns>What becomes of the intent.</returns>
public delegate IntentOutcome ByteIntentHandler(NetworkConnection sender, ReplicatedObject target, ReadOnlySpan<byte> intent);

/// <summary>What the handler of a byte intent makes of it.</summary>
public enum IntentOutcome
{
    /// <summary>The intent is valid, and the module does not apply it.</summary>
    Refused,

    /// <summary>The intent is applied.</summary>
    Accepted,

    /// <summary>
    /// The bytes are not an intent of the type: it is refused, and counted as
    /// a rejected message, which closes the connection when there are too
    /// many.
    /// </summary>
    Malformed,
}

/// <summary>Where an <see cref="InitialByteStateWriter"/> writes the state of an object, and the changes that follow it.</summary>
public readonly ref struct InitialBytes
{
    private readonly ReplicatedByteObjectType? _type;
    private readonly ChangeLog? _state;
    private readonly ChangeLog? _changes;

    internal InitialBytes(ReplicatedByteObjectType type, ChangeLog state, ChangeLog changes) => (_type, _state, _changes) = (type, state, changes);

    /// <summary>Sets the state, empty when it is not set.</summary>
    /// <param name="state">The bytes, copied before the method returns.</param>
    /// <exception cref="ArgumentException">The state is longer than the type declares.</exception>
    /// <exception cref="InvalidOperationException">The state is set already, or this value was not given by nNetwork.</exception>
    public void SetState(ReadOnlySpan<byte> state)
    {
        if (_type is null || _state!.Count > 0)
        {
            throw new InvalidOperationException("The state is set once, on the value that nNetwork gives.");
        }

        ReplicatedByteObjectType.CheckSize(_type, state.Length, _type.MaxStateSize, "state");
        _state.AppendBytes(state);
    }

    /// <summary>Adds a change, sent after the state, in the order of the calls.</summary>
    /// <param name="change">The bytes, copied before the method returns.</param>
    /// <exception cref="ArgumentException">The change is longer than the type declares.</exception>
    /// <exception cref="InvalidOperationException">This value was not given by nNetwork.</exception>
    public void Add(ReadOnlySpan<byte> change)
    {
        if (_type is null)
        {
            throw new InvalidOperationException("These changes were not given by nNetwork.");
        }

        ReplicatedByteObjectType.CheckSize(_type, change.Length, _type.MaxChangeBytes, "change");
        _changes!.AppendBytes(change);
    }
}

/// <summary>
/// What a client hears of the byte objects of a type, on the loop thread, in
/// the phase <c>Input</c>. The spans are valid during the call only, and
/// nNetwork did not decode them.
/// </summary>
public interface IReplicatedByteObjectReceiver
{
    /// <summary>The client subscribed to an object: its initial state, followed by its initial changes through <see cref="OnChanged"/>.</summary>
    /// <param name="id">The object.</param>
    /// <param name="state">The bytes of the state.</param>
    void OnSubscribed(ReplicatedObjectId id, ReadOnlySpan<byte> state);

    /// <summary>A change of an object, in the order the server published them.</summary>
    /// <param name="id">The object.</param>
    /// <param name="change">The bytes of the change.</param>
    [HotPath]
    void OnChanged(ReplicatedObjectId id, ReadOnlySpan<byte> change);

    /// <inheritdoc cref="IReplicatedObjectReceiver{TState, TChange}.OnUnsubscribed"/>
    void OnUnsubscribed(ReplicatedObjectId id);

    /// <inheritdoc cref="IReplicatedObjectReceiver{TState, TChange}.OnIntentSettled"/>
    [HotPath]
    void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted);

    /// <inheritdoc cref="IReplicatedObjectReceiver{TState, TChange}.OnFrameReceived"/>
    [HotPath]
    void OnFrameReceived()
    {
    }
}

/// <summary>
/// A type of replicated object whose state and changes are opaque blocks of
/// bytes, declared with <see cref="INetworkObjects.DeclareBytes"/>: for
/// content whose size varies, such as a stack of items with its components,
/// that a <c>[NetSerializable]</c> struct cannot carry.
/// </summary>
public sealed class ReplicatedByteObjectType : ReplicatedObjectType
{
    /// <summary>The most bytes that give the length of a record.</summary>
    internal const int LengthMaxSize = 5;

    private ReceiverEntry? _receiver;

    internal ReplicatedByteObjectType(string name, int index, int maxStateSize, int maxChangeSize)
        : base(name, index)
    {
        MaxStateSize = maxStateSize;
        MaxChangeBytes = maxChangeSize;
    }

    /// <summary>Gets the largest state, in bytes.</summary>
    public int MaxStateSize { get; }

    /// <summary>Gets the largest change, in bytes.</summary>
    public int MaxChangeBytes { get; }

    /// <inheritdoc/>
    public override Type StateClrType => typeof(byte[]);

    /// <inheritdoc/>
    public override Type ChangeClrType => typeof(byte[]);

    /// <inheritdoc/>
    internal override int MaxChangeSize => LengthMaxSize + MaxChangeBytes;

    /// <inheritdoc/>
    internal override bool HasReceiver => _receiver is { IsCallable: true };

    /// <summary>Checks the length of a state, a change, or an intent.</summary>
    [HotPath]
    internal static void CheckSize(object type, int size, int max, string what)
    {
        if (size > max)
        {
            throw new ArgumentException($"A {what} of '{type}' has {size} bytes; its type declares at most {max}.");
        }
    }

    /// <summary>Sets the receiver.</summary>
    internal NetworkSubscription SetReceiver(ModuleContext module, IReplicatedByteObjectReceiver receiver)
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
        ChangeLog.TryReadBytes(records, MaxStateSize, out _, out int length) && CheckChanges(records[length..], count);

    /// <inheritdoc/>
    internal override void DeliverState(ReplicatedObjectId id, ReadOnlySpan<byte> records, int count)
    {
        if (_receiver is not { IsCallable: true } receiver)
        {
            return;
        }

        ChangeLog.TryReadBytes(records, MaxStateSize, out ReadOnlySpan<byte> state, out int length);
        try
        {
            receiver.Receiver.OnSubscribed(id, state);
        }
        catch (Exception exception)
        {
            receiver.Module.ReportFault(exception);
        }

        DeliverChanges(id, records[length..], count);
    }

    /// <inheritdoc/>
    [HotPath]
    internal override bool CheckChanges(ReadOnlySpan<byte> records, int count)
    {
        int length = 0;
        for (int i = 0; i < count; i++)
        {
            if (!ChangeLog.TryReadBytes(records[length..], MaxChangeBytes, out _, out int size))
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
        if (_receiver is not { } receiver)
        {
            return;
        }

        int offset = 0;
        for (int i = 0; i < count && receiver.IsCallable; i++)
        {
            ChangeLog.TryReadBytes(records[offset..], MaxChangeBytes, out ReadOnlySpan<byte> change, out int size);
            offset += size;
            try
            {
                receiver.Receiver.OnChanged(id, change);
            }
            catch (Exception exception)
            {
                receiver.Module.ReportFault(exception);
            }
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

    private sealed class ReceiverEntry(ReplicatedByteObjectType type, ModuleContext module, IReplicatedByteObjectReceiver receiver) : NetworkSubscription
    {
        public ModuleContext Module { get; } = module;

        public IReplicatedByteObjectReceiver Receiver { get; } = receiver;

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

/// <summary>A replicated object whose state and changes are blocks of bytes, created with <see cref="INetworkObjects.Create(ModuleContext, ReplicatedByteObjectType, InitialByteStateWriter)"/>.</summary>
public sealed class ReplicatedByteObject : ReplicatedObject
{
    private readonly InitialByteStateWriter _writeState;

    internal ReplicatedByteObject(ObjectService service, ReplicatedObjectId id, ReplicatedByteObjectType type, ModuleContext owner, InitialByteStateWriter writeState)
        : base(service, id, type, owner)
    {
        _writeState = writeState;
    }

    /// <summary>Gets the type of the object.</summary>
    public new ReplicatedByteObjectType Type
    {
        [HotPath]
        get => (ReplicatedByteObjectType)base.Type;
    }

    /// <summary>Publishes a change, as <see cref="ReplicatedObject{TState, TChange}.Publish"/> does.</summary>
    /// <param name="change">The bytes, copied before the method returns.</param>
    /// <exception cref="ObjectDisposedException">The object was disposed.</exception>
    /// <exception cref="ArgumentException">The change is longer than the type declares.</exception>
    /// <remarks>Allocation-free once the buffer of the object has grown to the traffic.</remarks>
    [HotPath]
    public void Publish(ReadOnlySpan<byte> change)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ReplicatedByteObjectType.CheckSize(Type, change.Length, Type.MaxChangeBytes, "change");
        if (SubscriberList.Count == 0)
        {
            return;
        }

        Pending.AppendBytes(change);
        MarkPublished();
    }

    /// <inheritdoc/>
    private protected override void SendInitialState(NetworkConnection connection) =>
        Service.SendInitialState(this, connection, _writeState);
}

/// <summary>A type of intent whose intents are opaque blocks of bytes, declared with <see cref="INetworkObjects.DeclareByteIntent"/>.</summary>
public sealed class ByteObjectIntentType : ObjectIntentType
{
    internal ByteObjectIntentType(ReplicatedObjectType objectType, ByteMessageType message, int maxSize)
        : base(objectType, message)
    {
        MaxSize = maxSize;
    }

    /// <summary>Gets the largest intent, in bytes.</summary>
    public int MaxSize { get; }

    /// <inheritdoc/>
    public override Type IntentClrType => typeof(byte[]);

    /// <summary>Gets the handler, set on a server.</summary>
    internal HandlerEntry? Handler { get; private set; }

    internal NetworkSubscription SetHandler(ModuleContext module, ByteIntentHandler handler)
    {
        if (Handler is { IsRevoked: false })
        {
            throw new InvalidOperationException($"The type of intent '{Name}' has a handler already, from module '{Handler.Module.Module.Id}'.");
        }

        Handler = new HandlerEntry(this, module, handler);
        return Handler;
    }

    internal sealed class HandlerEntry(ByteObjectIntentType type, ModuleContext module, ByteIntentHandler handler) : NetworkSubscription
    {
        public ModuleContext Module { get; } = module;

        public ByteIntentHandler Callback { get; } = handler;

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
