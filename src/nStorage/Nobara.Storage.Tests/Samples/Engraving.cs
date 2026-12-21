// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;
using Nobara.Storage.Records;

namespace Nobara.Storage.Tests.Samples;

/// <summary>A text engraved on an item.</summary>
/// <param name="Text">The text, at most 32 characters.</param>
public sealed record Engraving(string Text)
{
    /// <summary>The longest text.</summary>
    public const int MaxLength = 32;
}

/// <summary>Converts an engraving to its message and back.</summary>
public sealed class EngravingConverter : IItemComponentConverter<Engraving, EngravingRecord>
{
    /// <inheritdoc/>
    public EngravingRecord Write(Engraving value) => new() { Text = value.Text };

    /// <inheritdoc/>
    public Engraving Read(EngravingRecord message, uint version) =>
        new(message.Text.Length <= Engraving.MaxLength ? message.Text : message.Text[..Engraving.MaxLength]);
}

/// <summary>The code of the guide: the forge registers the engraving, and engraves a blade.</summary>
public sealed class Forge
{
    private ItemComponentType<Engraving> _engraving = null!;

    /// <summary>Gets the component type of the engraving.</summary>
    public ItemComponentType<Engraving> Engraving => _engraving;

    /// <summary>Registers the component type, while the module initializes.</summary>
    /// <param name="context">The context of the module <c>example.arms</c>.</param>
    /// <param name="items">The item registry.</param>
    public void Register(ModuleContext context, IItemRegistry items)
    {
        _engraving = items.RegisterComponent(
            context,
            "example.arms.engraving",
            values => new Engraving(values.GetString("Text")),
            EqualityComparer<Engraving>.Default,
            new EngravingConverter(),
            version: 1);
    }

    /// <summary>Engraves a new blade, then saves it and reads it back.</summary>
    /// <param name="items">The item registry.</param>
    /// <param name="stacks">The stacks.</param>
    /// <returns>The engraved blade, and the one read from its record.</returns>
    public (ItemStack Engraved, ItemStack Loaded) Engrave(IItemRegistry items, IItemStacks stacks)
    {
        ItemStack sword = stacks.Create(items.Get("item:example.arms.blade"));
        ItemStack engraved = sword.With(_engraving, new Engraving("Dawnbringer"));

        ItemStackRecord record = stacks.ToRecord(engraved);
        ItemStack loaded = stacks.FromRecord(record);
        return (engraved, loaded);
    }
}
