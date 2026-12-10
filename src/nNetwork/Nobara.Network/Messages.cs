// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>Which side sends a message type.</summary>
public enum MessageDirection
{
    /// <summary>Clients send it; the server receives it, validates it, and limits its rate.</summary>
    ClientToServer,

    /// <summary>The server sends it; clients receive it.</summary>
    ServerToClient,

    /// <summary>Both sides send it.</summary>
    Both,
}

/// <summary>
/// The rate a server accepts for one message type from one connection: a
/// bucket of <see cref="Burst"/> messages, refilled by
/// <see cref="PerSecond"/> messages each second. A message that finds the
/// bucket empty is rejected.
/// </summary>
/// <param name="PerSecond">The messages per second over time, above 0; <see cref="double.PositiveInfinity"/> for no limit.</param>
/// <param name="Burst">The messages accepted at once, at least 1.</param>
[HotPath]
public readonly record struct MessageRate(double PerSecond, int Burst)
{
    /// <summary>Gets the rate of a type that declares none: 30 messages per second, one per tick at the default rate, and bursts of 60.</summary>
    public static MessageRate Default => new(30, 60);

    /// <summary>Gets a rate with no limit.</summary>
    public static MessageRate Unlimited => new(double.PositiveInfinity, int.MaxValue);

    /// <summary>Gets whether the rate sets no limit.</summary>
    public bool IsUnlimited => double.IsPositiveInfinity(PerSecond);
}

/// <summary>A handler of a message type, run on the loop thread in the phase <c>Input</c>.</summary>
/// <typeparam name="TMessage">The message type.</typeparam>
/// <param name="sender">The connection the message came from: a client on a server, the server on a client.</param>
/// <param name="message">The message, decoded and validated.</param>
public delegate void MessageHandler<TMessage>(NetworkConnection sender, in TMessage message)
    where TMessage : unmanaged, INetSerializable<TMessage>;

/// <summary>A handler of the changes of connections: called when a connection opens and when it closes.</summary>
/// <param name="connection">The connection; read <see cref="NetworkConnection.State"/> to know which change.</param>
public delegate void ConnectionHandler(NetworkConnection connection);

/// <summary>
/// A message type, declared by a module with <see cref="INetwork.Declare{TMessage}"/>
/// or <see cref="INetwork.DeclareBytes"/>: its name, its channel, its
/// direction, and the limits a server applies to it.
/// </summary>
public abstract class MessageType
{
    private protected MessageType(string name, NetworkChannel channel, MessageDirection direction, MessageRate rate, int maxSize, int index)
    {
        Name = name;
        Id = Hash(name);
        Channel = channel;
        Direction = direction;
        Rate = rate;
        MaxSize = maxSize;
        Index = index;
    }

    /// <summary>Gets the name of the type, unique in the distribution, such as <c>example.chat</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the identifier of the type on the wire: a hash of its name, the same on every side.</summary>
    public uint Id { get; }

    /// <summary>Gets the channel that carries the type.</summary>
    public NetworkChannel Channel { get; }

    /// <summary>Gets which side sends the type.</summary>
    public MessageDirection Direction { get; }

    /// <summary>Gets the rate a server accepts from one connection.</summary>
    public MessageRate Rate { get; }

    /// <summary>Gets the largest message of the type in bytes: what its serialization writes at most, or the size declared for a byte message type. A server rejects a longer one before decoding it.</summary>
    public int MaxSize { get; }

    /// <summary>Gets the type of the messages.</summary>
    public abstract Type MessageClrType { get; }

    /// <summary>Gets the position of the type among the types of the context, for tables per connection.</summary>
    internal int Index { get; }

    /// <summary>Gets or sets what hears a message of the type that a server rejected before its handlers, such as an intent sent too often, which is settled all the same.</summary>
    internal ByteMessageHandler? Rejected { get; set; }

    /// <inheritdoc/>
    public override string ToString() => Name;

    /// <summary>Hashes a name with FNV-1a over its UTF-16 code units.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The hash.</returns>
    internal static uint Hash(string name)
    {
        uint hash = 2166136261;
        foreach (char c in name)
        {
            hash = (hash ^ (byte)c) * 16777619;
            hash = (hash ^ (byte)(c >> 8)) * 16777619;
        }

        return hash;
    }

    /// <summary>Decodes a message and hands it to the handlers.</summary>
    /// <param name="sender">The connection it came from.</param>
    /// <param name="payload">Its bytes.</param>
    /// <returns><see langword="false"/> when the bytes are not a message of the type.</returns>
    [HotPath]
    internal abstract bool Dispatch(NetworkConnection sender, ReadOnlySpan<byte> payload);
}

/// <summary>A message type whose messages are values of <typeparamref name="TMessage"/>.</summary>
/// <typeparam name="TMessage">A struct marked <c>[NetSerializable]</c>.</typeparam>
public sealed class MessageType<TMessage> : MessageType
    where TMessage : unmanaged, INetSerializable<TMessage>
{
    private readonly HandlerList<MessageHandler<TMessage>> _handlers = new();

    internal MessageType(string name, NetworkChannel channel, MessageDirection direction, MessageRate rate, int index)
        : base(name, channel, direction, rate, (NetSerializer.MaxBitCount<TMessage>() + 7) / 8, index)
    {
    }

    /// <inheritdoc/>
    public override Type MessageClrType => typeof(TMessage);

    /// <summary>Gets whether at least one handler is subscribed.</summary>
    public bool HasHandlers => _handlers.Current.Length > 0;

    /// <summary>Writes a message.</summary>
    /// <param name="destination">At least <see cref="MessageType.MaxSize"/> bytes.</param>
    /// <param name="message">The message.</param>
    /// <returns>The bytes written.</returns>
    /// <exception cref="ArgumentException">A field holds a value that its encoding cannot carry, such as a value out of its range.</exception>
    [HotPath]
    internal int Write(Span<byte> destination, in TMessage message)
    {
        var writer = new BitWriter(destination);
        NetSerializer.Write(ref writer, in message);
        if (writer.HasError)
        {
            throw new ArgumentException($"A field of the message '{Name}' holds a value that its encoding cannot carry, such as a value out of its range or a float that is not finite.", nameof(message));
        }

        return writer.BytesWritten;
    }

    /// <inheritdoc/>
    [HotPath]
    internal override bool Dispatch(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        if (!NetSerializer.Read(ref reader, out TMessage message) || reader.HasError || reader.RemainingBits >= 8)
        {
            return false;
        }

        HandlerList<MessageHandler<TMessage>>.Entry[] handlers = _handlers.Current;
        for (int i = 0; i < handlers.Length; i++)
        {
            HandlerList<MessageHandler<TMessage>>.Entry handler = handlers[i];
            if (!handler.IsCallable)
            {
                continue;
            }

            try
            {
                handler.Callback(sender, in message);
            }
            catch (Exception exception)
            {
                // The policy of the module of the handler applies; stop lets EngineStopException through.
                handler.Module.ReportFault(exception);
            }
        }

        return true;
    }

    internal NetworkSubscription Add(ModuleContext module, MessageHandler<TMessage> callback) => _handlers.Add(module, callback);
}

/// <summary>A handler of a byte message type, run on the loop thread in the phase <c>Input</c>.</summary>
/// <param name="sender">The connection the message came from: a client on a server, the server on a client.</param>
/// <param name="payload">
/// The bytes of the message, validated but not decoded; possibly empty. They
/// are valid during the call only: copy what must outlive it.
/// </param>
public delegate void ByteMessageHandler(NetworkConnection sender, ReadOnlySpan<byte> payload);

/// <summary>
/// A message type whose messages are opaque blocks of bytes of a bounded
/// length, declared with <see cref="INetwork.DeclareBytes"/>: for a payload
/// whose size varies, such as a serialized chunk, that a
/// <c>[NetSerializable]</c> struct cannot carry. The module reads and writes
/// the bytes itself.
/// </summary>
public sealed class ByteMessageType : MessageType
{
    private readonly HandlerList<ByteMessageHandler> _handlers = new();

    internal ByteMessageType(string name, NetworkChannel channel, MessageDirection direction, MessageRate rate, int maxSize, int index)
        : base(name, channel, direction, rate, maxSize, index)
    {
    }

    /// <inheritdoc/>
    public override Type MessageClrType => typeof(byte[]);

    /// <summary>Gets whether at least one handler is subscribed.</summary>
    public bool HasHandlers => _handlers.Current.Length > 0;

    /// <inheritdoc/>
    [HotPath]
    internal override bool Dispatch(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        HandlerList<ByteMessageHandler>.Entry[] handlers = _handlers.Current;
        for (int i = 0; i < handlers.Length; i++)
        {
            HandlerList<ByteMessageHandler>.Entry handler = handlers[i];
            if (!handler.IsCallable)
            {
                continue;
            }

            try
            {
                handler.Callback(sender, payload);
            }
            catch (Exception exception)
            {
                // The policy of the module of the handler applies; stop lets EngineStopException through.
                handler.Module.ReportFault(exception);
            }
        }

        return true;
    }

    internal NetworkSubscription Add(ModuleContext module, ByteMessageHandler callback) => _handlers.Add(module, callback);
}

/// <summary>
/// The handlers of one message type, copied on write: handing out messages
/// reads the current array without a lock, while subscriptions replace it.
/// </summary>
/// <typeparam name="TCallback">The delegate of the handlers.</typeparam>
internal sealed class HandlerList<TCallback>
    where TCallback : Delegate
{
    private readonly Lock _gate = new();
    private Entry[] _entries = [];

    /// <summary>Gets the handlers, in the order they subscribed; the array never changes once read.</summary>
    public Entry[] Current
    {
        [HotPath]
        get => Volatile.Read(ref _entries);
    }

    /// <summary>Subscribes a handler.</summary>
    /// <param name="module">The subscribing module.</param>
    /// <param name="callback">The handler.</param>
    /// <returns>The subscription, which removes the handler when disposed.</returns>
    public NetworkSubscription Add(ModuleContext module, TCallback callback)
    {
        var entry = new Entry(this, module, callback);
        lock (_gate)
        {
            Entry[] old = _entries;
            var copy = new Entry[old.Length + 1];
            old.CopyTo(copy, 0);
            copy[^1] = entry;
            Volatile.Write(ref _entries, copy);
        }

        return entry;
    }

    private void Remove(Entry entry)
    {
        lock (_gate)
        {
            Entry[] old = _entries;
            int index = Array.IndexOf(old, entry);
            if (index < 0)
            {
                return;
            }

            var copy = new Entry[old.Length - 1];
            Array.Copy(old, 0, copy, 0, index);
            Array.Copy(old, index + 1, copy, index, old.Length - index - 1);
            Volatile.Write(ref _entries, copy);
        }
    }

    /// <summary>A subscribed handler and its module.</summary>
    internal sealed class Entry(HandlerList<TCallback> list, ModuleContext module, TCallback callback) : NetworkSubscription
    {
        public ModuleContext Module { get; } = module;

        public TCallback Callback { get; } = callback;

        /// <summary>Gets whether the handler is still subscribed and its module active.</summary>
        public bool IsCallable
        {
            [HotPath]
            get => !IsRevoked && Module.IsModuleActive(Module.Module.Id);
        }

        private protected override void OnRevoke() => list.Remove(this);
    }
}

/// <summary>
/// The subscription of a handler to nNetwork: a message type, or the changes
/// of connections. Dispose it to remove the handler.
/// </summary>
/// <remarks>A handler removed while messages are handed out is not called again, even for those messages.</remarks>
public abstract class NetworkSubscription : IDisposable
{
    private int _revoked;

    private protected NetworkSubscription()
    {
    }

    /// <summary>Gets whether the handler was removed.</summary>
    public bool IsRevoked
    {
        [HotPath]
        get => Volatile.Read(ref _revoked) != 0;
    }

    /// <summary>Removes the handler. Calling it again does nothing.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _revoked, 1) == 0)
        {
            OnRevoke();
        }
    }

    /// <summary>Removes the handler from where it is kept.</summary>
    private protected abstract void OnRevoke();
}
