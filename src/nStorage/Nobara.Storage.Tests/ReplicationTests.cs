// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Network;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>The inventories that a server opens to its clients: their content, the changes, the hidden sections, and the end.</summary>
public sealed class ReplicationTests : IDisposable
{
    private readonly InventoryRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private StoragePair Pair => _rig.Pair;

    [Fact]
    public void AClientReceivesTheContentThenEachChange()
    {
        Inventory chest = _rig.CreateChest();
        _rig.Fill(chest["main"].Slot(2), Blade, 5);
        _rig.Fill(chest["bag"].Cell(1, 0), Chest, 1);

        InventoryView view = Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Viewer);
        _rig.Fill(chest["main"].Slot(0), Pebble, 3);
        Pair.Pump();

        Inventory copy = _rig.Copy(chest);
        Assert.Equal([$"opened {chest.Id}"], _rig.Log);
        Assert.Equal((true, false, chest.Version), (copy.IsReceived, copy.IsClosed, copy.Version));
        Assert.Equal("inventory:example.arms.crate", copy.Layout.ObjectId);
        InventoryRig.AssertSame(chest, copy);
        Assert.Equal((false, InventoryAccess.Viewer, Pair.ServerConnection), (view.IsRevoked, view.Access, view.Connection));

        _rig.Fill(chest["main"].Slot(0), Pebble, 4);
        _rig.Server.Clear();
        _rig.Server.Rotate(chest["bag"].Cell(2, 2));
        _rig.Server.Move(chest["main"].Slot(2), chest["main"].Slot(8));
        Assert.True(_rig.Server.Apply().IsAccepted);
        Pair.Pump();

        InventoryRig.AssertSame(chest, copy);
        Assert.Equal((7, 5), (copy["main"][0].Count, copy["main"][8].Count));

        // One batch per frame of the server, with the net change of each slot.
        Assert.Equal([$"opened {chest.Id}", $"changed {chest.Id} {InventoryCause.Received} main[0] main[2] main[8] bag[1]"], _rig.Log.Select(Sorted));
    }

    // The slots of a batch, in the order of their names.
    private static string Sorted(string entry)
    {
        string[] words = entry.Split(' ');
        return string.Join(' ', words.Take(3).Concat(words.Skip(3).OrderByDescending(w => w[0]).ThenBy(w => w, StringComparer.Ordinal)));
    }

    [Fact]
    public void StacksThatExchangeTheirCellsInAGridArriveWhereTheyAre()
    {
        Inventory chest = _rig.CreateChest();
        _rig.Fill(chest["bag"].Cell(0, 0), Chest, 1);
        _rig.Fill(chest["bag"].Cell(4, 0), Pebble, 9);
        Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Viewer);
        Pair.Pump();

        // The chest takes cells that the pebbles leave, and the other way round.
        _rig.Server.Clear();
        _rig.Server.Move(chest["bag"].Cell(4, 0), chest["main"].Slot(0));
        _rig.Server.Move(chest["bag"].Cell(0, 0), chest["bag"].Cell(3, 0));
        _rig.Server.Move(chest["main"].Slot(0), chest["bag"].Cell(1, 1));
        Assert.True(_rig.Server.Apply().IsAccepted);
        Pair.Pump();

        InventoryRig.AssertSame(chest, _rig.Copy(chest));
        Assert.DoesNotContain(Pair.Client.Log.Entries, e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public void TheSectionsOfTheOwnerStayOnTheServerForTheOthers()
    {
        (StorageHarness other, NetworkConnection connection) = Pair.Join(InventoryRig.Configure);
        Inventory chest = _rig.CreateChest();
        _rig.Fill(chest["pocket"].Slot(0), Blade, 2);
        Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Owner);
        Pair.Server.Inventories.Open(chest, connection, InventoryAccess.Viewer);
        _rig.Fill(chest["pocket"].Slot(1), Pebble, 6);
        Pair.Pump();

        Inventory owned = _rig.Copy(chest);
        Assert.True(other.Inventories.TryGetReceived(chest.Id, out Inventory? searched));
        InventoryRig.AssertSame(chest, owned);
        Assert.False(owned["pocket"].IsHidden);
        Assert.True(searched["pocket"].IsHidden);
        Assert.Equal((0, 0), (searched["pocket"][0].Count, searched["pocket"][1].Count));
        Assert.Equal(chest.Version, searched.Version);

        // It names the section all the same: the client refuses, and so would the server.
        InventoryTransaction steal = other.Inventories.CreateTransaction();
        steal.Move(searched["pocket"].Slot(0), searched["main"]);
        Assert.Equal(new TransactionResult(TransactionRefusal.Hidden, 0), steal.Apply());
    }

    [Fact]
    public void AnInventoryIsReceivedOnceWithTheWidestAccessOfItsViews()
    {
        Inventory bag = _rig.CreateChest();
        _rig.Fill(bag["main"].Slot(0), Pebble, 1);
        _rig.Fill(bag["pocket"].Slot(0), Blade, 2);
        IInventories server = Pair.Server.Inventories;

        InventoryView viewer = server.Open(bag, Pair.ServerConnection, InventoryAccess.Viewer);
        Pair.Pump();
        Inventory copy = _rig.Copy(bag);
        Assert.True(copy["pocket"].IsHidden);

        InventoryView owner = server.Open(bag, Pair.ServerConnection, InventoryAccess.Owner);
        Pair.Pump();
        Assert.Same(copy, _rig.Copy(bag));
        Assert.False(copy["pocket"].IsHidden);
        InventoryRig.AssertSame(bag, copy);

        // The access grows and shrinks: the inventory stays open, and only the pocket changes.
        owner.Dispose();
        Pair.Pump();
        Assert.True(copy["pocket"].IsHidden);
        Assert.True(copy["pocket"][0].IsEmpty);
        Assert.Equal(
            [$"opened {bag.Id}", $"changed {bag.Id} {InventoryCause.Received} pocket[0]", $"changed {bag.Id} {InventoryCause.Received} pocket[0]"],
            _rig.Log);

        viewer.Dispose();
        viewer.Dispose();
        Pair.Pump();
        Assert.Equal($"closed {bag.Id}", _rig.Log[^1]);
        Assert.True(copy.IsClosed);
        Assert.True(viewer.IsRevoked);
        Assert.Empty(Pair.Client.Inventories.Received);
        Assert.Equal(0, _rig.ServerSide.ObjectCount);
        Assert.Equal(0, Pair.Server.Network.Objects.Count);

        // Open again: another object for the client, with the content of now.
        server.Open(bag, Pair.ServerConnection, InventoryAccess.Owner);
        Pair.Pump();
        Assert.NotSame(copy, _rig.Copy(bag));
        InventoryRig.AssertSame(bag, _rig.Copy(bag));
    }

    [Fact]
    public void ADisconnectionClosesEveryInventoryOnBothSides()
    {
        Inventory chest = _rig.CreateChest();
        InventoryView view = Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Owner);
        Pair.Pump();
        Inventory copy = _rig.Copy(chest);

        Pair.Client.Network.Disconnect(Pair.ClientConnection);
        Pair.Pump();

        Assert.True(view.IsRevoked);
        Assert.Equal(0, _rig.ServerSide.ObjectCount);
        Assert.True(copy.IsClosed);
        Assert.Equal($"closed {chest.Id}", _rig.Log[^1]);
        view.Dispose();
    }

    [Fact]
    public void AnInventoryOutlivesTheSessionThatShowedIt()
    {
        Inventory chest = _rig.CreateChest();
        _rig.Fill(chest["main"].Slot(0), Pebble, 1);
        InventoryView view = Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Viewer);
        Pair.Pump();

        Pair.Server.Probe.Sessions.End();
        Pair.Server.Frame();
        Pair.Server.Frame();

        // Its objects are gone with the session: a transaction sends nothing, and nothing fails.
        _rig.Fill(chest["main"].Slot(1), Pebble, 1);
        Assert.True(view.IsRevoked);
        view.Dispose();
    }

    [Fact]
    public void AStackThatCannotTravelArrivesWithTheComponentsOfItsItem()
    {
        Inventory chest = _rig.CreateChest();
        _rig.Fill(chest["main"].Slot(0), Pair.Server.Stacks.Create(Pair.Server.Item(Blade), 2).With(Pair.Server.Probe.Mark, 7));
        _rig.Fill(chest["main"].Slot(1), Pair.Server.Stacks.Create(Pair.Server.Item(Blade), 3).With(Pair.Server.Probe.Sword, new Sword(new string('x', 70_000), [], 0)));
        Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Viewer);
        Pair.Pump();

        Inventory copy = _rig.Copy(chest);
        Assert.Equal((2, 3), (copy["main"][0].Count, copy["main"][1].Count));
        Assert.Same(Pair.Client.Stacks.Create(Pair.Client.Item(Blade)).Differences, copy["main"][0].Differences);
        Assert.Same(copy["main"][0].Differences, copy["main"][1].Differences);
        Assert.Single(Pair.Server.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(Blade, StringComparison.Ordinal));
    }

    [Fact]
    public void ALayoutFromCodeIsRebuiltWithoutItsRules()
    {
        Inventory machine = Pair.Server.Inventories.Create(new InventoryLayout(SectionLayout.List("output", 2, new SlotRules { CanInsert = false }), SectionLayout.Grid("tank", 3, 2)));
        Pair.Server.Inventories.Open(machine, Pair.ServerConnection, InventoryAccess.Viewer);
        Pair.Pump();

        Inventory copy = _rig.Copy(machine);

        Assert.Null(copy.Layout.ObjectId);
        Assert.Equal(["output (list of 2)", "tank (grid of 3 × 2)"], copy.Sections.Select(s => s.ToString()));
        Assert.Null(copy["output"].Layout.Rules.CanInsert);
    }

    [Fact]
    public void EachSideKeepsItsRole()
    {
        Inventory chest = _rig.CreateChest();
        IInventories server = Pair.Server.Inventories;
        IInventories client = Pair.Client.Inventories;

        Assert.Throws<InvalidOperationException>(() => client.Open(chest, Pair.ClientConnection, InventoryAccess.Viewer));
        Assert.Throws<InvalidOperationException>(() => server.Receive(Pair.Server.Probe.Context, new Recorder([])));
        Assert.Empty(server.Received);
        Assert.False(server.TryGetReceived(chest.Id, out _));
        using (chest.AddRule("example.arms.opens", (in InventoryChanges changes) => server.Open(changes.Inventory, Pair.ServerConnection, InventoryAccess.Viewer) is not null))
        {
            _rig.Server.Clear();
            _rig.Server.Insert(chest["main"], Pair.Server.Stacks.Create(Pair.Server.Item(Pebble)));
            Assert.Throws<InvalidOperationException>(() => _rig.Server.Apply());
        }

        NetworkConnection closed = Pair.ServerConnection;
        Pair.Server.Network.Disconnect(closed);
        Assert.Throws<InvalidOperationException>(() => server.Open(chest, closed, InventoryAccess.Viewer));
        Assert.Equal(0, _rig.ServerSide.ObjectCount);
    }
}
