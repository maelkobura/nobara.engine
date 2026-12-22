// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;

namespace Nobara.Storage;

/// <summary>Which stacks an access takes: those of an item, those that a predicate accepts, or all of them by default.</summary>
internal readonly record struct ItemFilter(ItemType? Item, SlotPredicate? Predicate)
{
    public bool Accepts(in ItemStack stack) => (Item is null || ReferenceEquals(stack.Item, Item)) && (Predicate is null || Predicate(stack));
}

/// <content>The operations of the access service, over every section of an inventory: they move what they can.</content>
public sealed partial class InventoryTransaction
{
    /// <summary>Inserts items into the sections, in their order.</summary>
    internal int InsertAll(Inventory to, in ItemStack stack, int count) =>
        Add(new Operation(Kind.InsertAll, default, Any(to.Sections[0]), stack, count, TransferMode.UpTo, null));

    /// <summary>Extracts items that stack together, of the first stack that the filter accepts.</summary>
    internal int ExtractAll(Inventory from, ItemFilter filter, int count) =>
        Add(new Operation(Kind.ExtractAll, Any(from.Sections[0]), default, default, count, TransferMode.UpTo, null, filter));

    /// <summary>Moves items of any stack that the filter accepts.</summary>
    internal int MoveAll(Inventory from, Inventory to, ItemFilter filter, int count) =>
        Add(new Operation(Kind.MoveAll, Any(from.Sections[0]), Any(to.Sections[0]), default, count, TransferMode.UpTo, null, filter));

    private int InsertAll(in Operation operation)
    {
        Inventory to = operation.To.Section.Inventory;
        int inserted = 0;
        for (int i = 0; i < to.Sections.Count && inserted < operation.Count; i++)
        {
            Place(Any(to.Sections[i]), operation.Stack, operation.Count - inserted, rotated: false, Target.Any, out int placed);
            inserted += placed;
        }

        return inserted;
    }

    private ItemStack ExtractAll(in Operation operation)
    {
        Inventory from = operation.From.Section.Inventory;
        ItemStack extracted = ItemStack.Empty;
        for (int i = 0; i < from.Sections.Count; i++)
        {
            InventorySection section = from.Sections[i];
            for (int slot = 0; slot < section.Size && extracted.Count < operation.Count; slot++)
            {
                ItemStack stack = section.At(slot);
                if (stack.IsEmpty || (extracted.IsEmpty ? !operation.Filter.Accepts(stack) : !stack.CanStackWith(extracted)))
                {
                    continue;
                }

                var one = new Operation(Kind.Extract, new InventorySlot(section, slot), default, default, operation.Count - extracted.Count, TransferMode.UpTo, null);
                if (TakeOut(one, out ItemStack taken, out _) == TransactionRefusal.None)
                {
                    extracted = new ItemStack(taken.Differences, extracted.Count + taken.Count);
                }
            }
        }

        return extracted;
    }

    private int MoveAll(in Operation operation)
    {
        Inventory from = operation.From.Section.Inventory;
        Inventory to = operation.To.Section.Inventory;
        int moved = 0;
        for (int i = 0; i < from.Sections.Count; i++)
        {
            InventorySection section = from.Sections[i];
            for (int slot = 0; slot < section.Size && moved < operation.Count; slot++)
            {
                if (section.At(slot).IsEmpty || !operation.Filter.Accepts(section.At(slot)))
                {
                    continue;
                }

                for (int j = 0; j < to.Sections.Count && moved < operation.Count && !section.At(slot).IsEmpty; j++)
                {
                    int mark = _writes.Count;
                    var one = new Operation(Kind.Move, new InventorySlot(section, slot), Any(to.Sections[j]), default, operation.Count - moved, TransferMode.UpTo, null);
                    if (Transfer(one, out int transferred) == TransactionRefusal.None)
                    {
                        moved += transferred;
                    }
                    else
                    {
                        GoBack(mark);
                    }
                }
            }
        }

        return moved;
    }
}
