// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>Answers about the structures of the session, and calls the handlers of their markers.</summary>
internal sealed class StructureService : IStructures, ITickSystem
{
    private readonly ModuleContext _module;
    private readonly WorldGeneration _generation;
    private readonly StructureRegistry _registry;
    private readonly List<StructureMarkerSubscription> _subscriptions = [];
    private readonly Queue<StructureMarker> _markers = new();
    private readonly SortedSet<string> _unhandled = new(StringComparer.Ordinal);
    private CancellationTokenSource _session = new();

    public StructureService(ModuleContext module, WorldGeneration generation, StructureRegistry registry) => (_module, _generation, _registry) = (module, generation, registry);

    public IReadOnlyList<Structure> Structures => _registry.Structures;

    /// <summary>Runs the handlers in the tick that brings the chunks: no save point comes in between.</summary>
    public void Initialize() =>
        _module.Resolve<ITickSchedule>().AddSystem(_module, "nobara.world.markers", TickStages.World, this, new TickSystemOptions
        {
            After = ["nobara.voxel.loading"],
            Writes = [_module.Resolve<IVoxelWorlds>().ChunkAccess],
        });

    /// <summary>Takes the markers of a chunk that enters the world.</summary>
    public void Add(List<StructureMarker> markers)
    {
        foreach (StructureMarker marker in markers) _markers.Enqueue(marker);
    }

    /// <summary>Forgets the session.</summary>
    public void End()
    {
        _markers.Clear();
        _session.Cancel();
        _session.Dispose();
        _session = new CancellationTokenSource();
    }

    public bool TryGetAt(DimensionId dimension, BlockCoordinate block, [NotNullWhen(true)] out StructureLocation? structure)
    {
        structure = FindIn(dimension, block, block).FirstOrDefault();
        return structure is not null;
    }

    public IReadOnlyList<StructureLocation> FindIn(DimensionId dimension, BlockCoordinate min, BlockCoordinate max) =>
        [.. (PlannerOf(dimension)?.Find(new BlockBox(min.X, min.Y, min.Z, max.X, max.Y, max.Z)) ?? []).Select(p => new StructureLocation(p))];

    public StructureExport Export(DimensionId dimension, BlockCoordinate first, BlockCoordinate second, string? unchanged = null)
    {
        if (!_module.Resolve<IVoxelWorlds>().TryGetTerrain(dimension, out Grid? terrain)) throw new ArgumentException($"The {dimension} has no terrain.", nameof(dimension));
        return TemplateExporter.Export(terrain!, first, second, unchanged, _module.Resolve<IBlockRegistry>(), _module.Resolve<IMultiBlockRegistry>(), _module.Resolve<IOriginalStates>(), _module.Resolve<IChunkSerialization>());
    }

    public Task<StructureLocation?> FindNearestAsync(DimensionId dimension, string structureId, BlockCoordinate from, int radius, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(structureId);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(radius, IStructures.MaxSearchRadius);
        Structure structure = _registry.Structures.FirstOrDefault(s => string.Equals(s.ObjectId, structureId, StringComparison.Ordinal))
            ?? throw new ArgumentException($"No structure has the identifier '{structureId}'.", nameof(structureId));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(radius, (long)structure.Spacing * IStructures.MaxSearchSquares);
        if (PlannerOf(dimension) is not { } planner) return Task.FromResult<StructureLocation?>(null);
        var found = new TaskCompletionSource<StructureLocation?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _session.Token);
        _module.Jobs.Schedule(new SearchJob(planner, structureId, from, radius, stop, found), default, JobPriority.Background);
        return found.Task;
    }

    public StructureMarkerSubscription SubscribeMarker(ModuleContext module, string name, Action<StructureMarker> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new StructureMarkerSubscription(module, name, handler);
        _subscriptions.Add(subscription);
        return subscription;
    }

    [HotPath]
    public void Run(in TickTime time)
    {
        if (_markers.Count > 0) CallHandlers();
    }

    [AllocatingWork("Runs once for each marker of a chunk that is generated for the first time.")]
    private void CallHandlers()
    {
        _subscriptions.RemoveAll(static s => !s.IsActive);
        StructureMarkerSubscription[] subscriptions = [.. _subscriptions];
        while (_markers.TryDequeue(out StructureMarker? marker))
        {
            bool isHandled = false;
            foreach (StructureMarkerSubscription subscription in subscriptions)
            {
                if (!subscription.IsActive || !string.Equals(subscription.Name, marker.Name, StringComparison.Ordinal) || !_module.IsModuleActive(subscription.Module.Module.Id)) continue;
                isHandled = true;
                try
                {
                    subscription.Handler(marker);
                }
                catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
                {
                    subscription.Module.ReportFault(exception);
                }
            }

            if (!isHandled && _unhandled.Add(marker.Name)) _module.Logger.Warning($"No module handles the marker '{marker.Name}' of '{marker.Structure.Structure}': its blocks stay as the template has them.");
        }
    }

    private StructurePlanner? PlannerOf(DimensionId dimension) => _generation.TryGet(dimension, out DimensionGeneration? generation) ? generation.Structures : null;

    private readonly struct SearchJob(StructurePlanner planner, string structureId, BlockCoordinate from, int radius, CancellationTokenSource stop, TaskCompletionSource<StructureLocation?> found) : IJob
    {
        [HotPath]
        public void Execute() => Search();

        [AllocatingWork("Runs once for each search that a module asks for.")]
        private void Search()
        {
            try
            {
                found.TrySetResult(planner.FindNearest(structureId, from, radius, stop.Token) is { } plan ? new StructureLocation(plan) : null);
            }
            catch (OperationCanceledException)
            {
                found.TrySetCanceled(CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                found.TrySetException(exception);
            }
            finally
            {
                stop.Dispose();
            }
        }
    }
}
