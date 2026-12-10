// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// Links the inputs of nNetwork to a component of the entity a player
/// controls: on a client, the component of the entity it owns is submitted
/// each tick; on a server, the input of each player is written into the
/// component of its entity before the logic of the tick.
/// </summary>
internal sealed class InputLinker(INetwork network, IEntityWorlds worlds, IPlayerEntities players, Func<ReplicationClient?> client, ComponentType<ReplicatedEntity> replicated)
{
    private bool _linked;
    private bool _hasRules;
    private IInputReplay? _replay;

    /// <summary>Gets whether the inputs are linked to a component.</summary>
    public bool IsLinked => _linked;

    /// <summary>Gets whether the inputs are linked with rules, which a prediction can replay.</summary>
    public bool HasRules { [HotPath] get => _linked && _hasRules; }

    public InputLink Link<TInput>(ModuleContext module, InputType<TInput> type, ComponentType<TInput> component, IInputRules<TInput>? rules, ReadOnlySpan<JobData> reads, ReadOnlySpan<JobData> writes)
        where TInput : unmanaged, INetSerializable<TInput>
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        if (_linked)
        {
            throw new InvalidOperationException($"The inputs are linked to a component already; a context has one type of inputs.");
        }

        var schedule = module.Resolve<ITickSchedule>();
        TickSystemHandle handle;
        if (module.Side == Side.Server)
        {
            handle = schedule.AddSystem(module, $"{module.Module.Id}.inputs.deliver", INetworkInputs.Stage, new Deliver<TInput>(network, worlds, players, type, component), new TickSystemOptions
            {
                After = [INetworkInputs.QueueSystem],
                Writes = [worlds.Structure, worlds.GetComponent(component).Data],
                Side = Side.Server,
            });
        }
        else
        {
            handle = schedule.AddSystem(module, $"{module.Module.Id}.inputs.capture", INetworkInputs.Stage, new Capture<TInput>(network.Inputs, client, type, component), new TickSystemOptions
            {
                Reads = [worlds.Structure, worlds.GetComponent(replicated).Data],
                Writes = [worlds.GetComponent(component).Data],
                Side = Side.Client,
            });
        }

        _linked = true;
        _hasRules = rules is not null;
        if (module.Side == Side.Client)
        {
            // The replay writes the input into the component, then the rules touch what they declare, and only that in development mode.
            LoopAccess access = module.Jobs.DeclareLoopAccess($"input rules of module '{module.Module.Id}'", [worlds.Structure, .. reads], [worlds.GetComponent(component).Data, .. writes]);
            _replay = new Replay<TInput>(module, network.Inputs, type, component, rules, access);
        }
        else
        {
            _replay = null;
        }

        return new InputLink(component.Untyped, handle, () =>
        {
            _linked = false;
            _hasRules = false;
            _replay = null;
        });
    }

    /// <summary>
    /// On a client, replays the input of a past tick on an entity: writes the
    /// input submitted for that tick into the linked component, then runs the
    /// rules of the link with it and the input of the tick before.
    /// </summary>
    /// <returns><see langword="false"/> when the inputs are not linked, or no input was submitted for that tick.</returns>
    [HotPath]
    public bool ReplayInput(EntityWorld world, EntityId entity, ulong tick, in TickTime time) =>
        _replay is { } replay && replay.Run(world, entity, tick, time);

    /// <summary>Replays the inputs of one type.</summary>
    private interface IInputReplay
    {
        [HotPath]
        bool Run(EntityWorld world, EntityId entity, ulong tick, in TickTime time);
    }

    private sealed class Replay<TInput>(ModuleContext module, INetworkInputs inputs, InputType<TInput> type, ComponentType<TInput> component, IInputRules<TInput>? rules, LoopAccess access) : IInputReplay
        where TInput : unmanaged, INetSerializable<TInput>
    {
        public bool Run(EntityWorld world, EntityId entity, ulong tick, in TickTime time)
        {
            if (!world.IsAlive(entity) || !inputs.TryGetSubmitted(type, tick, out TInput input))
            {
                return false;
            }

            using LoopAccessScope scope = access.Enter();

            // Without the input of the tick before, the input itself: the rules see no edge rather than an invented one.
            TInput previous = tick > 1 && inputs.TryGetSubmitted(type, tick - 1, out TInput before) ? before : input;
            if (world.Has(entity, component.Untyped))
            {
                world.Write(entity, component) = input;
            }
            else
            {
                world.Add(entity, component, input);
            }

            if (rules is not null)
            {
                try
                {
                    rules.Apply(world, entity, input, previous, time);
                }
                catch (Exception exception)
                {
                    module.ReportFault(exception);
                }
            }

            return true;
        }
    }

    /// <summary>On a server, writes the input of each player into the component of its entity.</summary>
    private sealed class Deliver<TInput>(INetwork network, IEntityWorlds worlds, IPlayerEntities players, InputType<TInput> type, ComponentType<TInput> component) : ITickSystem
        where TInput : unmanaged, INetSerializable<TInput>
    {
        public void Run(in TickTime time)
        {
            IReadOnlyList<NetworkConnection> connections = network.Connections;
            for (int i = 0; i < connections.Count; i++)
            {
                NetworkConnection connection = connections[i];
                if (connection.Player is not { } player
                    || !players.TryGetEntity(player, out DimensionId dimension, out EntityId entity)
                    || !network.Inputs.TryGet(type, connection, out TInput input)
                    || !worlds.TryGet(dimension, out EntityWorld? world)
                    || !world.IsAlive(entity))
                {
                    continue;
                }

                if (world.Has(entity, component.Untyped))
                {
                    world.Write(entity, component) = input;
                }
                else
                {
                    world.Add(entity, component, input);
                }
            }
        }
    }

    /// <summary>
    /// On a client, submits the component of the entity the local player
    /// owns, and puts back the input as the server reads it, quantized: the
    /// rules that run after the stage of the inputs see what the server will.
    /// </summary>
    private sealed class Capture<TInput>(INetworkInputs inputs, Func<ReplicationClient?> client, InputType<TInput> type, ComponentType<TInput> component) : ITickSystem
        where TInput : unmanaged, INetSerializable<TInput>
    {
        public void Run(in TickTime time)
        {
            if (client() is { } replication && replication.TryGetOwned(component.Untyped, out EntityWorld? world, out EntityId entity))
            {
                if (inputs.Submit(type, world.Read(entity, component)) && inputs.TryGetSubmitted(type, inputs.Tick, out TInput kept))
                {
                    world.Write(entity, component) = kept;
                }
            }
        }
    }
}

/// <summary>
/// The rules of a game that turn the input of a tick into what the entity of
/// the player does, such as a wanted velocity: the logic layer of the
/// controller of a player. Give them to
/// <see cref="INetworkEntities.LinkInputs"/> so that a prediction can replay
/// them on the ticks its server has not confirmed yet.
/// </summary>
/// <typeparam name="TInput">The type of the inputs.</typeparam>
/// <remarks>
/// <para>
/// The system of the game that applies the rules each tick calls the same
/// method, on both sides, so that a replayed tick does what the tick did. The
/// rules depend only on the input, the input of the tick before, and the
/// entity: an edge, such as a button pressed, comes from comparing the two
/// inputs, never from a field of the rules, which a replay would not roll
/// back.
/// </para>
/// <para>
/// A replay runs on the loop thread, inside a tick system of the module that
/// predicts, which may write the structure of the worlds: the rules may add
/// and remove components, such as the body of a character to switch to a
/// free flight.
/// </para>
/// </remarks>
public interface IInputRules<TInput>
    where TInput : unmanaged, INetSerializable<TInput>
{
    /// <summary>Applies the input of one tick to the entity of the player.</summary>
    /// <param name="world">The world of the entity.</param>
    /// <param name="entity">The entity of the player, which holds <paramref name="input"/> in the linked component.</param>
    /// <param name="input">The input of the tick.</param>
    /// <param name="previous">The input of the tick before; the same as <paramref name="input"/> when there is none.</param>
    /// <param name="time">The tick.</param>
    [HotPath]
    void Apply(EntityWorld world, EntityId entity, in TInput input, in TInput previous, in TickTime time);
}

/// <summary>
/// The link between the inputs and a component, made with
/// <see cref="INetworkEntities.LinkInputs"/>. Dispose it to remove it.
/// </summary>
public sealed class InputLink : IDisposable
{
    private readonly TickSystemHandle _handle;
    private Action? _release;

    internal InputLink(ComponentType component, TickSystemHandle handle, Action release)
    {
        Component = component;
        _handle = handle;
        _release = release;
    }

    /// <summary>Gets the component the inputs travel in.</summary>
    public ComponentType Component { get; }

    /// <summary>Removes the link from the next tick on. Disposing it again does nothing.</summary>
    public void Dispose()
    {
        Action? release = _release;
        if (release is not null)
        {
            _release = null;
            _handle.Dispose();
            release();
        }
    }
}
