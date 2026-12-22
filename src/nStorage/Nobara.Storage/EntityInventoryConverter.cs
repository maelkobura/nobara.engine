// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;
using Nobara.Save;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>Saves the inventory of an entity in the record of the entity, as its component. Used only when nEntity and nSave are active.</summary>
[UsesOptionalDependency(StorageModule.SaveModuleId)]
[UsesOptionalDependency(EntityInventories.EntityModuleId)]
internal static class EntityInventoryConverter
{
    /// <summary>Marks the component: an entity with an inventory is persistent.</summary>
    public static void Mark(ModuleContext context, EntityInventories inventories) =>
        context.Resolve<IPersistentComponents>().Mark(context, (ComponentType<EntityInventories.InventoryComponent>)inventories.Component, new Converter(inventories));

    private sealed class Converter(EntityInventories inventories) : IComponentConverter<EntityInventories.InventoryComponent, InventoryRecord>
    {
        public InventoryRecord Write(in EntityInventories.InventoryComponent value, PersistentReferences references) => inventories.Write(value);

        public EntityInventories.InventoryComponent Read(InventoryRecord message, in EntityInventories.InventoryComponent current, uint version, PersistentReferences references) =>
            inventories.Read(message, current);
    }
}
