// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Storage;

/// <summary>What a slot held before a write, to go back.</summary>
/// <param name="Section">The section.</param>
/// <param name="Slot">The slot, the top-left cell in a grid.</param>
/// <param name="Stack">The stack that was placed there, or the empty stack.</param>
/// <param name="Width">The columns it covered.</param>
/// <param name="Height">The rows it covered.</param>
/// <param name="IsRotated">Whether it was turned by 90°.</param>
internal readonly record struct SlotWrite(InventorySection Section, int Slot, ItemStack Stack, int Width, int Height, bool IsRotated)
{
    /// <summary>Notes what is placed at a slot now.</summary>
    public static SlotWrite Of(InventorySection section, int slot)
    {
        ItemStack stack = section.At(slot);
        if (stack.IsEmpty)
        {
            return new SlotWrite(section, slot, stack, 1, 1, false);
        }

        section.OriginOf(slot, out bool rotated);
        (int width, int height) = section.Footprint(slot);
        return new SlotWrite(section, slot, stack, width, height, rotated);
    }

    /// <summary>Puts back what the slot held. The writes are undone the last first: each finds the cells as it left them.</summary>
    public void Undo()
    {
        if (!Section.At(Slot).IsEmpty)
        {
            Section.Take(Slot);
        }

        if (!Stack.IsEmpty)
        {
            Section.Put(Slot, Stack, Width, Height, IsRotated);
        }
    }
}
