// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Network;

[assembly: ModuleEntry(typeof(Nobara.Storage.StorageModule))]

namespace Nobara.Storage;

/// <summary>
/// The storage module: stacks of items with interned components, their unique
/// identities, and their forms in a save and on the network. It publishes
/// <see cref="IItemStacks"/>.
/// </summary>
public sealed class StorageModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.storage";

    /// <summary>The name of the session index table of the item component types.</summary>
    public const string ComponentsTable = "storage.components";

    /// <summary>The free property of an <c>Item</c> resource that gives each of its stacks a unique identity.</summary>
    public const string UniqueIdentityProperty = "UniqueIdentity";

    /// <summary>The identifier of the save module, an optional dependency.</summary>
    internal const string SaveModuleId = "nobara.save";

    private FreeProperty? _unique;
    private ItemStacks? _stacks;

    /// <summary>Gets the stacks, for the tests.</summary>
    internal ItemStacks Stacks => _stacks ?? throw new InvalidOperationException("nStorage has not initialized.");

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _unique = context.Resources.DeclareProperty(UniqueIdentityProperty, PropertyType.Bool);
        _stacks = new ItemStacks();
        context.Publish<IItemStacks>(_stacks);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        IItemRegistry items = context.Resolve<IItemRegistry>();
        INetwork network = context.Resolve<INetwork>();
        ItemComponentType<ItemSize> size = StorageComponents.RegisterSize(context, items);
        ItemComponentType<UniqueItemId> identity = StorageComponents.RegisterIdentity(context, items);
        ItemStacks stacks = _stacks!;
        stacks.Initialize(items, network, context.Logger, size, identity, _unique!);
        SessionTableRegistration itemTable = network.SessionTables.Registrations.FirstOrDefault(r => r.Name == "items.types")
            ?? throw new InvalidOperationException("nItems registers no session table 'items.types'.");
        SessionTableRegistration componentTable = network.SessionTables.Register(context, ComponentsTable, stacks.ComponentNames);
        stacks.AttachTables(itemTable, componentTable);
        if (context.IsModuleActive(SaveModuleId))
        {
            SavedIdentities.Add(context, stacks);
        }
    }

    /// <inheritdoc/>
    public void Start(ModuleContext context) => _stacks!.NumberComponents();

    /// <inheritdoc/>
    public void Stop(ModuleContext context) => _stacks?.SummarizeUnknown();
}
