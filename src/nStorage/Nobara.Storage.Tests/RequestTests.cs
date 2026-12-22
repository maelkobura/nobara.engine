// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>What a server does with the bytes of a client that nothing guarantees.</summary>
public sealed class RequestTests : IDisposable
{
    // The numbers of the operations on the wire: 0 is a move.
    private const int Split = 1;
    private const int Merge = 2;
    private const int Rotate = 4;

    private readonly InventoryRig _rig = new();
    private readonly Inventory _chest;
    private readonly uint _object;

    public RequestTests()
    {
        (_chest, _) = _rig.Open(InventoryAccess.Viewer);
        _rig.Fill(_chest["main"].Slot(0), Pebble, 5);
        _rig.Fill(_chest["pocket"].Slot(0), Pebble, 5);
        _rig.Pair.Pump();
        _object = _chest.Views!.Partial!.Id.Value;
        _rig.Log.Clear();
    }

    private delegate void WriteRequest(ref BitWriter writer);

    public void Dispose() => _rig.Dispose();

    // Sends bytes as a client would, without the checks of nStorage on that side.
    private void Send(WriteRequest write, bool expectMalformed)
    {
        var writer = new BitWriter(new byte[InventoryWire.MaxRequestSize]);
        write(ref writer);
        Assert.False(writer.HasError);
        Send(writer.WrittenSpan, expectMalformed);
    }

    private void Send(ReadOnlySpan<byte> bytes, bool expectMalformed)
    {
        string before = InventoryRig.Describe(_chest);
        long rejected = _rig.Pair.ServerConnection.RejectedMessages;
        INetworkObjects objects = _rig.Pair.Client.Network.Objects;
        Assert.NotEqual(0u, objects.SendIntent(_rig.ClientSide.Wire.Request, new ReplicatedObjectId(_object), bytes));
        _rig.Pair.Pump();

        Assert.Equal(before, InventoryRig.Describe(_chest));
        Assert.Equal(expectMalformed ? 1 : 0, _rig.Pair.ServerConnection.RejectedMessages - rejected);
        Assert.Equal(5, _rig.Copy(_chest)["main"][0].Count);
    }

    // One inventory, no version, one operation.
    private void Header(ref BitWriter writer, uint? target = null, uint operations = 1)
    {
        writer.WriteVarUInt32(1);
        writer.WriteVarUInt32(target ?? _object);
        writer.WriteVarUInt32(0);
        writer.WriteVarUInt32(operations);
    }

    private static void Slot(ref BitWriter writer, uint inventory, uint section, uint number)
    {
        writer.WriteVarUInt32(inventory);
        writer.WriteVarUInt32(section);
        writer.WriteVarUInt32(number);
    }

    private static void Move(ref BitWriter writer, uint count = 1)
    {
        writer.WriteVarUInt32(count);
        writer.WriteRanged(0, 0, 2);
        writer.WriteBool(false);
    }

    private void SendMove((uint Inventory, uint Section, uint Number) from, (uint Inventory, uint Section, uint Number) to, bool malformed, uint? target = null, uint count = 1) =>
        Send((ref BitWriter w) =>
        {
            Header(ref w, target);
            w.WriteRanged(0, 0, 4);
            Slot(ref w, from.Inventory, from.Section, from.Number);
            Slot(ref w, to.Inventory, to.Section, to.Number);
            Move(ref w, count);
        }, malformed);

    [Fact]
    public void ARequestOnWhatTheClientDoesNotReceiveIsRefused()
    {
        // An inventory that exists, but is not open to this client; one that does not exist; the pocket of the owner.
        Inventory other = _rig.CreateChest();
        (_, NetworkConnection connection) = _rig.Pair.Join(InventoryRig.Configure);
        _rig.Pair.Server.Inventories.Open(other, connection, InventoryAccess.Owner);
        uint hidden = other.Views!.Whole!.Id.Value;

        SendMove((0, 0, 1), (0, 0, 2), malformed: false, target: hidden);
        SendMove((0, 0, 1), (0, 0, 2), malformed: false, target: 9999);
        SendMove((0, 2, 1), (0, 0, 2), malformed: false);
        SendMove((0, 0, 1), (0, 2, 2), malformed: false);
    }

    [Fact]
    public void SlotsAndCountsOutOfRangeAreMalformed()
    {
        SendMove((1, 0, 1), (0, 0, 2), malformed: true);
        SendMove((0, 3, 1), (0, 0, 2), malformed: true);
        SendMove((0, 0, 10), (0, 0, 2), malformed: true);
        SendMove((0, 0, 0), (0, 0, 2), malformed: true);
        SendMove((0, 0, 1), (0, 0, uint.MaxValue), malformed: true);
        SendMove((0, 0, 1), (0, 0, 2), malformed: true, count: uint.MaxValue);
    }

    [Fact]
    public void ARequestThatIsNotATransactionIsMalformed()
    {
        Send([], expectMalformed: true);
        Send([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], expectMalformed: true);

        // No inventory, too many, no operation, too many.
        Send([0, 0, 1], expectMalformed: true);
        Send([InventoryTransaction.MaxRequestInventories + 1], expectMalformed: true);
        Send((ref BitWriter w) => Header(ref w, operations: 0), expectMalformed: true);
        Send((ref BitWriter w) => Header(ref w, operations: InventoryTransaction.MaxRequestOperations + 1), expectMalformed: true);

        // Bytes after the last operation.
        Send((ref BitWriter w) =>
        {
            Header(ref w);
            w.WriteRanged(0, 0, 4);
            Slot(ref w, 0, 0, 1);
            Slot(ref w, 0, 0, 2);
            Move(ref w);
            w.WriteBytes([0]);
        }, expectMalformed: true);
    }

    [Fact]
    public void AnOperationThatItsFieldsContradictIsMalformed()
    {
        // The rotation of a list, a split of a whole stack, a merge anywhere.
        Send((ref BitWriter w) =>
        {
            Header(ref w);
            w.WriteRanged(Rotate, 0, 4);
            Slot(ref w, 0, 0, 1);
        }, expectMalformed: true);
        Send((ref BitWriter w) =>
        {
            Header(ref w);
            w.WriteRanged(Split, 0, 4);
            Slot(ref w, 0, 0, 1);
            Slot(ref w, 0, 0, 2);
            w.WriteVarUInt32(0);
            w.WriteRanged(0, 0, 2);
        }, expectMalformed: true);
        Send((ref BitWriter w) =>
        {
            Header(ref w);
            w.WriteRanged(Merge, 0, 4);
            Slot(ref w, 0, 0, 1);
            Slot(ref w, 0, 0, 0);
            w.WriteBool(false);
        }, expectMalformed: true);
    }

    [Fact]
    public void RandomBytesNeverHarmTheServer()
    {
        // Each round is a fresh connection's worth of requests: the server closes one that sends too many malformed ones.
        var random = new Random(7);
        Inventories inventories = (Inventories)_rig.Pair.Server.Inventories;
        InventoryTransaction transaction = _rig.Server;
        byte[] bytes = new byte[64];
        int total = 10;
        for (int i = 0; i < 20_000; i++)
        {
            Span<byte> request = bytes.AsSpan(0, random.Next(bytes.Length));
            random.NextBytes(request);
            if (request.Length > 4 && random.Next(4) != 0)
            {
                // A plausible header, so that some requests reach the operations.
                (request[0], request[1], request[2], request[3]) = (1, 1, 0, (byte)random.Next(1, 4));
            }

            transaction.Clear();
            var reader = new BitReader(request);
            if (transaction.Read(ref reader, (ReplicatedObjectId _, out bool whole, out ulong others) =>
                {
                    whole = false;
                    others = 0;
                    return _chest;
                }) == IntentOutcome.Accepted)
            {
                transaction.Apply();
            }

            Assert.False(inventories.Evaluating);
        }

        Assert.Equal(total, _chest.Sections.Sum(s =>
        {
            int count = 0;
            foreach (PlacedStack placed in s.Stacks)
            {
                count += placed.Stack.Count;
            }

            return count;
        }));
    }
}
