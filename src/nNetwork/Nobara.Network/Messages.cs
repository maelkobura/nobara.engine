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
/// A message type, declared by a module with <see cref="INetwork.Declare{TMessage}"/>:
/// its name, its channel, its direction, and the limits a server applies to it.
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

    /// <summary>Gets the largest message of the type in bytes: what its serialization writes at most. A server rejects a longer one before decoding it.</summary>
    public int MaxSize { get; }

    /// <summary>Gets the type of the messages.</summary>
    public abstract Type MessageClrType { get; }

    /// <summary>Gets the position of the type among the types of the context, for tables per connection.</summary>
    internal int Index { get; }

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
    private readonly Lock _gate = new();
    private Subscription[] _handlers = [];

    internal MessageType(string name, NetworkChannel channel, MessageDirection direction, MessageRate rate, int index)
        : base(name, channel, direction, rate, (NetSerializer.MaxBitCount<TMessage>() + 7) / 8, index)
    {
    }

    /// <inheritdoc/>
    public override Type MessageClrType => typeof(TMessage);

    /// <summary>Gets whether at least one handler is subscribed.</summary>
    public bool HasHandlers => Volatile.Read(ref _handlers).Length > 0;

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

        Subscription[] handlers = Volatile.Read(ref _handlers);
        for (int i = 0; i < handlers.Length; i++)
        {
            Subscription handler = handlers[i];
            if (handler.IsRevoked || !handler.Module.IsModuleActive(handler.Module.Module.Id))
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

    internal NetworkSubscription Add(ModuleContext module, MessageHandler<TMessage> callback)
    {
        var subscription = new Subscription(this, module, callback);
        lock (_gate)
        {
            Subscription[] old = _handlers;
            var copy = new Subscription[old.Length + 1];
            old.CopyTo(copy, 0);
            copy[^1] = subscription;
            Volatile.Write(ref _handlers, copy);
        }

        return subscription;
    }

    private void Remove(Subscription subscription)
    {
        lock (_gate)
        {
            Subscription[] old = _handlers;
            int index = Array.IndexOf(old, subscription);
            if (index < 0)
            {
                return;
            }

            var copy = new Subscription[old.Length - 1];
            Array.Copy(old, 0, copy, 0, index);
            Array.Copy(old, index + 1, copy, index, old.Length - index - 1);
            Volatile.Write(ref _handlers, copy);
        }
    }

    private sealed class Subscription(MessageType<TMessage> type, ModuleContext module, MessageHandler<TMessage> callback) : NetworkSubscription
    {
        public ModuleContext Module { get; } = module;

        public MessageHandler<TMessage> Callback { get; } = callback;

        private protected override void OnRevoke() => type.Remove(this);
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
