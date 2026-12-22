# Give an inventory to a block or an entity

This guide gives an inventory to the chests, the mules, and the players of a
fictional game of arms, and one to the world itself. They are saved with what
they belong to, and what they hold drops when a chest breaks. The code
excerpts come from `src/nStorage/Nobara.Storage.Tests/Samples/Storeroom.cs`,
and the resources from `owners.nof` in the same folder, which the tests of
nStorage run.

Prerequisites:

- a module with a dependency on `nobara.storage`, and an [inventory
  layout](build-an-inventory.md#1-declare-the-layouts) for each kind of
  container;
- `nobara.blocks` and `nobara.voxel` for blocks, `nobara.entity` for entities,
  and `nobara.save` for players and for the world.

## 1. Name the layout in the block

The free property `Inventory` of a block names its layout. Every block of this
type can then have an inventory of its own:

```xml
<Block>
  <Name>Chest</Name>
  <Properties>
    <Inventory>inventory:example.arms.chest</Inventory>
  </Properties>
  <Content>
    <Shape>shape:nobara.cube</Shape>
  </Content>
</Block>
```

## 2. Name the layout in the entity

An entity declares the component `nobara.storage.inventory`:

```xml
<Entity>
  <Name>Mule</Name>
  <Content>
    <Component ref="nobara.storage.inventory">
      <Layout>inventory:example.arms.bag</Layout>
    </Component>
  </Content>
</Entity>
```

An entity with this component is saved with its chunk when nSave is present.

## 3. Open the inventory

On the server, the module resolves the services while it initializes:

```csharp
_inventories = context.Resolve<IInventories>();
_owners = context.Resolve<IInventoryOwners>();
_transfers = context.Resolve<IItemTransfers>();
```

`InventoryOwner.OfBlock` and `InventoryOwner.OfEntity` name what has the
inventory. `GetLayout` tells whether its definition names one, and
`GetOrCreate` makes the inventory at its first use:

```csharp
public InventoryView? Open(NetworkConnection connection, InventoryOwner owner)
{
    if (_owners.GetLayout(owner) is null)
    {
        return null;
    }

    return _inventories.Open(_owners.GetOrCreate(owner), connection, InventoryAccess.Viewer);
}
```

A chest that nobody opened holds no inventory, and takes no memory. Any cell
of a block of several cells names the whole block.

Do not keep the `Inventory` for longer than you use it: it closes when the
chunk of the chest leaves memory, and the chest has another object when it is
back. Keep the `InventoryOwner`, and ask again. The view of the client closes
by itself.

## 4. Give a bag to each player, and a vault to a guild

A player has inventories by name, which come back when they do, whatever
became of their entity. The world has some by key. Nothing defines their
layout, so the game gives it:

```csharp
public Inventory GetBag(NetworkPlayer player, InventoryLayout layout) =>
    _owners.GetOrCreate(InventoryOwner.OfPlayer(player.Identity.Uuid, "example.arms.bag"), layout);
```

```csharp
public Inventory GetVault(int guild, InventoryLayout layout) =>
    _owners.GetOrCreate(InventoryOwner.OfKey($"example.arms.vault/{guild}"), layout);
```

Start each name with the identifier of your module, so that two modules never
share an inventory by accident. When a guild is dissolved,
`IInventoryOwners.Destroy` removes its vault. The vaults are there once the
session started, not before.

## 5. Drop the content of a broken chest

When the chest breaks or the mule dies, the game decides what becomes of the
items. Without a subscriber, they are lost:

```csharp
_owners.SubscribeDestroyed(context, OnDestroyed);
```

```csharp
private void OnDestroyed(InventoryRemains remains)
{
    if (remains.Place is not { } place)
    {
        return;
    }

    foreach (ItemStack stack in remains.Stacks)
    {
        _drop(place, stack);
    }
}
```

The handler runs at the start of the next frame, outside the simulation tick:
it may create entities or move the items to another inventory. A chunk that
leaves memory calls nobody.

> [!IMPORTANT]
> Replacing the state of a block, such as a lid that opens, removes its block
> data, and the inventory with it. Set `BlockBatch.PreserveData` for a change
> that keeps the block.

## 6. Move items without a player

A hopper knows neither the sections nor the slots of what is around it. The
[access API](../explanation/glossary.md#access-api) moves items between whole
inventories, and respects their rules:

```csharp
public bool Pour(InventoryOwner chest, InventoryOwner under)
{
    if (!_owners.TryGet(chest, out Inventory? from) || _owners.GetLayout(under) is null)
    {
        return false;
    }

    Inventory to = _owners.GetOrCreate(under);
    return _transfers.Move(from, to, 1, new AccessContext(BlockFace.Down, this), AccessMode.Apply) == 1;
}
```

`TryGet` creates nothing: a chest without an inventory is an empty chest. A
tick system that runs this code declares that it writes
`IVoxelWorlds.ChunkAccess`, since `GetOrCreate` may change the chunk, and the
component `nobara.storage.inventory` when it also pours into entities.

## See also

- [nStorage](../../src/nStorage/README.md#attached-inventories), what each
  kind of owner needs, and when an inventory closes.
- [Open a shared container](open-a-shared-container.md), what the client
  shows.
- [The inventory records](../reference/formats/inventory-record.md), what a
  save holds.
