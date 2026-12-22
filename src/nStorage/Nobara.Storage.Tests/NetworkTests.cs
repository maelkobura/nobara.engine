// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Network;
using Nobara.Storage.Records;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>Stacks between a server and a client whose indices of items and of component types differ.</summary>
public sealed class NetworkTests : IDisposable
{
    private static readonly Sword Fancy = new("Fancy", ["fire", "ice"], 3);

    private readonly StoragePair _pair = StoragePair.Start(client =>
    {
        client.Acorns = true;
        client.ExtraComponent = true;
    });

    public void Dispose() => _pair.Dispose();

    private StorageHarness Server => _pair.Server;

    private StorageHarness Client => _pair.Client;

    private static bool RoundTrip(StorageHarness from, NetworkConnection outgoing, StorageHarness to, NetworkConnection incoming, in ItemStack stack, out ItemStack read, out int bytes)
    {
        Span<byte> buffer = stackalloc byte[256];
        var writer = new BitWriter(buffer);
        from.Stacks.Write(ref writer, stack, outgoing);
        bytes = writer.BytesWritten;
        var reader = new BitReader(writer.WrittenSpan);
        return to.Stacks.TryRead(ref reader, incoming, out read) && !reader.HasError;
    }

    [Fact]
    public void AStackGoesFromTheServerToTheClientAndBack()
    {
        ItemStack stack = Server.Stacks.Create(Server.Item(Blade), 5).With(Server.Probe.Sword, Fancy).Without(Server.Probe.Mark).With(Server.Stacks.Size, new ItemSize(1, 2));

        Assert.True(RoundTrip(Server, _pair.ServerConnection, Client, _pair.ClientConnection, stack, out ItemStack received, out _));
        Assert.True(RoundTrip(Client, _pair.ClientConnection, Server, _pair.ServerConnection, received, out ItemStack back, out _));

        Assert.NotEqual(stack.Item.Index, received.Item.Index);
        Assert.Same(Client.Item(Blade), received.Item);
        Assert.Equal(5, received.Count);
        Assert.Equal(Fancy, received.Components.Get(Client.Probe.Sword), Sword.Equality);
        Assert.False(received.Components.Contains(Client.Probe.Mark));
        Assert.Equal(new ItemSize(1, 2), received.Components.Get(Client.Stacks.Size));
        Assert.Same(Client.Stacks.Create(Client.Item(Blade), 5).With(Client.Probe.Sword, Fancy).Without(Client.Probe.Mark).With(Client.Stacks.Size, new ItemSize(1, 2)).Differences, received.Differences);
        Assert.Equal(stack, back);
    }

    [Fact]
    public void TheClientReceivesAPlaceholderAndItsCountForAnUnknownItem()
    {
        ItemStack stack = Server.Stacks.FromRecord(new ItemStackRecord
        {
            Item = "item:example.gone.wand",
            Count = 500,
            Components = { new StackComponentRecord { Name = "example.gone.charm", Version = 1, Value = ByteString.CopyFrom(1, 2, 3) } },
        });

        Assert.True(RoundTrip(Server, _pair.ServerConnection, Client, _pair.ClientConnection, stack, out ItemStack received, out int bytes));

        Assert.Equal(500, received.Count);
        Assert.Same(Client.Registry.Placeholder, received.Item);
        Assert.Null(received.Differences.OriginalItem);
        Assert.False(received.CanStackWith(received));
        Assert.True(bytes <= 5, $"{bytes} bytes");
    }

    [Fact]
    public void TheEmptyStackTakesOneByte()
    {
        Assert.True(RoundTrip(Server, _pair.ServerConnection, Client, _pair.ClientConnection, ItemStack.Empty, out ItemStack read, out int bytes));

        Assert.Equal(1, bytes);
        Assert.True(read.IsEmpty);
    }

    [Fact]
    public void TheClientReceivesTheIdentityThatTheServerGave()
    {
        ItemStack relic = Server.Stacks.Create(Server.Item(Relic));

        Assert.True(RoundTrip(Server, _pair.ServerConnection, Client, _pair.ClientConnection, relic, out ItemStack read, out _));

        Assert.NotNull(relic.Identity);
        Assert.Equal(relic.Identity, read.Identity);
        Assert.Equal(1, read.MaxCount);
    }

    [Fact]
    public void AConnectedClientGivesNoIdentity()
    {
        ItemStack relic = Client.Stacks.Create(Client.Item(Relic));

        Assert.Equal(NetworkRole.Client, Client.Network.Role);
        Assert.Null(relic.Identity);
        Assert.Equal(1, relic.MaxCount);
        Assert.Throws<InvalidOperationException>(() => Client.Stacks.AssignIdentity(relic));
        Assert.Equal(1ul, Client.Stacks.NextIdentity);
    }

    [Fact]
    public void TheComponentsOfAbsentModulesStayOnTheServer()
    {
        ItemStackRecord record = Server.Stacks.ToRecord(Server.Stacks.Create(Server.Item(Pebble), 7));
        record.Components.Add(new StackComponentRecord { Name = "example.gone.charm", Version = 1, Value = ByteString.CopyFrom(1, 2) });
        ItemStack stack = Server.Stacks.FromRecord(record);

        Assert.True(RoundTrip(Server, _pair.ServerConnection, Client, _pair.ClientConnection, stack, out ItemStack read, out _));

        Assert.Single(stack.Differences.Unknown);
        Assert.Empty(read.Differences.Unknown);
        Assert.Same(Client.Stacks.Create(Client.Item(Pebble), 7).Differences, read.Differences);
    }

    [Fact]
    public void TheServerRefusesWhatItLacks()
    {
        ItemStack acorn = Client.Stacks.Create(Client.Item(ClientAcorn));
        ItemStack extra = Client.Stacks.Create(Client.Item(Pebble)).With(Client.Probe.Extra!, false);

        Assert.Throws<InvalidOperationException>(() => RoundTrip(Client, _pair.ClientConnection, Server, _pair.ServerConnection, acorn, out _, out _));
        Assert.Throws<InvalidOperationException>(() => RoundTrip(Client, _pair.ClientConnection, Server, _pair.ServerConnection, extra, out _, out _));
    }

    [Fact]
    public void InvalidBytesFailTheReader()
    {
        Span<byte> buffer = stackalloc byte[64];
        var writer = new BitWriter(buffer);
        writer.WriteVarUInt32(1000);
        writer.WriteVarUInt32(1);
        writer.WriteVarUInt32(0);
        writer.WriteVarUInt32(0);
        var reader = new BitReader(writer.WrittenSpan);

        Assert.False(Client.Stacks.TryRead(ref reader, _pair.ClientConnection, out ItemStack read));
        Assert.True(reader.HasError);
        Assert.True(read.IsEmpty);

        var truncated = new BitReader(ReadOnlySpan<byte>.Empty);
        Assert.False(Client.Stacks.TryRead(ref truncated, _pair.ClientConnection, out _));
    }

    [Fact]
    public void TheServerRefusesAnIdentityThatAClientSends()
    {
        ItemStack relic = Server.Stacks.Create(Server.Item(Relic));
        Assert.True(RoundTrip(Server, _pair.ServerConnection, Client, _pair.ClientConnection, relic, out ItemStack received, out _));
        Assert.NotNull(received.Identity);

        Assert.False(RoundTrip(Client, _pair.ClientConnection, Server, _pair.ServerConnection, received, out ItemStack forged, out _));
        Assert.True(forged.IsEmpty);
    }

    [Fact]
    public void EverySideRefusesMoreItemsThanTheMaximumOfTheItem()
    {
        Assert.True(TryReadBlades(Server, _pair.ServerConnection, 16, out ItemStack full));
        Assert.Equal(16, full.Count);

        Assert.False(TryReadBlades(Server, _pair.ServerConnection, 17, out ItemStack onServer));
        Assert.False(TryReadBlades(Client, _pair.ClientConnection, 17, out ItemStack onClient));
        Assert.True(onServer.IsEmpty);
        Assert.True(onClient.IsEmpty);
    }

    // Writes by hand a stack of blades without differences, with the index of the server, as Write does.
    private bool TryReadBlades(StorageHarness to, NetworkConnection incoming, uint count, out ItemStack read)
    {
        Span<byte> buffer = stackalloc byte[64];
        var writer = new BitWriter(buffer);
        writer.WriteVarUInt32((uint)Server.Item(Blade).Index + 1);
        writer.WriteVarUInt32(count);
        writer.WriteVarUInt32(0);
        writer.WriteVarUInt32(0);
        var reader = new BitReader(writer.WrittenSpan);
        bool ok = to.Stacks.TryRead(ref reader, incoming, out read);
        Assert.Equal(!ok, reader.HasError);
        return ok;
    }
}
