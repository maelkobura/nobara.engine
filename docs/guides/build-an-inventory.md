# Build an inventory

This guide gives a chest and a player of a fictional game of arms their
inventories, moves items between them, limits what the player carries, and
reacts to a change of equipment. The code excerpts come from
`src/nStorage/Nobara.Storage.Tests/Samples/Camp.cs`, and the resources from
`inventories.nof` in the same folder, which the tests of nStorage compile and
run.

Prerequisites:

- a module with a dependency on `nobara.items` and `nobara.storage`;
- items, as described in [the `Item` reference](../reference/formats/item.md).

nStorage defines no chest and no player inventory: it gives the parts, and
the game puts them together.

## 1. Declare the layouts

An [inventory layout](../explanation/glossary.md#inventory-layout) is a
resource, which a mod can override. The chest is one list of 27 slots:

```xml
<Inventory>
  <Name>Chest</Name>
  <Content>
    <Section name="main" layout="list" size="27"/>
  </Content>
</Inventory>
```

The player has a list, a grid where items cover the cells of their size, and
two slots of equipment with rules: the first takes helmets, the second what
the code of the game accepts.

```xml
<Inventory>
  <Name>Player</Name>
  <Content>
    <Section name="hotbar" layout="list" size="9"/>
    <Section name="bag" layout="grid" width="6" height="4"/>
    <Section name="equipment" layout="list" size="2" maxStack="1">
      <Slot index="0">
        <Accept tag="#example.arms.helmets"/>
      </Slot>
      <Slot index="1" predicate="example.arms.engraved"/>
    </Section>
  </Content>
</Inventory>
```

Every attribute is described in [the `Inventory`
reference](../reference/formats/inventory.md).

## 2. Register the predicate

The predicate that the layout names is registered while the module
initializes, on the client and on the server. It judges the item and its
components, and gives the same answer on both sides:

```csharp
_inventories = context.Resolve<IInventories>();
_inventories.RegisterPredicate(context, "example.arms.engraved", (in ItemStack stack) => stack.Components.Contains(engraving));
_transaction = _inventories.CreateTransaction();
```

The transaction is created once and used again: once it has run a few times,
it allocates nothing.

## 3. Create the inventories

The server creates an inventory from its layout. The game keeps the
reference: nStorage holds no list of them.

```csharp
public Inventory CreateChest() => _inventories.Create(_inventories.GetLayout("inventory:example.arms.chest"));
```

The inventory of the player gets a rule and a subscriber:

```csharp
Inventory player = _inventories.Create(_inventories.GetLayout("inventory:example.arms.player"));
player.AddRule("example.arms.weight", IsCarried);
player.Subscribe(context, OnPlayerChanged);
```

A layout can also come from code, with `new InventoryLayout(...)` and
`SectionLayout.List` or `SectionLayout.Grid`.

## 4. Move items

A [transaction](../explanation/glossary.md#inventory-transaction) is the only
way to change an inventory. It takes a stack out of the chest and puts it
where the bag has room. `TransferMode.UpTo` moves as many items as fit, and
leaves the others in the chest:

```csharp
_transaction.Clear();
int moved = _transaction.Move(chest["main"].Slot(slot), player["bag"], TransferMode.UpTo);
TransactionResult result = _transaction.Apply(new InventoryCause("example.arms.loot", player));
return result.IsAccepted ? _transaction.GetTransferred(moved) : 0;
```

When several operations go together, such as a trade, add them to one
transaction: they all apply, or none does.

## 5. Ask without changing anything

`Simulate` evaluates the same operations with the same rules and leaves no
trace. To know how many items a section still takes, simulate the insertion
of many:

```csharp
_transaction.Clear();
int inserted = _transaction.Insert(section, stack, count: 10_000, TransferMode.UpTo);
return _transaction.Simulate().IsAccepted ? _transaction.GetTransferred(inserted) : 0;
```

## 6. Limit what the player carries

An acceptance rule reads the inventory as the transaction would leave it, and
refuses the whole transaction by returning `false`:

```csharp
private static bool IsCarried(in InventoryChanges changes)
{
    int carried = 0;
    foreach (InventorySection section in changes.Inventory.Sections)
    {
        foreach (PlacedStack placed in section.Stacks)
        {
            carried += placed.Stack.Count;
        }
    }

    return carried <= MaxCarried;
}
```

`UpTo` adapts to the room of the slots, not to this rule: a transaction that
would go above the limit is refused, and moves nothing.

## 7. React to a change

A subscriber receives the changes of each applied transaction at once, slot
by slot:

```csharp
private void OnPlayerChanged(in InventoryChanges changes)
{
    foreach (SlotChange change in changes.Slots)
    {
        if (change.Section.Name == "equipment")
        {
            EquipmentChanges++;
        }
    }
}
```

`IInventories.Subscribe` follows every inventory of the context, for a module
such as quests.

## See also

- [Give an inventory to a block or an
  entity](give-an-inventory-to-a-block-or-an-entity.md), to save these
  inventories with the chest and the player.
- [Open a shared container](open-a-shared-container.md), to show these
  inventories to the players of a server.
- [nStorage](../../src/nStorage/README.md#inventories), the operations and
  the reasons of a refusal.
- [The `Inventory` resource](../reference/formats/inventory.md).
- [Declare a persistent item component](declare-a-persistent-item-component.md),
  for the engraving that the predicate reads.
