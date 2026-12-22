// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Loop;
using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Network;

[assembly: ModuleEntry(typeof(Nobara.Storage.StorageModule))]

namespace Nobara.Storage;

/// <summary>
/// The storage module: stacks of items with interned components, their unique
/// identities, their forms in a save and on the network, and the inventories
/// that hold them, which a server sends to the clients it opens them to, and
/// attaches to blocks, entities, players, and keys. It defines the resource
/// type <c>Inventory</c>, and publishes <see cref="IItemStacks"/> and
/// <see cref="IInventories"/>, and on a server <see cref="IInventoryOwners"/>
/// and <see cref="IItemTransfers"/>.
/// </summary>
public sealed class StorageModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.storage";

    /// <summary>The type prefix of the identifiers of inventory layouts: <c>inventory</c>.</summary>
    public const string ResourceType = "inventory";

    /// <summary>The name of the session index table of the item component types.</summary>
    public const string ComponentsTable = "storage.components";

    /// <summary>The free property of an <c>Item</c> resource that gives each of its stacks a unique identity.</summary>
    public const string UniqueIdentityProperty = "UniqueIdentity";

    /// <summary>The free property of a <c>Block</c> resource that names the layout of the inventory of the block.</summary>
    public const string InventoryProperty = "Inventory";

    /// <summary>The identifier of the save module, an optional dependency.</summary>
    internal const string SaveModuleId = "nobara.save";

    private FreeProperty? _unique;
    private ItemStacks? _stacks;
    private Inventories? _inventories;
    private LoopSubscription? _update;
    private FreeProperty? _blockLayout;
    private InventoryOwners? _owners;
    private Action<ModuleContext, FreeProperty>? _startBlocks;
    private Action? _startEntities;

    /// <summary>Gets the stacks, for the tests.</summary>
    internal ItemStacks Stacks => _stacks ?? throw new InvalidOperationException("nStorage has not initialized.");

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _unique = context.Resources.DeclareProperty(UniqueIdentityProperty, PropertyType.Bool);
        _blockLayout = context.Resources.DeclareProperty(InventoryProperty, PropertyType.ObjectId);
        _stacks = new ItemStacks();
        _inventories = new Inventories(_stacks);
        context.Resources.RegisterDecoder(ResourceType, InventoryDefinition.Decode);
        context.Resources.RegisterReloadHandler(ResourceType, reload => _inventories.Reload(reload, context.Resources.GetAll<InventoryDefinition>(ResourceType)));
        context.Publish<IItemStacks>(_stacks);
        context.Publish<IInventories>(_inventories);
        if (context.Side == Side.Server)
        {
            _owners = new InventoryOwners(_inventories);
            context.Publish<IInventoryOwners>(_owners);
            context.Publish<IItemTransfers>(new ItemTransfers(_inventories));
        }

        if (context.Side == Side.Client)
        {
            // After the receipt of the messages of the frame, which nNetwork subscribed before.
            var update = new ClientUpdate(_inventories);
            _update = context.Loop.FindPhase(NetworkModule.ReceivePhase) is not null
                ? context.Loop.Subscribe(NetworkModule.ReceivePhase, update)
                : context.Loop.SubscribeFrameStart(update);
        }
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
        _inventories!.Initialize(context, items, network);
        SessionTableRegistration itemTable = network.SessionTables.Registrations.FirstOrDefault(r => r.Name == "items.types")
            ?? throw new InvalidOperationException("nItems registers no session table 'items.types'.");
        SessionTableRegistration componentTable = network.SessionTables.Register(context, ComponentsTable, stacks.ComponentNames);
        stacks.AttachTables(itemTable, componentTable);
        if (context.IsModuleActive(SaveModuleId))
        {
            SavedIdentities.Add(context, stacks);
        }

        if (_owners is { } owners)
        {
            Attach(context, owners, network);
        }
    }

    /// <inheritdoc/>
    public void Start(ModuleContext context)
    {
        _stacks!.NumberComponents();
        _inventories!.Load(context.Resources.GetAll<InventoryDefinition>(ResourceType));
        _startBlocks?.Invoke(context, _blockLayout!);
        _startEntities?.Invoke();
    }

    /// <inheritdoc/>
    public void Stop(ModuleContext context) => _stacks?.SummarizeUnknown();

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _update?.Dispose();
        _update = null;
        _owners?.Release();
        _inventories?.Release();
    }

    // Each kind of owner needs its module; the others stay without.
    private void Attach(ModuleContext context, InventoryOwners owners, INetwork network)
    {
        owners.Initialize(context);
        if (context.IsModuleActive(BlockInventories.BlocksModuleId) && context.IsModuleActive(BlockInventories.VoxelModuleId))
        {
            _startBlocks = BlockInventories.Add(context, owners);
        }

        if (context.IsModuleActive(EntityInventories.EntityModuleId))
        {
            _startEntities = EntityInventories.Add(context, owners);
        }

        if (context.IsModuleActive(SaveModuleId))
        {
            owners.IsSaved = true;
            SavedInventories.Add(context, owners, network);
        }
    }

    /// <summary>Runs the predictions of a client once a frame.</summary>
    private sealed class ClientUpdate(Inventories inventories) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => inventories.Client?.Update(time.Delta);
    }
}
