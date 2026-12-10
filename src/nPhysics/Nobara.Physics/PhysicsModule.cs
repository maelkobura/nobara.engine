// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Voxel;

[assembly: ModuleEntry(typeof(Nobara.Physics.PhysicsModule))]

namespace Nobara.Physics;

/// <summary>
/// The physics module: the neutral physics API, the registry of backends, and
/// the step of the physics worlds in the stage <c>Physics</c>. It is the only
/// module that writes the positions of simulated entities and grids. It
/// publishes <see cref="IPhysicsSystem"/> and <see cref="IPhysicsBackends"/>.
/// </summary>
public sealed class PhysicsModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.physics";

    /// <summary>The name of the tick system that steps the physics worlds.</summary>
    public const string StepSystem = PhysicsSimulation.StepSystem;

    private PhysicsSimulation? _simulation;
    private IDisposable? _debug;
    private IDisposable? _prediction;

    /// <summary>Gets the prediction of the movement while it runs, a <see cref="CharacterPrediction"/>; internal for the tests.</summary>
    internal IDisposable? Prediction => _prediction;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _simulation = new PhysicsSimulation(context);
        context.Publish<IPhysicsSystem>(_simulation);
        context.Publish<IPhysicsBackends>(_simulation);
    }

    /// <inheritdoc/>
    /// <remarks>Registers the components and the tick system, and takes the writer of grid transforms from nVoxel. On a client with the replication of entities, follows the replicated entities.</remarks>
    public void Initialize(ModuleContext context)
    {
        if (context.Side == Side.Client && context.IsModuleActive(ReplicatedBodies.ModuleId))
        {
            _simulation!.FollowReplicatedEntities(ResolveReplicatedMarker(context));
        }

        _simulation!.Initialize(
            context.Resolve<IEntityWorlds>(),
            context.Resolve<IVoxelWorlds>(),
            context.Resolve<IChunkLoading>(),
            context.Resolve<IVoxelBatches>(),
            context.Resolve<IShapeRegistry>(),
            context.Resolve<IBlockRegistry>(),
            context.Resolve<ITickSchedule>(),
            context.Resolve<IWorldSessions>());
        if (context.IsModuleActive(CharacterPrediction.ModuleId) && context.IsModuleActive(CharacterPrediction.NetworkModuleId))
        {
            _prediction = StartPrediction(context, _simulation);
        }

        if (context.IsModuleActive(PhysicsDebugWindow.DebugModuleId))
        {
            _debug = AddDebugWindow(context, _simulation, context.IsModuleActive(PhysicsDebugWindow.RendererModuleId));
        }
    }

    /// <inheritdoc/>
    /// <remarks>Chooses the backend from <c>physics.backend</c>; without any backend, the start fails.</remarks>
    public void Start(ModuleContext context) => _simulation!.Start();

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _debug?.Dispose();
        _prediction?.Dispose();
        _simulation?.Dispose();
    }

    /// <inheritdoc/>
    public void OnDependencyDisabled(ModuleContext context, ModuleInfo dependency)
    {
        if (dependency.Id == PhysicsDebugWindow.DebugModuleId)
        {
            _debug?.Dispose();
            _debug = null;
        }
        else if (dependency.Id == PhysicsDebugWindow.RendererModuleId && _debug is not null)
        {
            DropDrawing(_debug);
        }
        else if (dependency.Id == ReplicatedBodies.ModuleId)
        {
            _simulation?.StopFollowingReplicatedEntities();
            StopPrediction();
        }
        else if (dependency.Id == CharacterPrediction.NetworkModuleId)
        {
            StopPrediction();
        }
    }

    // Methods of their own, so that the types of the optional dependencies load only when they run.
    private static IDisposable? AddDebugWindow(ModuleContext context, PhysicsSimulation simulation, bool hasRenderer) => PhysicsDebugWindow.Add(context, simulation, hasRenderer);

    private static ComponentType ResolveReplicatedMarker(ModuleContext context) => ReplicatedBodies.ResolveMarker(context);

    private static IDisposable StartPrediction(ModuleContext context, PhysicsSimulation simulation)
    {
        CharacterPrediction prediction = CharacterPrediction.Start(context, simulation, context.Resolve<IEntityWorlds>(), simulation.CorrectionComponent);
        simulation.PredictionReport = () => prediction.Statistics;
        return prediction;
    }

    private void StopPrediction()
    {
        _prediction?.Dispose();
        _prediction = null;
        if (_simulation is not null)
        {
            _simulation.PredictionReport = null;
        }
    }

    private static void DropDrawing(IDisposable? window) => (window as PhysicsDebugWindow)?.DropDrawing();
}
