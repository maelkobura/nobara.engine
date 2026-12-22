// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>
/// The only place where the module uses nEntity, an optional dependency: the
/// inventory of an entity is outside its world, and the component
/// <c>nobara.storage.inventory</c> refers to it. The entity of a grid may
/// have one, as any other.
/// </summary>
[UsesOptionalDependency(EntityModuleId)]
internal sealed class EntityInventories : IInventoryOwnerKind
{
    public const string EntityModuleId = "nobara.entity";

    /// <summary>The name of the component.</summary>
    public const string ComponentName = "nobara.storage.inventory";

    private readonly InventoryOwners _owners;
    private readonly IEntityWorlds _worlds;
    private readonly ComponentType<InventoryComponent> _component;
    private readonly LoopAccess _removingAccess;

    // A save point writes the components in jobs, and a chunk that loads reads them.
    private readonly ConcurrentDictionary<int, Holder> _holders = new();
    private readonly List<string> _layouts = [string.Empty];
    private int _lastHandle;

    private EntityInventories(ModuleContext context, InventoryOwners owners)
    {
        _owners = owners;
        _worlds = context.Resolve<IEntityWorlds>();
        _component = _worlds.RegisterComponent<InventoryComponent>(context, ComponentName, (values, _) => new InventoryComponent { Layout = Intern(values.GetObjectId("Layout")) });
        _removingAccess = context.Jobs.DeclareLoopAccess("inventory of an entity that leaves", [_worlds.Structure, _worlds.GetComponent(_component).Data, _worlds.GetComponent(_worlds.WorldTransform).Data], []);
        _worlds.SubscribeRemoving(context, _component, OnRemoving);
    }

    /// <summary>Lets entities have inventories. Call it during initialization, only when nEntity is active.</summary>
    /// <returns>What checks the layouts that the definitions name, to call once the layouts are loaded.</returns>
    public static Action Add(ModuleContext context, InventoryOwners owners)
    {
        var entities = new EntityInventories(context, owners);
        owners.Add(InventoryOwnerKind.Entity, entities);
        if (context.IsModuleActive(StorageModule.SaveModuleId))
        {
            EntityInventoryConverter.Mark(context, entities);
        }

        return entities.CheckLayouts;
    }

    /// <summary>Gets the component; an object, since the signature of an isolation class has no type of nEntity.</summary>
    public object Component => _component;

    public InventoryLayout? LayoutOf(in InventoryOwner owner) =>
        Find(owner, out EntityWorld? world) && _owners.Inventories.TryGetLayout(_layouts[world!.Read(owner.Entity, _component).Layout], out InventoryLayout? layout) ? layout : null;

    public InventoryHolder? Find(in InventoryOwner owner)
    {
        if (!Find(owner, out EntityWorld? world) || !_holders.TryGetValue(world!.Read(owner.Entity, _component).Handle, out Holder? holder))
        {
            return null;
        }

        holder.Place(world, owner.Entity);
        return holder;
    }

    public InventoryHolder Attach(in InventoryOwner owner)
    {
        if (!_worlds.TryGet(owner.Dimension, out EntityWorld? world) || !world.IsAlive(owner.Entity))
        {
            throw new InvalidOperationException($"There is no {owner} in memory.");
        }

        int handle = ++_lastHandle;
        if (world.Has(owner.Entity, _component))
        {
            InventoryComponent component = world.Read(owner.Entity, _component);
            component.Handle = handle;
            world.Set(owner.Entity, _component, component);
        }
        else
        {
            world.Add(owner.Entity, _component, new InventoryComponent { Handle = handle });
        }

        var holder = new Holder(this, null);
        holder.Place(world, owner.Entity);
        _holders[handle] = holder;
        return holder;
    }

    public void OnOpened(InventoryHolder holder)
    {
    }

    public void Clear() => _holders.Clear();

    /// <summary>Gets what a save keeps of a component.</summary>
    public InventoryRecord Write(in InventoryComponent component) =>
        _holders.TryGetValue(component.Handle, out Holder? holder) ? holder.ToRecord(_owners.Inventories.Stacks) : new InventoryRecord();

    /// <summary>Gives a loaded entity the inventory that the save holds.</summary>
    public InventoryComponent Read(InventoryRecord record, in InventoryComponent current)
    {
        InventoryComponent component = current;
        component.Handle = 0;

        // An entity that never had an inventory in use has a record without anything.
        if (record.Layout.Length > 0 || record.Sections.Count > 0)
        {
            component.Handle = Interlocked.Increment(ref _lastHandle);
            _holders[component.Handle] = new Holder(this, record);
        }

        return component;
    }

    private bool Find(in InventoryOwner owner, out EntityWorld? world) =>
        _worlds.TryGet(owner.Dimension, out world) && world.IsAlive(owner.Entity) && world.Has(owner.Entity, _component);

    private int Intern(string layout)
    {
        lock (_layouts)
        {
            int index = _layouts.IndexOf(layout);
            if (index < 0)
            {
                index = _layouts.Count;
                _layouts.Add(layout);
            }

            return index;
        }
    }

    private void CheckLayouts()
    {
        var problems = new List<InventoryProblem>();
        foreach (string layout in _layouts)
        {
            if (layout.Length > 0 && !_owners.Inventories.TryGetLayout(layout, out _))
            {
                problems.Add(new InventoryProblem(layout, $"an entity definition names it in <Component ref=\"{ComponentName}\">, and no module of this distribution has it.", default));
            }
        }

        if (problems.Count > 0)
        {
            throw new InventoryLoadException(problems);
        }
    }

    private void OnRemoving(EntityRemoval removal)
    {
        // The system that destroys the entity need not know that it carries an inventory.
        using LoopAccessScope scope = _removingAccess.Enter();
        if (!_holders.TryRemove(removal.World.Read(removal.Entity, _component).Handle, out Holder? holder))
        {
            return;
        }

        holder.Place(removal.World, removal.Entity);
        if (removal.Reason == EntityRemovalReason.Unloaded)
        {
            _owners.OnUnloaded(holder);
            return;
        }

        InventoryPlace? place = removal.World.Has(removal.Entity, _worlds.WorldTransform)
            ? new InventoryPlace(removal.World.Dimension, removal.World.Read(removal.Entity, _worlds.WorldTransform).Position)
            : null;
        _owners.OnDestroyed(holder, holder.Owner, place);
    }

    /// <summary>The component: which layout its definition names, and which inventory it refers to.</summary>
    internal struct InventoryComponent
    {
        /// <summary>The layout of the definition, among those that definitions name; 0 for none.</summary>
        public int Layout;

        /// <summary>The number of the holder; 0 before the first use.</summary>
        public int Handle;
    }

    /// <summary>The inventory of an entity.</summary>
    private sealed class Holder(EntityInventories owner, InventoryRecord? record) : InventoryHolder(record)
    {
        private EntityWorld? _world;
        private EntityId _entity;
        private bool _marking;
        private Action? _mark;

        public override InventoryOwner Owner => InventoryOwner.OfEntity(_world?.Dimension ?? default, _entity);

        public void Place(EntityWorld world, EntityId entity) => (_world, _entity) = (world, entity);

        // The component is written later: a tick system that moves items need not declare it.
        public override void MarkChanged()
        {
            if (!_marking)
            {
                _marking = true;
                owner._owners.MarkLater(_mark ??= Mark);
            }
        }

        private void Mark()
        {
            _marking = false;
            if (_world is { IsDestroyed: false } world && world.IsAlive(_entity) && world.Has(_entity, owner._component))
            {
                InventoryComponent component = world.Read(_entity, owner._component);
                world.Set(_entity, owner._component, component);
            }
        }
    }
}
