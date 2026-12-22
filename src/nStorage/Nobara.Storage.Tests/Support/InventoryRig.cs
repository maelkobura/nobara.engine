// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests.Support;

/// <summary>A server and a client whose indices differ, a layout with a list, a grid, and a pocket for the owner, and what the client heard.</summary>
internal sealed class InventoryRig : IDisposable
{
    private const string Layouts = """
        <Inventory><Name>Crate</Name><Content>
          <Section name="main" layout="list" size="9">
            <Slot index="7" insert="false"/>
          </Section>
          <Section name="bag" layout="grid" width="6" height="4"/>
          <Section name="pocket" layout="list" size="2" ownerOnly="true"/>
        </Content></Inventory>
        """;

    public InventoryRig()
    {
        Pair = StoragePair.Start(
            client =>
            {
                client.Acorns = true;
                client.ExtraComponent = true;
                client.Nof = ItemsNof + Layouts;
            },
            server => server.Nof = ItemsNof + Layouts);
        Server = Pair.Server.Inventories.CreateTransaction();
        Client = Pair.Client.Inventories.CreateTransaction();
        Pair.Client.Inventories.Receive(Pair.Client.Probe.Context, new Recorder(Log));
        Changes = Pair.Client.Inventories.Subscribe(Pair.Client.Probe.Context, (in InventoryChanges changes) =>
            Log.Add($"changed {changes.Inventory.Id} {changes.Cause.Name} {string.Join(' ', changes.Slots.ToArray().Select(s => $"{s.Section.Name}[{s.Slot}]"))}"));
    }

    public StoragePair Pair { get; }

    /// <summary>Gets a transaction of the server.</summary>
    public InventoryTransaction Server { get; }

    /// <summary>Gets a transaction of the client.</summary>
    public InventoryTransaction Client { get; }

    /// <summary>Gets the subscription that writes the changes in <see cref="Log"/>.</summary>
    public InventoryRegistration Changes { get; }

    /// <summary>Gets what the receiver and the subscriber of the client heard, in order.</summary>
    public List<string> Log { get; } = [];

    public InventoryServer ServerSide => ((Inventories)Pair.Server.Inventories).Server!;

    public InventoryClient ClientSide => ((Inventories)Pair.Client.Inventories).Client!;

    public static void Configure(StorageHarness client) => client.Nof = ItemsNof + Layouts;

    /// <summary>Checks that a client shows what the server holds, item by item.</summary>
    public static void AssertSame(Inventory server, Inventory client)
    {
        Assert.Equal(Describe(server), Describe(client));
        Assert.Equal(server.Version, client.Version);
    }

    /// <summary>Describes every stack and its place, with identifiers that both sides share.</summary>
    public static string Describe(Inventory inventory) => string.Join(' ', inventory.Sections.SelectMany(section => Enumerable.Range(0, section.Size).Select(slot =>
        section.TryGetStack(slot, out PlacedStack p) ? $"{section.Name}[{slot}]={p.Slot}:{p.Stack.Item.ObjectId}x{p.Stack.Count}{(p.IsRotated ? "r" : "")}" : "-")));

    public Inventory CreateChest() => Pair.Server.Inventories.Create(Pair.Server.Inventories.GetLayout("inventory:example.arms.crate"));

    /// <summary>Gets the inventory of the client for one of the server.</summary>
    public Inventory Copy(Inventory inventory)
    {
        Assert.True(Pair.Client.Inventories.TryGetReceived(inventory.Id, out Inventory? copy));
        return copy;
    }

    /// <summary>Creates a chest that the client has open, and returns both ends of it.</summary>
    public (Inventory Server, Inventory Client) Open(InventoryAccess access = InventoryAccess.Owner)
    {
        Inventory chest = CreateChest();
        Pair.Server.Inventories.Open(chest, Pair.ServerConnection, access);
        Pair.Pump();
        Log.Clear();
        return (chest, Copy(chest));
    }

    /// <summary>Puts items in a slot, on the server.</summary>
    public void Fill(InventorySlot slot, string item, int count) => Fill(slot, Pair.Server.Stacks.Create(Pair.Server.Item(item), count));

    public void Fill(InventorySlot slot, in ItemStack stack)
    {
        Server.Clear();
        Server.Insert(slot, stack);
        Assert.True(Server.Apply().IsAccepted);
    }

    public void Dispose() => Pair.Dispose();
}

/// <summary>Writes what a client hears of its inventories.</summary>
internal sealed class Recorder(List<string> log) : IInventoryReceiver
{
    public void OnOpened(Inventory inventory) => log.Add($"opened {inventory.Id}");

    public void OnClosed(Inventory inventory) => log.Add($"closed {inventory.Id}");

    public void OnRequestSettled(uint request, bool accepted) => log.Add($"settled {request} {accepted}");
}
