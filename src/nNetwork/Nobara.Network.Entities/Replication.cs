// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>How the values of a replicated component travel.</summary>
public enum ReplicationMode
{
    /// <summary>The whole value is sent each time one of its fields changed.</summary>
    Full,

    /// <summary>Only the fields that changed since the state the client acknowledged are sent.</summary>
    Delta,
}

/// <summary>Which clients receive a replicated component.</summary>
public enum ReplicationAudience
{
    /// <summary>Every client that sees the entity.</summary>
    Everyone,

    /// <summary>Only the client that owns the entity, such as private statistics or cooldowns.</summary>
    Owner,
}

/// <summary>How a component is replicated, given when it is marked.</summary>
public sealed class ComponentReplication
{
    /// <summary>Gets how its values travel; <see cref="ReplicationMode.Delta"/> by default.</summary>
    public ReplicationMode Mode { get; init; } = ReplicationMode.Delta;

    /// <summary>Gets which clients receive it; <see cref="ReplicationAudience.Everyone"/> by default.</summary>
    public ReplicationAudience Audience { get; init; } = ReplicationAudience.Everyone;
}

/// <summary>
/// The form in which a component travels, when the component itself cannot
/// be marked <c>[NetSerializable]</c>, such as a type of a module that does
/// not depend on nNetwork, or one whose fields need another encoding. The
/// form is a serializable struct; the component converts to it on the server,
/// and the form is applied to the component on the client.
/// </summary>
/// <typeparam name="TComponent">The component.</typeparam>
/// <typeparam name="TSelf">The form itself, a struct marked <c>[NetSerializable]</c>.</typeparam>
/// <remarks>The members are hot path code: they allocate nothing.</remarks>
public interface IWireForm<TComponent, TSelf>
    where TComponent : unmanaged
    where TSelf : unmanaged, IWireForm<TComponent, TSelf>, INetSerializable<TSelf>
{
    /// <summary>Converts a value of the component into its form on the wire.</summary>
    /// <param name="value">The value of the component on the server.</param>
    /// <returns>The form.</returns>
    [HotPath]
    static abstract TSelf From(in TComponent value);

    /// <summary>Applies a form received to the component of a client.</summary>
    /// <param name="form">The form.</param>
    /// <param name="value">The value of the component, which the form updates.</param>
    [HotPath]
    static abstract void ApplyTo(in TSelf form, ref TComponent value);
}

/// <summary>A component marked for replication.</summary>
public sealed class MarkedComponent
{
    internal MarkedComponent(int index, ComponentType component, string name, string moduleId, ReplicationMode mode, ReplicationAudience audience)
    {
        Index = index;
        Component = component;
        Name = name;
        ModuleId = moduleId;
        Mode = mode;
        Audience = audience;
    }

    /// <summary>Gets the component.</summary>
    public ComponentType Component { get; }

    /// <summary>Gets the qualified name of the component.</summary>
    public string Name { get; }

    /// <summary>Gets the module that marked the component.</summary>
    public string ModuleId { get; }

    /// <summary>Gets how its values travel.</summary>
    public ReplicationMode Mode { get; }

    /// <summary>Gets which clients receive it.</summary>
    public ReplicationAudience Audience { get; }

    /// <summary>Gets the position of the component among the marked components, the same on both sides: its identifier on the wire.</summary>
    internal int Index { get; }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>
/// Tells whether a client may see an entity that is in its area of interest.
/// It runs on the loop thread of the server, once per tick for each entity in
/// the area of each client: it is hot path code, and allocates nothing.
/// </summary>
/// <param name="client">The connection of the client.</param>
/// <param name="dimension">The dimension of the entity.</param>
/// <param name="entity">The entity, in the world of that dimension.</param>
/// <returns><see langword="false"/> to hide the entity from the client.</returns>
public delegate bool VisibilityFilter(NetworkConnection client, DimensionId dimension, EntityId entity);

/// <summary>A visibility filter added to a server; dispose it to remove the filter.</summary>
public sealed class VisibilityFilterHandle : IDisposable
{
    private Action<VisibilityFilterHandle>? _remove;

    internal VisibilityFilterHandle(ModuleContext module, VisibilityFilter filter, LoopAccess access, Action<VisibilityFilterHandle> remove)
    {
        Module = module;
        Filter = filter;
        Access = access;
        _remove = remove;
    }

    /// <summary>Gets the module that added the filter: an exception of the filter is charged to it.</summary>
    public string ModuleId => Module.Module.Id;

    internal ModuleContext Module { get; }

    /// <summary>Gets whether the filter is still in place.</summary>
    public bool IsActive
    {
        [HotPath]
        get => _remove is not null;
    }

    internal VisibilityFilter Filter { get; }

    /// <summary>Gets what the filter reads, which development mode checks while it runs.</summary>
    internal LoopAccess Access { get; }

    /// <summary>Removes the filter: it no longer runs from the next tick on. Calling it again does nothing.</summary>
    public void Dispose()
    {
        Action<VisibilityFilterHandle>? remove = _remove;
        _remove = null;
        remove?.Invoke(this);
    }
}

/// <summary>
/// A change in what a client holds of a replicated entity, on a server: it
/// holds the entity once it acknowledged its creation, and no longer holds it
/// once it acknowledged its destruction, or as soon as the server creates it
/// again before that acknowledgment, since the client may have forgotten it.
/// </summary>
/// <param name="Client">The connection of the client.</param>
/// <param name="Id">The identifier of the entity on the network.</param>
/// <param name="Dimension">The dimension of the entity.</param>
/// <param name="Entity">The entity of the server, which may be gone when the client no longer holds it.</param>
/// <param name="Held">Whether the client holds the entity from now on.</param>
[HotPath]
public readonly record struct EntityHolding(NetworkConnection Client, NetworkEntityId Id, DimensionId Dimension, EntityId Entity, bool Held);

/// <summary>Hears a change in what a client holds of a replicated entity, on the loop thread of the server.</summary>
/// <param name="holding">The change.</param>
public delegate void EntityHoldingHandler(in EntityHolding holding);

/// <summary>A handler of the holdings of a server; dispose it to remove the handler.</summary>
public sealed class EntityHoldingSubscription : IDisposable
{
    private Action<EntityHoldingSubscription>? _remove;

    internal EntityHoldingSubscription(ModuleContext module, EntityHoldingHandler handler, Action<EntityHoldingSubscription> remove)
    {
        Module = module;
        Handler = handler;
        _remove = remove;
    }

    /// <summary>Gets whether the handler still hears the holdings.</summary>
    public bool IsActive
    {
        [HotPath]
        get => _remove is not null;
    }

    internal ModuleContext Module { get; }

    internal EntityHoldingHandler Handler { get; }

    /// <summary>Removes the handler. Calling it again does nothing.</summary>
    public void Dispose()
    {
        Action<EntityHoldingSubscription>? remove = _remove;
        _remove = null;
        remove?.Invoke(this);
    }
}
