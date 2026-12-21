// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;

[assembly: ModuleEntry(typeof(Nobara.Storage.StorageModule))]

namespace Nobara.Storage;

/// <summary>
/// The storage module: stacks of items with interned components, their size
/// in a spatial grid. It publishes
/// <see cref="IItemStacks"/>.
/// </summary>
public sealed class StorageModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.storage";

    private ItemStacks? _stacks;

    /// <summary>Gets the stacks, for the tests.</summary>
    internal ItemStacks Stacks => _stacks ?? throw new InvalidOperationException("nStorage has not initialized.");

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _stacks = new ItemStacks();
        context.Publish<IItemStacks>(_stacks);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        IItemRegistry items = context.Resolve<IItemRegistry>();
        ItemComponentType<ItemSize> size = StorageComponents.RegisterSize(context, items);
        ItemStacks stacks = _stacks!;
        stacks.Initialize(items, size);
    }
}
