// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;

[assembly: ModuleEntry(typeof(Nobara.Save.SaveModule))]

namespace Nobara.Save;

/// <summary>
/// The save module: it defines the storage contract, keeps the registry of
/// the storage backends, chooses one when it starts, and compresses blobs in
/// the save format. It defines the records of the format, and the components
/// that modules mark as persistent. It publishes
/// <see cref="IStorageBackends"/>, <see cref="SaveCompression"/>, and
/// <see cref="IPersistentComponents"/>. It runs on servers only, and never
/// touches a file system itself.
/// </summary>
public sealed class SaveModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.save";

    private readonly PersistentComponentRegistry _components = new();
    private StorageBackends? _backends;
    private EntityRecords? _entities;

    /// <summary>Gets the writing and reading of entity records, for the tests.</summary>
    internal EntityRecords Entities => _entities ?? throw new InvalidOperationException("nSave has not initialized.");

    /// <summary>Gets the persistent components, for the tests.</summary>
    internal PersistentComponentRegistry Components => _components;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _backends = new StorageBackends(context.Logger);
        context.Publish<IStorageBackends>(_backends);
        context.Publish(new SaveCompression(context.Settings.GetInt(SaveSettings.CompressionLevel)));
        context.Publish<IPersistentComponents>(_components);
    }

    /// <inheritdoc/>
    /// <remarks>Marks the world transform of nEntity, which every persistent entity keeps without being made persistent by it.</remarks>
    public void Initialize(ModuleContext context)
    {
        IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
        _components.Attach(worlds);
        _components.Mark(context, worlds.WorldTransform, new TransformConverter(), new PersistentComponentOptions { MakesEntityPersistent = false });
        _entities = new EntityRecords(_components, worlds);
    }

    /// <inheritdoc/>
    /// <remarks>Chooses the backend from <c>save.backend</c>, and closes the marking of components.</remarks>
    public void Start(ModuleContext context)
    {
        _components.Closed = true;
        _backends!.Choose(context.Settings);
    }
}

/// <summary>The names of the configuration keys of nSave.</summary>
public static class SaveSettings
{
    /// <summary>The name of the storage backend, or <see cref="AutomaticBackend"/>. Scope <c>distribution</c>; read at start.</summary>
    public const string Backend = "save.backend";

    /// <summary>The zstd level of the blobs, from 1 to 19, for every world. Scope <c>distribution</c>; read at start.</summary>
    public const string CompressionLevel = "save.compressionLevel";

    /// <summary>The value of <see cref="Backend"/> that takes the first backend registered.</summary>
    public const string AutomaticBackend = "auto";
}
