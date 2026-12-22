// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>The byte form of the replicated objects and of their intents.</summary>
internal sealed partial class ObjectService
{
    public ReplicatedByteObjectType DeclareBytes(string name, int maxStateSize, int maxChangeSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxStateSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChangeSize, 1);
        if (maxStateSize > NetworkChannels.MaxReliableMessageSize - StateHeaderMaxSize - ReplicatedByteObjectType.LengthMaxSize)
        {
            throw new ArgumentException($"The state of the type of object '{name}' takes up to {maxStateSize} bytes, more than a reliable message carries.", nameof(maxStateSize));
        }

        if (maxChangeSize > NetworkChannels.MaxReliableMessageSize - HeaderMaxSize - ReplicatedByteObjectType.LengthMaxSize)
        {
            throw new ArgumentException($"A change of the type of object '{name}' takes up to {maxChangeSize} bytes, more than a reliable message carries.", nameof(maxChangeSize));
        }

        var type = new ReplicatedByteObjectType(name, _types.Count, maxStateSize, maxChangeSize);
        Add(type);
        return type;
    }

    public ByteObjectIntentType DeclareByteIntent(ReplicatedObjectType objectType, string name, int maxSize, MessageRate? rate = null)
    {
        ArgumentNullException.ThrowIfNull(objectType);
        RequireOwn(objectType);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSize, 1);
        if (maxSize > NetworkChannels.MaxReliableMessageSize - HeaderMaxSize)
        {
            throw new ArgumentException($"The intent '{name}' takes up to {maxSize} bytes, more than a reliable message carries.", nameof(maxSize));
        }

        ByteMessageType message = _network.DeclareBytes(name, NetworkChannel.Messages, MessageDirection.ClientToServer, HeaderMaxSize + maxSize, rate);
        var type = new ByteObjectIntentType(objectType, message, maxSize);
        if (_isServer)
        {
            _network.Subscribe(_network.Context, message, (NetworkConnection sender, ReadOnlySpan<byte> payload) => ReceiveIntent(type, sender, payload));
            message.Rejected = RefuseRejected;
        }

        return type;
    }

    public ReplicatedByteObject Create(ModuleContext owner, ReplicatedByteObjectType type, InitialByteStateWriter writeState)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(writeState);
        RequireOwn(type);
        if (!_isServer)
        {
            throw new InvalidOperationException("Only a server creates replicated objects; a client receives them.");
        }

        var created = new ReplicatedByteObject(this, NextId(), type, owner, writeState);
        _objects.Add(created.Id.Value, created);
        return created;
    }

    public NetworkSubscription HandleIntents(ModuleContext module, ByteObjectIntentType type, ByteIntentHandler handler)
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

    public NetworkSubscription Receive(ModuleContext module, ReplicatedByteObjectType type, IReplicatedByteObjectReceiver receiver)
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

    [HotPath]
    public uint SendIntent(ByteObjectIntentType type, ReplicatedObjectId target, ReadOnlySpan<byte> intent)
    {
        ArgumentNullException.ThrowIfNull(type);
        RequireOwn(type);
        if (_isServer)
        {
            throw new InvalidOperationException("Only a client sends intents; a server handles them.");
        }

        ReplicatedByteObjectType.CheckSize(type, intent.Length, type.MaxSize, "intent");
        if (!CanSend(type, target))
        {
            return 0;
        }

        var writer = new BitWriter(_message);
        uint request = WriteIntentHeader(ref writer, target);
        writer.WriteBytes(intent);
        SendIntent(type, target, request, writer.BytesWritten);
        return request;
    }

    /// <summary>Writes the initial state of a byte object, and queues it for a new subscriber.</summary>
    internal void SendInitialState(ReplicatedByteObject target, NetworkConnection connection, InitialByteStateWriter writeState)
    {
        BeginInitialState(target);
        try
        {
            writeState(target, new InitialBytes(target.Type, _initialState, _initialChanges));
            if (_initialState.Count == 0)
            {
                _initialState.AppendBytes([]);
            }

            SendInitialState(target, connection);
        }
        finally
        {
            EndInitialState();
        }
    }

    /// <summary>Validates the header of a byte intent, hands its bytes to the handler of its type, and queues the settlement.</summary>
    [HotPath]
    private void ReceiveIntent(ByteObjectIntentType type, NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        uint id = reader.ReadVarUInt32();
        uint request = reader.ReadVarUInt32();
        int header = reader.BitPosition / 8;
        if (reader.HasError || id == 0 || request == 0 || payload.Length - header > type.MaxSize
            || (_objects.TryGetValue(id, out ReplicatedObject? target) && !ReferenceEquals(target.Type, type.ObjectType)))
        {
            _network.RejectPayload(sender, type.Message, Rejection.Malformed);
            RefuseRejected(sender, payload);
            return;
        }

        IntentOutcome outcome = IntentOutcome.Refused;
        if (target is not null && target.IsSubscribed(sender) && type.Handler is { IsCallable: true } handler)
        {
            try
            {
                outcome = handler.Callback(sender, target, payload[header..]);
            }
            catch (Exception exception)
            {
                handler.Module.ReportFault(exception);
                outcome = IntentOutcome.Refused;
            }
        }

        // The settlement goes first in the queue: too many rejections close the connection, which drops it.
        _settlements.Add(new Settlement(sender, request, outcome == IntentOutcome.Accepted));
        if (outcome == IntentOutcome.Malformed)
        {
            _network.RejectPayload(sender, type.Message, Rejection.Malformed);
        }
    }
}
