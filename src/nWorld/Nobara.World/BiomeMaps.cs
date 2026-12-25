// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>The biomes of the chunks in memory of a context.</summary>
internal sealed class BiomeMaps : IBiomeMaps
{
    private readonly ModuleContext _module;
    private readonly BiomeRegistry _registry;
    private readonly List<(Grid Terrain, Dictionary<ChunkCoordinate, BiomeMap> Chunks)> _terrains = [];
    private readonly List<BiomeChangeSubscription> _subscriptions = [];
    private LoopAccess _residencyAccess = null!;
    private MapBiome[] _biomes = [];
    private BiomeMap[] _uniform = [];
    private BiomeMap _unknown = null!;

    public BiomeMaps(ModuleContext module, BiomeRegistry registry)
    {
        _module = module;
        _registry = registry;
        Access = module.Jobs.CreateData("biome maps");
    }

    public JobData Access { get; }

    /// <summary>Gets or sets what makes the biomes of a chunk that came without them, on a server.</summary>
    public Func<Grid, ChunkCoordinate, BiomeMap?>? Generate { get; set; }

    /// <summary>Gets or sets what sends the biomes of a chunk to the clients.</summary>
    public Action<Grid, ChunkCoordinate, BiomeMap>? Send { get; set; }

    /// <summary>Gets or sets what tells the save that the game changed the biomes of a chunk.</summary>
    public Action<Grid, ChunkCoordinate>? MarkChanged { get; set; }

    /// <summary>Gets the biomes of the context as maps hold them, by <see cref="Biome.Index"/>.</summary>
    public IReadOnlyList<MapBiome> Biomes => _biomes;

    /// <summary>Gets the placeholder as maps hold it.</summary>
    public MapBiome Placeholder => _biomes[_registry.Placeholder.Index];

    /// <summary>Gets the number of chunks that have a map.</summary>
    public long Count => _terrains.Sum(t => (long)t.Chunks.Count);

    /// <summary>Follows the chunks of the context, once the registry is built.</summary>
    public void Initialize()
    {
        _biomes = [.. _registry.Biomes.Select(b => new MapBiome(b, b.ObjectId))];
        _uniform = [.. _biomes.Select(b => BiomeMap.CreateUniform(b))];
        _unknown = BiomeMap.CreateUniform(_biomes[_registry.Placeholder.Index], isKnown: false);
        _residencyAccess = _module.Jobs.DeclareLoopAccess("chunk events of nWorld", [], [Access]);
        _module.Resolve<IChunkLoading>().SubscribeResidency(_module, OnResidency);
        IWorldSessions sessions = _module.Resolve<IWorldSessions>();
        sessions.SubscribeEnded(_module, _ => _terrains.Clear());
        sessions.RegisterWorldStateCounter(_module, "biome maps", () => Count);
    }

    [HotPath]
    public bool TryGetBiome(DimensionId dimension, BlockCoordinate block, [NotNullWhen(true)] out Biome? biome)
    {
        biome = TryGetMap(dimension, VoxelCoordinates.ToChunk(block), out BiomeMap? map) ? map.GetBiome(BiomeMap.ToCell(block)) : null;
        return biome is not null;
    }

    [HotPath]
    public bool TryGetMap(DimensionId dimension, ChunkCoordinate chunk, [NotNullWhen(true)] out BiomeMap? map)
    {
        Access.CheckRead();
        foreach ((Grid terrain, Dictionary<ChunkCoordinate, BiomeMap> chunks) in _terrains)
        {
            if (terrain.Dimension == dimension) return chunks.TryGetValue(chunk, out map);
        }

        map = null;
        return false;
    }

    public bool SetBiome(DimensionId dimension, BlockCoordinate from, BlockCoordinate to, Biome biome)
    {
        ArgumentNullException.ThrowIfNull(biome);
        if (_module.Side != Side.Server) throw new InvalidOperationException("The server decides the biomes: a client only reads them.");
        if ((uint)biome.Index >= (uint)_biomes.Length || !ReferenceEquals(_biomes[biome.Index].Shown, biome)) throw new ArgumentException($"'{biome}' is not a biome of this context.", nameof(biome));
        Access.CheckWrite();
        int terrain = _terrains.FindIndex(t => t.Terrain.Dimension == dimension);
        if (terrain < 0) return false;
        (Grid grid, Dictionary<ChunkCoordinate, BiomeMap> chunks) = _terrains[terrain];
        var low = new BlockCoordinate(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Min(from.Z, to.Z));
        var high = new BlockCoordinate(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y), Math.Max(from.Z, to.Z));
        ChunkCoordinate first = VoxelCoordinates.ToChunk(low);
        ChunkCoordinate last = VoxelCoordinates.ToChunk(high);
        bool complete = true;
        for (int y = first.Y; y <= last.Y; y++)
        {
            for (int z = first.Z; z <= last.Z; z++)
            {
                for (int x = first.X; x <= last.X; x++)
                {
                    var chunk = new ChunkCoordinate(x, y, z);
                    if (!chunks.TryGetValue(chunk, out BiomeMap? old))
                    {
                        complete = false;
                        continue;
                    }

                    BiomeMap map = old.With(
                        _biomes[biome.Index],
                        (FirstCell(low.X, x), FirstCell(low.Y, y), FirstCell(low.Z, z)),
                        (LastCell(high.X, x), LastCell(high.Y, y), LastCell(high.Z, z)));
                    if (ReferenceEquals(map, old)) continue;
                    Put(grid, chunks, chunk, map);
                    MarkChanged?.Invoke(grid, chunk);
                }
            }
        }

        return complete;
    }

    public BiomeChangeSubscription SubscribeChanged(ModuleContext module, Action<BiomeMapChange> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new BiomeChangeSubscription(module, handler);
        _subscriptions.Add(subscription);
        return subscription;
    }

    /// <summary>Gives a chunk its biomes: just before nVoxel announces it, or later.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="map">The biomes, or <see langword="null"/> when nothing gives them.</param>
    public void Set(Grid terrain, ChunkCoordinate chunk, BiomeMap? map)
    {
        using LoopAccessScope scope = _residencyAccess.Enter();
        Put(terrain, ChunksOf(terrain), chunk, map ?? _unknown);
    }

    /// <summary>Gets the biomes that a chunk saves.</summary>
    /// <returns>The map, or <see langword="null"/> when nothing gave the chunk its biomes.</returns>
    public BiomeMap? Find(Grid terrain, ChunkCoordinate chunk)
    {
        Access.CheckRead();
        int index = _terrains.FindIndex(t => ReferenceEquals(t.Terrain, terrain));
        return index >= 0 && _terrains[index].Chunks.TryGetValue(chunk, out BiomeMap? map) && map.IsKnown ? map : null;
    }

    /// <summary>Makes the map of the cells of a generator. It runs in jobs.</summary>
    /// <param name="cells">The place of the biome of each cell in the table.</param>
    /// <param name="table">The biomes of the generator.</param>
    public BiomeMap Create(ReadOnlySpan<ushort> cells, MapBiome[] table) =>
        cells.ContainsAnyExcept(cells[0]) ? BiomeMap.Create(cells, table) : _uniform[table[cells[0]].Shown.Index];

    /// <summary>Gets a biome that a save or the server names: the placeholder stands for one that no module defines.</summary>
    public MapBiome Resolve(string objectId) =>
        _registry.TryGet(objectId, out Biome? biome) ? _biomes[biome.Index] : new MapBiome(_registry.Placeholder, objectId);

    // The cells of the box in a chunk, along one axis.
    private static int FirstCell(int block, int chunk) => block >> 5 < chunk ? 0 : (block & 31) >> 2;

    private static int LastCell(int block, int chunk) => block >> 5 > chunk ? BiomeMap.CellsPerEdge - 1 : (block & 31) >> 2;

    private Dictionary<ChunkCoordinate, BiomeMap> ChunksOf(Grid terrain)
    {
        foreach ((Grid known, Dictionary<ChunkCoordinate, BiomeMap> chunks) in _terrains)
        {
            if (ReferenceEquals(known, terrain)) return chunks;
        }

        var added = new Dictionary<ChunkCoordinate, BiomeMap>();
        _terrains.Add((terrain, added));
        return added;
    }

    private void Put(Grid terrain, Dictionary<ChunkCoordinate, BiomeMap> chunks, ChunkCoordinate chunk, BiomeMap map)
    {
        Access.CheckWrite();
        bool changed = chunks.TryGetValue(chunk, out BiomeMap? old) && !old.HasSameBiomes(map);
        chunks[chunk] = map;
        if (map.IsKnown) Send?.Invoke(terrain, chunk, map);
        if (changed) Publish(new BiomeMapChange(terrain.Dimension, chunk, map));
    }

    private void Publish(BiomeMapChange change)
    {
        _subscriptions.RemoveAll(static s => !s.IsActive);
        foreach (BiomeChangeSubscription subscription in _subscriptions.ToArray())
        {
            if (!subscription.IsActive || !_module.IsModuleActive(subscription.Module.Module.Id)) continue;
            try
            {
                subscription.Handler(change);
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                subscription.Module.ReportFault(exception);
            }
        }
    }

    private void OnResidency(ChunkResidencyChange change)
    {
        if (!change.Grid.IsTerrain) return;
        using LoopAccessScope scope = _residencyAccess.Enter();
        Access.CheckWrite();
        if (change.Kind == ChunkResidencyKind.Unloading)
        {
            // At the end of a session, the maps went before the chunks: the terrain must not come back.
            int terrain = _terrains.FindIndex(t => ReferenceEquals(t.Terrain, change.Grid));
            if (terrain >= 0) _terrains[terrain].Chunks.Remove(change.Chunk);
            return;
        }

        Dictionary<ChunkCoordinate, BiomeMap> chunks = ChunksOf(change.Grid);
        if (!chunks.ContainsKey(change.Chunk))
        {
            // Neither the save nor the stages gave biomes to the chunk, such as the air above the band.
            Put(change.Grid, chunks, change.Chunk, Generate?.Invoke(change.Grid, change.Chunk) ?? _unknown);
        }
    }
}
