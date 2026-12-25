// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Voxel;

[assembly: ModuleEntry(typeof(Nobara.Save.SaveModule))]

namespace Nobara.Save;

/// <summary>
/// The save module: it defines the storage contract, keeps the registry of
/// the storage backends, chooses one when it starts, and compresses blobs in
/// the save format. It defines the records of the format, the components
/// that modules mark as persistent, and the participants that save the rest
/// of their data; it opens the world of each session, gives back the chunks
/// and the players that it holds, and commits save points.
/// It publishes <see cref="IWorldSaves"/>, <see cref="ISaveParticipants"/>,
/// <see cref="ISavedGrids"/>, <see cref="IEntityReferences"/>,
/// <see cref="IPersistentComponents"/>, <see cref="IStorageBackends"/>, and
/// <see cref="SaveCompression"/>. It runs on servers only, and never touches a
/// file system itself.
/// </summary>
public sealed class SaveModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.save";

    /// <summary>The identifiers of the network modules, the optional dependencies of nSave.</summary>
    internal const string NetworkModuleId = "nobara.network";
    internal const string NetworkEntitiesModuleId = "nobara.network.entities";

    private readonly PersistentComponentRegistry _components = new();
    private readonly SaveParticipantRegistry _participants = new();
    private StorageBackends? _backends;
    private StoredRecords? _records;
    private WorldSaves? _saves;
    private EntityRecords? _entities;
    private SavedGrids? _grids;

    /// <summary>Gets the writing and reading of entity records, for the tests.</summary>
    internal EntityRecords Entities => _entities ?? throw new InvalidOperationException("nSave has not initialized.");

    /// <summary>Gets the persistent components, for the tests.</summary>
    internal PersistentComponentRegistry Components => _components;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _backends = new StorageBackends(context.Logger);
        context.Publish<IStorageBackends>(_backends);
        var compression = new SaveCompression(context.Settings.GetInt(SaveSettings.CompressionLevel));
        context.Publish(compression);
        context.Publish<IPersistentComponents>(_components);
        context.Publish<ISaveParticipants>(_participants);
        _records = new StoredRecords(compression);
        _saves = new WorldSaves(context, _backends, _records);
        context.Publish<IWorldSaves>(_saves);
        context.Publish(_saves.References);
        _grids = new SavedGrids(context);
        context.Publish<ISavedGrids>(_grids);
    }

    /// <inheritdoc/>
    /// <remarks>Marks the world transform of nEntity, which every persistent entity keeps without being made persistent by it.</remarks>
    public void Initialize(ModuleContext context)
    {
        IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
        _components.Attach(worlds);
        _components.Mark(context, worlds.WorldTransform, new TransformConverter(), new PersistentComponentOptions { MakesEntityPersistent = false });
        IVoxelWorlds voxels = context.Resolve<IVoxelWorlds>();
        _entities = new EntityRecords(_components, worlds, voxels);
        _components.IsSavedGrid = (world, entity) => _grids!.IsSaved(voxels, world, entity);

        IBlockTicks ticks = context.Resolve<IBlockTicks>();
        var chunks = new ChunkTracker(ticks);
        _participants.Chunks = chunks;
        IChunkSerialization serialization = context.Resolve<IChunkSerialization>();
        IBlockRegistry blocks = context.Resolve<IBlockRegistry>();
        IOriginalStates originals = context.Resolve<IOriginalStates>();
        ISavedPlayers? linked = context.IsModuleActive(NetworkEntitiesModuleId) ? LinkedSavedPlayers.Create(context) : null;
        var services = new CaptureServices(
            context,
            worlds,
            voxels,
            context.Resolve<IVoxelBatches>(),
            context.Resolve<IHeightMaps>(),
            context.Resolve<IGameTime>(),
            chunks,
            _components,
            _participants,
            _grids!,
            ticks,
            context.IsModuleActive(NetworkModuleId) ? NetworkSavedPlayers.Create(context, linked) : null,
            new ContextModules(context),
            new CaptureTools(_entities, new ThreadLocal<ChunkRecords>(() => new ChunkRecords(serialization, blocks, originals)), _records!, new ChunkContributions(_participants.Contributors), blocks, originals));

        // The game that hosts an integrated server asks for the last point itself.
        bool saveOnStop = context.Settings.GetBool(SaveSettings.SaveOnStop) && !context.Resolve<IIntegratedServer>().IsIntegratedServer;
        _saves!.Initialize(services, context.Resolve<IWorldSessions>(), saveOnStop);
        if (!context.IsModuleActive(NetworkModuleId)) return;
        NetworkPlayerData.Follow(context, _saves, context.IsModuleActive(NetworkEntitiesModuleId) ? NetworkPlayerLinks.Create(context, _saves) : null);
    }

    /// <inheritdoc/>
    /// <remarks>Chooses the backend from <c>save.backend</c>, and closes the marking of components and the registration of participants.</remarks>
    public void Start(ModuleContext context)
    {
        _components.Closed = true;
        _participants.Closed = true;
        _grids!.Closed = true;
        _backends!.Choose(context.Settings);
    }

    /// <inheritdoc/>
    public void Stop(ModuleContext context) => _saves?.Stop();
}

/// <summary>The names of the configuration keys of nSave.</summary>
public static class SaveSettings
{
    /// <summary>The name of the storage backend, or <see cref="AutomaticBackend"/>. Scope <c>distribution</c>; read at start.</summary>
    public const string Backend = "save.backend";

    /// <summary>The zstd level of the blobs, from 1 to 19, for every world. Scope <c>distribution</c>; read at start.</summary>
    public const string CompressionLevel = "save.compressionLevel";

    /// <summary>Whether a dedicated server asked to stop from outside commits a last save point before its world closes. Scope <c>distribution</c>; read at start.</summary>
    public const string SaveOnStop = "save.saveOnStop";

    /// <summary>The value of <see cref="Backend"/> that takes the first backend registered.</summary>
    public const string AutomaticBackend = "auto";
}
