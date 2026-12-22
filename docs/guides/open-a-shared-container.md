# Open a shared container

This guide shows a chest to several players of a server, lets each of them
take items out of it without waiting for the network, and closes it when they
leave. It continues [Build an inventory](build-an-inventory.md), with the same
chest and the same player. The code excerpts come from
`src/nStorage/Nobara.Storage.Tests/Samples/SharedChest.cs`, which the tests of
nStorage run.

Prerequisites:

- a module with a dependency on `nobara.network` and `nobara.storage`, on the
  client and on the server;
- the inventories of a chest and of each player, created by the server, or
  [attached to them](give-an-inventory-to-a-block-or-an-entity.md).

## 1. Send each player their own inventory

The server opens an inventory to a connection. The player owns theirs, and
receives every section of it:

```csharp
public void OnPlayerEntered(NetworkConnection connection, Inventory player) => inventories.Open(player, connection, InventoryAccess.Owner);
```

The [view](../explanation/glossary.md#inventory-view) ends with the
connection: there is nothing to dispose then.

## 2. Open the chest

When a player uses the chest, the game checks on the server that they may,
such as their distance and the lock, then opens it. Several players can have
the same chest open:

```csharp
public void OnChestUsed(NetworkConnection connection, Inventory chest)
{
    OnChestLeft(connection);
    _open[connection] = inventories.Open(chest, connection, InventoryAccess.Viewer);
}
```

A `Viewer` does not receive the sections marked `ownerOnly="true"` in the
[layout](../reference/formats/inventory.md#section). Use it also for a player
who searches the bag of another one.

## 3. Close it

Dispose the view when the player closes the screen or walks away. From then
on, the server refuses the requests of this client on the chest:

```csharp
public void OnChestLeft(NetworkConnection connection)
{
    if (_open.Remove(connection, out InventoryView? view))
    {
        view.Dispose();
    }
}
```

## 4. Show it on the client

The screen implements `IInventoryReceiver`, and registers itself while its
module starts:

```csharp
inventories.Receive(context, this);
inventories.Subscribe(context, OnChanged);
```

`OnOpened` gives the inventory with its content, and `OnClosed` tells that it
is gone:

```csharp
public void OnOpened(Inventory inventory)
{
    if (inventory.Layout.ObjectId == "inventory:example.arms.player")
    {
        Player = inventory;
    }
    else
    {
        Chest = inventory;
    }
}
```

The subscriber is that of the server: it receives the slots to draw again,
whether this player changed them or another one did.

## 5. Take an item

The client applies a transaction as the server would. The screen shows the
result at once, and the server receives the [same
operations](../explanation/glossary.md#inventory-request):

```csharp
_transaction.Clear();
_transaction.Move(Chest["main"].Slot(slot), Player["bag"], TransferMode.UpTo);
return _transaction.Apply(new InventoryCause("example.arms.take")).IsAccepted;
```

A request only moves items: the client neither inserts nor extracts them. To
craft, or to drop an item in the world, send a message of the game, and let
the server apply the transaction.

## 6. React to a refusal

The server may refuse: another player took the stack first, or a rule that
only the server knows does not hold, such as the weight of the first guide.
The screen goes back to the content of the server without any code. To play a
sound or show a message, use the answer:

```csharp
public void OnRequestSettled(uint request, bool accepted) => Refused += accepted ? 0 : 1;
```

`request` is the number that `Apply` returned in `TransactionResult.Request`.

To refuse on the client at once, add the same rule there, in `OnOpened`, with
`inventory.AddRule`.

## See also

- [nStorage](../../src/nStorage/README.md#requests-of-a-client), what the
  client predicts and what the server checks.
- [Replicate an object outside the ECS](replicate-an-object-outside-the-ecs.md),
  for other objects than inventories.
