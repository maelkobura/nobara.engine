// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;

namespace Nobara.Items;

/// <summary>
/// A type of item component, registered in code by a module under a qualified
/// name such as <c>example.food.edible</c>. Items declare their default
/// values in their <c>.nof</c> file with <c>&lt;Component ref="…"&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// Register types with <see cref="IItemRegistry.RegisterComponent{T}"/>. The
/// object is the key of the component in <see cref="ItemComponents"/> and in
/// the handlers of the usage service.
/// </para>
/// <para>
/// A type registered with a converter is serializable: its values are written
/// as a protobuf message, the same bytes on the disk and over the network,
/// with the version of the type that wrote them.
/// </para>
/// </remarks>
public abstract class ItemComponentType
{
    private protected ItemComponentType(string name, string moduleId, int id, Type valueType, uint version)
    {
        Name = name;
        ModuleId = moduleId;
        Id = id;
        ValueType = valueType;
        Version = version;
    }

    /// <summary>Gets the qualified name: the identifier of the module, a dot, and a name, such as <c>example.food.edible</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the identifier of the module that registered the type.</summary>
    public string ModuleId { get; }

    /// <summary>Gets the C# type of the values.</summary>
    public Type ValueType { get; }

    /// <summary>Gets the number of the type in its context, in order of registration.</summary>
    internal int Id { get; }

    /// <summary>Gets whether the type has a converter, which writes its values as bytes.</summary>
    public bool IsSerializable => Version != 0;

    /// <summary>
    /// Gets the version of the format of the values, from 1 on, which the
    /// converter receives with the bytes it reads; 0 when the type is not
    /// serializable.
    /// </summary>
    public uint Version { get; }

    /// <summary>Writes a value as the bytes of its protobuf message.</summary>
    /// <param name="value">The value, of type <see cref="ValueType"/>.</param>
    /// <returns>The bytes, which <see cref="ReadValue(ReadOnlySpan{byte}, uint)"/> reads back with <see cref="Version"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The value is not of type <see cref="ValueType"/>.</exception>
    /// <exception cref="ItemComponentNotSerializableException">The type has no converter.</exception>
    public ByteString WriteValue(object value)
    {
        CheckValue(value, nameof(value));
        return WriteObject(value);
    }

    /// <summary>Reads a value from the bytes of its protobuf message.</summary>
    /// <param name="data">The bytes, as <see cref="WriteValue(object)"/> wrote them.</param>
    /// <param name="version">The version of the type that wrote the bytes, from 1 on; it can be older than <see cref="Version"/>.</param>
    /// <returns>The value, of type <see cref="ValueType"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is 0.</exception>
    /// <exception cref="ItemComponentNotSerializableException">The type has no converter.</exception>
    /// <exception cref="InvalidProtocolBufferException">The bytes are not a valid message.</exception>
    public object ReadValue(ReadOnlySpan<byte> data, uint version) => ReadObject(data, version);

    /// <summary>Writes a value already checked to be of the value type.</summary>
    private protected abstract ByteString WriteObject(object value);

    /// <summary>Reads a value as an object.</summary>
    private protected abstract object ReadObject(ReadOnlySpan<byte> data, uint version);

    /// <summary>Throws when the type cannot write or read its values, or when the version is 0.</summary>
    private protected void CheckSerializable(uint version)
    {
        if (!IsSerializable)
        {
            throw new ItemComponentNotSerializableException(Name);
        }

        ArgumentOutOfRangeException.ThrowIfZero(version);
    }

    /// <summary>Returns the qualified name.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;

    /// <summary>Converts the values written in a <c>.nof</c> file.</summary>
    internal abstract object Read(ComponentValues values);

    /// <summary>Compares two values of the type with its equality.</summary>
    internal abstract bool ValuesEqual(object left, object right);

    /// <summary>Compares two values of the type with its equality, without knowing their C# type.</summary>
    /// <param name="left">A value of the type.</param>
    /// <param name="right">Another value of the type.</param>
    /// <returns><see langword="true"/> when the equality of the type finds them equal.</returns>
    /// <exception cref="ArgumentException">A value is not of <see cref="ValueType"/>.</exception>
    public bool AreEqual(object left, object right)
    {
        CheckValue(left, nameof(left));
        CheckValue(right, nameof(right));
        return ValuesEqual(left, right);
    }

    /// <summary>Checks that a value is of the type of the values.</summary>
    internal void CheckValue(object value, string parameter)
    {
        ArgumentNullException.ThrowIfNull(value, parameter);
        if (!ValueType.IsInstanceOfType(value))
        {
            throw new ArgumentException($"A value of '{Name}' is a {ValueType.Name}, not a {value.GetType().Name}.", parameter);
        }
    }

    /// <summary>Hashes a value of the type with its equality.</summary>
    internal abstract int HashValue(object value);
}

/// <summary>A type of item component whose values are of type <typeparamref name="T"/>.</summary>
/// <typeparam name="T">
/// The type of the values. Values are immutable: a stack that changes a
/// value gets a new set of components. Use a record, a read-only struct, or
/// another type that never changes once built.
/// </typeparam>
public sealed class ItemComponentType<T> : ItemComponentType
    where T : notnull
{
    private readonly Func<ComponentValues, T> _read;
    private readonly ItemComponentSerializer<T>? _serializer;

    internal ItemComponentType(
        string name,
        string moduleId,
        int id,
        Func<ComponentValues, T> read,
        IEqualityComparer<T> equality,
        ItemComponentSerializer<T>? serializer,
        uint version)
        : base(name, moduleId, id, typeof(T), version)
    {
        _read = read;
        _serializer = serializer;
        Equality = equality;
    }

    /// <summary>
    /// Gets the equality of the values: two stacks merge only when their
    /// components are equal by it.
    /// </summary>
    public IEqualityComparer<T> Equality { get; }

    /// <summary>Writes a value as the bytes of its protobuf message.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The bytes, which <see cref="ReadValue(ReadOnlySpan{byte}, uint)"/> reads back with <see cref="ItemComponentType.Version"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ItemComponentNotSerializableException">The type has no converter.</exception>
    public ByteString WriteValue(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        CheckSerializable(Version);
        return _serializer!.Write(value);
    }

    /// <summary>Reads a value from the bytes of its protobuf message.</summary>
    /// <param name="data">The bytes, as <see cref="WriteValue(T)"/> wrote them.</param>
    /// <param name="version">The version of the type that wrote the bytes, from 1 on; it can be older than <see cref="ItemComponentType.Version"/>.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is 0.</exception>
    /// <exception cref="ItemComponentNotSerializableException">The type has no converter.</exception>
    /// <exception cref="InvalidProtocolBufferException">The bytes are not a valid message.</exception>
    public new T ReadValue(ReadOnlySpan<byte> data, uint version)
    {
        CheckSerializable(version);
        return _serializer!.Read(data, version);
    }

    internal override object Read(ComponentValues values) => _read(values);

    private protected override ByteString WriteObject(object value) => WriteValue((T)value);

    private protected override object ReadObject(ReadOnlySpan<byte> data, uint version) => ReadValue(data, version);

    internal override bool ValuesEqual(object left, object right) => Equality.Equals((T)left, (T)right);

    internal override int HashValue(object value) => Equality.GetHashCode((T)value);
}

/// <summary>Writes and reads the values of a component type, whatever its message.</summary>
/// <typeparam name="T">The type of the values.</typeparam>
internal abstract class ItemComponentSerializer<T>
    where T : notnull
{
    /// <summary>Writes a value as the bytes of its message.</summary>
    public abstract ByteString Write(T value);

    /// <summary>Parses the bytes of a message and converts it to a value.</summary>
    public abstract T Read(ReadOnlySpan<byte> data, uint version);
}

/// <summary>Writes and reads the values of a component type through the converter of its message.</summary>
/// <typeparam name="T">The type of the values.</typeparam>
/// <typeparam name="TMessage">The protobuf message.</typeparam>
internal sealed class ItemComponentSerializer<T, TMessage>(string name, IItemComponentConverter<T, TMessage> converter) : ItemComponentSerializer<T>
    where T : notnull
    where TMessage : IMessage<TMessage>, new()
{
    private readonly MessageParser<TMessage> _parser = new(static () => new TMessage());

    public override ByteString Write(T value)
    {
        TMessage message = converter.Write(value);
        if (message is null)
        {
            throw new InvalidOperationException($"The converter of the item component '{name}' returned no message.");
        }

        return message.ToByteString();
    }

    public override T Read(ReadOnlySpan<byte> data, uint version) =>
        converter.Read(_parser.ParseFrom(data), version);
}
