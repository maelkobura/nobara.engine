// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Entity;

/// <summary>Why an entity leaves its world.</summary>
public enum EntityRemovalReason
{
    /// <summary>The game destroyed it, or its parent with it: it is gone for good.</summary>
    Destroyed,

    /// <summary>It leaves memory, and what it holds is kept elsewhere or goes with its owner: its chunk unloads, or its player disconnects.</summary>
    Unloaded,
}

/// <summary>An entity about to leave its world.</summary>
/// <param name="World">The world, where the entity is still alive with its components.</param>
/// <param name="Entity">The entity.</param>
/// <param name="Reason">Why it leaves.</param>
[HotPath]
public readonly record struct EntityRemoval(EntityWorld World, EntityId Entity, EntityRemovalReason Reason);

/// <summary>A subscription to the removal of entities, from <see cref="IEntityWorlds.SubscribeRemoving"/>. Dispose it to unsubscribe.</summary>
public sealed class EntityRemovalSubscription : IDisposable
{
    private readonly Action<EntityRemoval> _handler;
    private readonly ModuleContext _module;
    private Action<EntityRemovalSubscription>? _remove;

    internal EntityRemovalSubscription(ModuleContext module, int component, Action<EntityRemoval> handler, Action<EntityRemovalSubscription> remove) =>
        (_module, Component, _handler, _remove) = (module, component, handler, remove);

    /// <summary>Gets whether the subscription was disposed.</summary>
    public bool IsRevoked
    {
        [HotPath]
        get => _remove is null;
    }

    /// <summary>Gets the index of the component that the entities have.</summary>
    internal int Component { [HotPath] get; }

    /// <summary>Unsubscribes: the handler is not called any more.</summary>
    public void Dispose()
    {
        Action<EntityRemovalSubscription>? remove = _remove;
        _remove = null;
        remove?.Invoke(this);
    }

    /// <summary>Calls the handler; what it throws follows the error policy of its module.</summary>
    [HotPath]
    internal void Notify(in EntityRemoval removal)
    {
        if (IsRevoked || !_module.IsModuleActive(_module.Module.Id))
        {
            return;
        }

        try
        {
            _handler(removal);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            _module.ReportFault(exception);
        }
    }
}
