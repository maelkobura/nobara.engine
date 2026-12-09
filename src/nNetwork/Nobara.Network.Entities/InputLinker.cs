// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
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

    public InputLink Link<TInput>(ModuleContext module, InputType<TInput> type, ComponentType<TInput> component)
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
                Reads = [worlds.Structure, worlds.GetComponent(component).Data, worlds.GetComponent(replicated).Data],
                Side = Side.Client,
            });
        }

        _linked = true;
        return new InputLink(component.Untyped, handle, () => _linked = false);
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

    /// <summary>On a client, submits the component of the entity the local player owns.</summary>
    private sealed class Capture<TInput>(INetworkInputs inputs, Func<ReplicationClient?> client, InputType<TInput> type, ComponentType<TInput> component) : ITickSystem
        where TInput : unmanaged, INetSerializable<TInput>
    {
        public void Run(in TickTime time)
        {
            if (client() is { } replication && replication.TryGetOwned(component.Untyped, out EntityWorld? world, out EntityId entity))
            {
                inputs.Submit(type, world.Read(entity, component));
            }
        }
    }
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
