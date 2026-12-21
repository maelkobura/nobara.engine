// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Items.Tests.Schemas;
using Nobara.Items.Tests.Support;

namespace Nobara.Items.Tests;

public sealed class PersistenceTests : IDisposable
{
    private readonly ItemsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    internal sealed record Sword(string Name, IReadOnlyList<string> Enchantments, int Wear);

    private sealed class SwordEquality : IEqualityComparer<Sword>
    {
        public bool Equals(Sword? x, Sword? y) =>
            x is not null && y is not null && x.Name == y.Name && x.Wear == y.Wear && x.Enchantments.SequenceEqual(y.Enchantments);

        public int GetHashCode(Sword obj) => HashCode.Combine(obj.Name, obj.Wear);
    }

    /// <summary>Writes the wear as is; before version 2 it was stored ten times smaller.</summary>
    private sealed class SwordConverter : IItemComponentConverter<Sword, SwordState>
    {
        public List<uint> Versions { get; } = [];

        public SwordState Write(Sword value)
        {
            var message = new SwordState { Name = value.Name, Wear = value.Wear };
            message.Enchantments.AddRange(value.Enchantments);
            return message;
        }

        public Sword Read(SwordState message, uint version)
        {
            Versions.Add(version);
            return new Sword(message.Name, [.. message.Enchantments], version < 2 ? message.Wear * 10 : message.Wear);
        }
    }

    private static readonly Sword Excalibur = new("Excalibur", ["sharpness", "unbreaking"], 7);

    private T Register<T>(Func<Probe, T> register)
    {
        T result = default!;
        _harness.Module("example.arms", behavior: p => p.OnInitialize = probe => result = register(probe));
        using Engine engine = _harness.Start();
        return result;
    }

    private static ItemComponentType<Sword> RegisterSword(Probe probe, SwordConverter converter, uint version) =>
        probe.Registry.RegisterComponent(
            probe.Context,
            "example.arms.sword",
            _ => Excalibur,
            new SwordEquality(),
            converter,
            version);

    private static ItemComponentType<Sword> RegisterPlainSword(Probe probe) =>
        probe.Registry.RegisterComponent(probe.Context, "example.arms.sword", _ => Excalibur, new SwordEquality());

    [Fact]
    public void AValueWithAStringAndAListMakesTheRoundTrip()
    {
        var converter = new SwordConverter();
        ItemComponentType<Sword> sword = Register(probe => RegisterSword(probe, converter, version: 2));

        Assert.True(sword.IsSerializable);
        Assert.Equal(2u, sword.Version);
        ByteString bytes = sword.WriteValue(Excalibur);
        Sword read = sword.ReadValue(bytes.Span, sword.Version);

        Assert.Equal(Excalibur, read, sword.Equality);
        Assert.Equal("Excalibur", SwordState.Parser.ParseFrom(bytes).Name);
    }

    [Fact]
    public void TheUntypedMembersWriteAndReadTheSameBytes()
    {
        var converter = new SwordConverter();
        ItemComponentType type = Register(probe => RegisterSword(probe, converter, version: 2));

        ByteString bytes = type.WriteValue((object)Excalibur);
        object read = type.ReadValue(bytes.Span, type.Version);

        Assert.Equal(Excalibur, Assert.IsType<Sword>(read), new SwordEquality());
        Assert.Throws<ArgumentException>(() => type.WriteValue("not a sword"));
        Assert.Throws<ArgumentNullException>(() => type.WriteValue(null!));
    }

    [Fact]
    public void TheConverterReceivesTheVersionThatWroteTheValue()
    {
        var converter = new SwordConverter();
        ItemComponentType<Sword> sword = Register(probe => RegisterSword(probe, converter, version: 2));
        ByteString old = new SwordState { Name = "Rusty", Wear = 3 }.ToByteString();

        Sword read = sword.ReadValue(old.Span, 1);

        Assert.Equal(2u, sword.Version);
        Assert.Equal([1u], converter.Versions);
        Assert.Equal(30, read.Wear);
    }

    [Fact]
    public void TheVersionIsOneByDefault()
    {
        ItemComponentType<Sword> sword = Register(probe => probe.Registry.RegisterComponent(
            probe.Context, "example.arms.sword", _ => Excalibur, new SwordEquality(), new SwordConverter()));

        Assert.Equal(1u, sword.Version);
    }

    [Fact]
    public void ATypeWithoutConverterIsNotSerializableAndSaysWhich()
    {
        ItemComponentType<Sword> sword = Register(RegisterPlainSword);

        Assert.False(sword.IsSerializable);
        Assert.Equal(0u, sword.Version);
        var write = Assert.Throws<ItemComponentNotSerializableException>(() => sword.WriteValue(Excalibur));
        var writeObject = Assert.Throws<ItemComponentNotSerializableException>(() => ((ItemComponentType)sword).WriteValue((object)Excalibur));
        var read = Assert.Throws<ItemComponentNotSerializableException>(() => sword.ReadValue([], 1));
        Assert.Equal("example.arms.sword", write.ComponentName);
        Assert.Contains("'example.arms.sword'", writeObject.Message, StringComparison.Ordinal);
        Assert.Equal("example.arms.sword", read.ComponentName);
    }

    [Fact]
    public void VersionZeroIsRefused()
    {
        var converter = new SwordConverter();
        Exception? register = null;
        ItemComponentType<Sword> sword = Register(probe =>
        {
            register = Record.Exception(() => RegisterSword(probe, converter, version: 0));
            return RegisterSword(probe, converter, version: 2);
        });

        Assert.IsType<ArgumentOutOfRangeException>(register);
        Assert.Throws<ArgumentOutOfRangeException>(() => sword.ReadValue(sword.WriteValue(Excalibur).Span, 0));
        Assert.Empty(converter.Versions);
    }

    [Fact]
    public void InvalidBytesFailToParse()
    {
        ItemComponentType<Sword> sword = Register(probe => RegisterSword(probe, new SwordConverter(), version: 2));

        Assert.Throws<InvalidProtocolBufferException>(() => sword.ReadValue([0xFF, 0xFF, 0xFF], 1));
    }

    [Fact]
    public void TheRegistrationWithoutConverterKeepsItsRules()
    {
        Exception? twice = null;
        Exception? wrongPrefix = null;
        ItemComponentType<Sword> sword = Register(probe =>
        {
            ItemComponentType<Sword> plain = RegisterPlainSword(probe);
            twice = Record.Exception(() => RegisterSword(probe, new SwordConverter(), version: 2));
            wrongPrefix = Record.Exception(() => probe.Registry.RegisterComponent(
                probe.Context, "example.tools.sword", _ => Excalibur, new SwordEquality(), new SwordConverter()));
            return plain;
        });

        Assert.Equal(typeof(Sword), sword.ValueType);
        Assert.False(sword.IsSerializable);
        Assert.IsType<ArgumentException>(twice);
        Assert.IsType<ArgumentException>(wrongPrefix);
    }
}
