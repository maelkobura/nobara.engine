// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// The replication of entities. Modules mark the components that travel, on
/// both sides; a server replicates the entities it chooses to the clients
/// that see them, by snapshots that hold the differences from the state each
/// client acknowledged, filled by priority up to the budget of the client; a
/// client creates the entities from their definitions, applies the values,
/// and interpolates the entities it does not own.
/// </summary>
/// <remarks>
/// Resolve it with <c>context.Resolve&lt;INetworkEntities&gt;()</c>, after
/// declaring a dependency on <c>nobara.network.entities</c>. Call it on the
/// loop thread.
/// </remarks>
public interface INetworkEntities
{
    /// <summary>The qualified name of the component that marks a replicated entity.</summary>
    const string ReplicatedName = "nobara.network.entities.replicated";

    /// <summary>The name of the session index table of the marked components.</summary>
    const string ComponentsTable = "networkEntities.components";

    /// <summary>The name of the session index table of the entity factories.</summary>
    const string FactoriesTable = "networkEntities.factories";

    /// <summary>The most bytes of data a server gives to create an entity through a factory.</summary>
    const int MaxFactoryData = 256;

    /// <summary>Gets the component that marks a replicated entity, on both sides.</summary>
    ComponentType<ReplicatedEntity> Replicated { get; }

    /// <summary>Gets the marked components, in the order they were marked.</summary>
    IReadOnlyList<MarkedComponent> MarkedComponents { get; }

    /// <summary>
    /// Gets or sets, on a client, how far in the past the entities it does not
    /// own are shown: they are interpolated between two states received from
    /// the server. <c>networkentities.interpolationDelay</c> gives its initial
    /// value, 100 ms by default.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or above one second.</exception>
    TimeSpan InterpolationDelay { get; set; }

    /// <summary>
    /// Gets, on a client, the tick of the server, with its fraction, at which
    /// the interpolation last placed the entities the client does not own:
    /// its estimate of the tick of the server, less the interpolation delay.
    /// A prediction that runs ahead of the server measures from it how far in
    /// the past these entities are shown. 0 on a server, and before the
    /// first snapshot.
    /// </summary>
    double InterpolationTick { get; }

    /// <summary>
    /// Marks a component for replication: a struct marked
    /// <c>[NetSerializable]</c>, whose fields carry their own quantization.
    /// The module that registers the component marks it, on both sides, while
    /// it initializes; the changes of the component are tracked from then on.
    /// </summary>
    /// <typeparam name="T">The component.</typeparam>
    /// <param name="module">The module that marks it.</param>
    /// <param name="component">The component.</param>
    /// <param name="replication">How it travels; in differences, to everyone who sees the entity, when <see langword="null"/>.</param>
    /// <returns>The marked component.</returns>
    /// <exception cref="ArgumentException">The component is marked already, or the handle is not valid in this context.</exception>
    /// <exception cref="InvalidOperationException">An entity world exists, or the context started: mark components while initializing. Or 64 components are marked already.</exception>
    MarkedComponent Mark<T>(ModuleContext module, ComponentType<T> component, ComponentReplication? replication = null)
        where T : unmanaged, INetSerializable<T>;

    /// <summary>
    /// Marks a component for replication through another form on the wire,
    /// for a component that cannot be marked <c>[NetSerializable]</c> itself.
    /// </summary>
    /// <typeparam name="T">The component.</typeparam>
    /// <typeparam name="TWire">Its form on the wire.</typeparam>
    /// <param name="module">The module that marks it.</param>
    /// <param name="component">The component.</param>
    /// <param name="replication">How it travels; in differences, to everyone who sees the entity, when <see langword="null"/>.</param>
    /// <returns>The marked component.</returns>
    /// <exception cref="ArgumentException">The component is marked already, or the handle is not valid in this context.</exception>
    /// <exception cref="InvalidOperationException">An entity world exists, or the context started: mark components while initializing. Or 64 components are marked already.</exception>
    MarkedComponent Mark<T, TWire>(ModuleContext module, ComponentType<T> component, ComponentReplication? replication = null)
        where T : unmanaged
        where TWire : unmanaged, IWireForm<T, TWire>, INetSerializable<TWire>;

    /// <summary>
    /// Sends the world transform of the entities whose archetype holds a
    /// component in a precise form, for large structures that turn, such as
    /// the grids of nVoxel: the rotation on three components of 16 bits
    /// rather than 12, which keeps the error of a point 128 blocks from the
    /// origin of the entity under a centimeter. The position keeps its
    /// precision, 1/1024 of a block. Call it on both sides while the module
    /// initializes, as <see cref="Mark{T}"/>.
    /// </summary>
    /// <param name="module">The module that asks for it.</param>
    /// <param name="marker">The component the entities hold.</param>
    /// <exception cref="ArgumentException">The component was given already, or the handle is not valid in this context.</exception>
    /// <exception cref="InvalidOperationException">An entity world exists, or the context started. Or the precise form is the 65th marked component.</exception>
    void MarkPreciseTransform(ModuleContext module, ComponentType marker);

    /// <summary>
    /// Sets the importance of the entities of a definition on a server: an
    /// entity twice as important gains priority twice as fast, so it is sent
    /// more often when the budget of a client is short. 1 by default.
    /// </summary>
    /// <param name="definitionId">The identifier of the definition, such as <c>entity:example.animals.pig</c>.</param>
    /// <param name="importance">The importance, above 0.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="importance"/> is not above 0, or not finite.</exception>
    void SetImportance(string definitionId, float importance);

    /// <summary>
    /// Replicates an entity of a server to the clients that see it, until it
    /// is destroyed or <see cref="Unreplicate"/> is called. The client creates
    /// it from the same definition, which gives it its components of the
    /// client, then applies the values of its marked components.
    /// </summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity, in the world of that dimension, with a world transform.</param>
    /// <param name="definition">The definition the client creates the entity from: usually the one the server created it from.</param>
    /// <param name="owner">The connection that controls the entity, which alone receives its components for the owner; when <see langword="null"/>, the player linked to the entity by <see cref="IPlayerEntities.Bind"/>, if any.</param>
    /// <returns>The identifier of the entity on the network.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or the world is locked by a running system.</exception>
    /// <exception cref="ArgumentException">The dimension has no world, the entity is not alive, has no world transform, or is replicated already.</exception>
    NetworkEntityId Replicate(DimensionId dimension, EntityId entity, EntityDefinition definition, NetworkConnection? owner = null);

    /// <summary>
    /// Adds a factory of entities, on both sides, while the module
    /// initializes: the client calls it to create the entities a server
    /// replicates through it, which their module makes itself rather than from
    /// a definition. The two sides agree on the factories by their names,
    /// through the session index table <see cref="FactoriesTable"/>.
    /// </summary>
    /// <param name="module">The module that adds it: an exception of the factory is charged to it.</param>
    /// <param name="name">A name unique in the distribution, prefixed with the short name of the module, such as <c>nobara.network.voxel.grid</c>.</param>
    /// <param name="factory">What creates and destroys the entities on a client; a server never calls it.</param>
    /// <returns>The factory, to give to <see cref="Replicate(DimensionId, EntityId, EntityFactory, ReadOnlySpan{byte}, NetworkConnection?)"/>.</returns>
    /// <exception cref="ArgumentException">A factory of the same name exists.</exception>
    /// <exception cref="InvalidOperationException">An entity world exists, or the context started.</exception>
    EntityFactory AddFactory(ModuleContext module, string name, IReplicatedEntityFactory factory);

    /// <summary>
    /// Replicates an entity of a server that the clients create through a
    /// factory, until it is destroyed or <see cref="Unreplicate"/> is called.
    /// The client calls the factory of the same name with
    /// <paramref name="data"/>, then applies the values of the marked
    /// components; it destroys the entity through the factory.
    /// </summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity, in the world of that dimension, with a world transform.</param>
    /// <param name="factory">The factory, added on both sides.</param>
    /// <param name="data">What the client needs to create the entity, at most <see cref="MaxFactoryData"/> bytes, copied: it does not change for the life of the entity.</param>
    /// <param name="owner">The connection that controls the entity; when <see langword="null"/>, the player linked to the entity, if any.</param>
    /// <returns>The identifier of the entity on the network.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or the world is locked by a running system.</exception>
    /// <exception cref="ArgumentException">The dimension has no world, the entity is not alive, has no world transform, or is replicated already; the factory is not of this context; or the data is too long.</exception>
    NetworkEntityId Replicate(DimensionId dimension, EntityId entity, EntityFactory factory, ReadOnlySpan<byte> data, NetworkConnection? owner = null);

    /// <summary>Stops replicating an entity, which stays on the server: the clients destroy their copy.</summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <returns><see langword="false"/> when the entity was not replicated.</returns>
    /// <exception cref="InvalidOperationException">The world is locked by a running system.</exception>
    bool Unreplicate(DimensionId dimension, EntityId entity);

    /// <summary>
    /// Gives a replicated entity a box in the world on a server, for a large
    /// entity such as a grid: the entity is then in the area of interest of a
    /// client whenever its box meets the area, rather than when its position
    /// is, and its distance to the area, which sets its priority, is that of
    /// the box. The module keeps the box where the entity is, as it moves.
    /// </summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="minimum">The corner of the box with the smallest coordinates.</param>
    /// <param name="maximum">The corner of the box with the largest coordinates.</param>
    /// <exception cref="ArgumentException">The entity is not replicated, or <paramref name="minimum"/> is above <paramref name="maximum"/> on an axis.</exception>
    /// <exception cref="InvalidOperationException">The context is not a server.</exception>
    void SetBounds(DimensionId dimension, EntityId entity, in WorldPosition minimum, in WorldPosition maximum);

    /// <summary>Takes the box of an entity away on a server: its position places it in the areas again.</summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <exception cref="ArgumentException">The entity is not replicated.</exception>
    /// <exception cref="InvalidOperationException">The context is not a server.</exception>
    void ClearBounds(DimensionId dimension, EntityId entity);

    /// <summary>Gives a replicated entity another owner on a server.</summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="owner">The connection that controls it, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentException">The entity is not replicated.</exception>
    void SetOwner(DimensionId dimension, EntityId entity, NetworkConnection? owner);

    /// <summary>Gets the identifier on the network of a replicated entity, on both sides.</summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="id">The identifier, or the default value.</param>
    /// <returns><see langword="true"/> when the entity is replicated.</returns>
    bool TryGetNetworkId(DimensionId dimension, EntityId entity, out NetworkEntityId id);

    /// <summary>Gets, on a client, the local entity of an identifier of the server.</summary>
    /// <param name="id">The identifier on the network.</param>
    /// <param name="entity">The entity of the client, or the default value.</param>
    /// <returns><see langword="true"/> when the client holds the entity.</returns>
    bool TryGetEntity(NetworkEntityId id, out EntityId entity);

    /// <summary>Gets, on a client, the local entity of an identifier of the server, and the entity world that holds it.</summary>
    /// <param name="id">The identifier on the network.</param>
    /// <param name="world">The entity world of the replicated entities of the client, or <see langword="null"/>.</param>
    /// <param name="entity">The entity of the client, or the default value.</param>
    /// <returns><see langword="true"/> when the client holds the entity.</returns>
    [HotPath]
    bool TryGetEntity(NetworkEntityId id, [NotNullWhen(true)] out EntityWorld? world, out EntityId entity);

    /// <summary>
    /// Gets, on a server, the connection that owns a replicated entity: the
    /// one given to <c>Replicate</c> or <see cref="SetOwner"/>, or else the
    /// player linked to the entity by <see cref="IPlayerEntities.Bind"/>.
    /// </summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="owner">The connection of the owner, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> on a client, and for an entity that is not replicated or has no owner.</returns>
    [HotPath]
    bool TryGetOwner(DimensionId dimension, EntityId entity, [NotNullWhen(true)] out NetworkConnection? owner);

    /// <summary>
    /// Tells, on a server, whether a client holds a replicated entity: it
    /// acknowledged its creation, and has not acknowledged its destruction
    /// since (<see cref="SubscribeHoldings"/>). A client holds only the
    /// entities it sees, after the visibility filters: data sent to the
    /// holders of an entity, such as a sound that follows it, reaches no
    /// client the filters hide it from.
    /// </summary>
    /// <param name="client">The connection of the client.</param>
    /// <param name="id">The identifier of the entity, generation included.</param>
    /// <returns><see langword="false"/> on a client, and for a connection the server does not replicate to.</returns>
    [HotPath]
    bool IsHeldBy(NetworkConnection client, NetworkEntityId id);

    /// <summary>
    /// Adds a visibility filter on a server: a client sees an entity of its
    /// area of interest only when every filter lets it. The owner of an entity
    /// sees it whenever its area is in the dimension of the entity, whatever
    /// the filters and the area say. Each tick, the filter runs on the loop
    /// thread for each entity and each client whose area holds it.
    /// </summary>
    /// <param name="module">The module that adds the filter: an exception of the filter is charged to it, and the entity stays hidden.</param>
    /// <param name="filter">The filter.</param>
    /// <param name="reads">The data the filter reads besides the structure of the entity worlds, such as the <see cref="ComponentInfo.Data"/> of a component, which development mode checks.</param>
    /// <returns>The handle; dispose it to remove the filter.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server.</exception>
    VisibilityFilterHandle AddVisibilityFilter(ModuleContext module, VisibilityFilter filter, ReadOnlySpan<JobData> reads = default);

    /// <summary>
    /// Hears, on a server, each change in what a client holds of a replicated
    /// entity: it holds the entity once it acknowledged its creation, and no
    /// longer once it acknowledged its destruction, or as soon as the server
    /// creates it again before that, since the client may have forgotten it.
    /// A module that sends a client data about an entity, such as the blocks
    /// of a grid, waits for the client to hold it. Nothing is heard for a
    /// client that leaves, nor at the end of the world session: the handlers
    /// of the connections and of the sessions see those.
    /// </summary>
    /// <param name="module">The module that subscribes: an exception of the handler is charged to it.</param>
    /// <param name="handler">The handler, called on the loop thread after the step that found the change.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server.</exception>
    EntityHoldingSubscription SubscribeHoldings(ModuleContext module, EntityHoldingHandler handler);

    /// <summary>Gets what a server sent to a client.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="statistics">The counters, since the client entered the world.</param>
    /// <returns><see langword="false"/> when the context is not a server or does not replicate to the connection.</returns>
    bool TryGetStatistics(NetworkConnection connection, out EntityReplicationStatistics statistics);

    /// <summary>Gets what a client received, since it connected.</summary>
    /// <param name="statistics">The counters.</param>
    /// <returns><see langword="false"/> when the context is not a client.</returns>
    bool TryGetReceiveStatistics(out EntityReceiveStatistics statistics);

    /// <summary>
    /// Gets whether the inputs are linked with rules
    /// (<see cref="LinkInputs"/>), which a prediction can replay with
    /// <see cref="ReplayInput"/>. nPhysics predicts the entity of the player
    /// only then: without rules, the client cannot move it as the server
    /// does, and shows it as the snapshots place it.
    /// </summary>
    bool HasInputRules { [HotPath] get; }

    /// <summary>
    /// Links the inputs of the players to a component of the entity each one
    /// controls, at the initialization of the module that declared the
    /// inputs, on both sides. On a client, each tick, in the stage of the
    /// inputs, the component of the entity the local player owns is
    /// submitted, then set to the input as the server reads it, quantized.
    /// On a server, before the logic of the tick, the input of each player is
    /// written into the component of the entity bound to it
    /// (<see cref="IPlayerEntities.Bind"/>), which gets the component when it
    /// lacks it. Rules that run after the stage of the inputs, such as in
    /// <see cref="TickStages.World"/>, read on both sides the same input.
    /// </summary>
    /// <typeparam name="TInput">The type of the inputs, also the type of the component.</typeparam>
    /// <param name="module">The module that links them: the names of the tick systems start with its identifier.</param>
    /// <param name="type">The type of the inputs, declared with <see cref="INetworkInputs.Declare{TInput}"/>.</param>
    /// <param name="component">The component the controller of the player writes, and its logic reads.</param>
    /// <param name="rules">The rules of the game that turn an input into what the entity does, which a prediction replays with <see cref="ReplayInput"/>; <see langword="null"/> when nothing is predicted. The game still applies them itself each tick.</param>
    /// <param name="ruleReads">The data the rules only read besides the structure of the entity worlds, such as the <see cref="ComponentInfo.Data"/> of a component, which development mode checks while they replay.</param>
    /// <param name="ruleWrites">The data the rules write besides the linked component, such as the intent of a character, or <see cref="IEntityWorlds.Structure"/> to add or remove components.</param>
    /// <returns>The link; dispose it to remove it.</returns>
    /// <exception cref="InvalidOperationException">The inputs are linked already, or the order of the tick is resolved.</exception>
    InputLink LinkInputs<TInput>(ModuleContext module, InputType<TInput> type, ComponentType<TInput> component, IInputRules<TInput>? rules = null, ReadOnlySpan<JobData> ruleReads = default, ReadOnlySpan<JobData> ruleWrites = default)
        where TInput : unmanaged, INetSerializable<TInput>;

    /// <summary>
    /// Gets, on a client, the replicated entity the local player owns that
    /// holds a component, such as the entity a prediction moves.
    /// </summary>
    /// <param name="component">The component.</param>
    /// <param name="world">The world of the entity, or <see langword="null"/>.</param>
    /// <param name="entity">The entity, or the default value.</param>
    /// <returns><see langword="false"/> when the context is not a client or no owned entity holds the component.</returns>
    [HotPath]
    bool TryGetOwned(ComponentType component, [NotNullWhen(true)] out EntityWorld? world, out EntityId entity);

    /// <summary>
    /// Sets, on a client, whether a prediction places an entity the local
    /// player owns. The snapshots no longer write the transform of a
    /// predicted entity, which is in the past of the client; they still write
    /// its other components. An entity the player stops owning is no longer
    /// predicted.
    /// </summary>
    /// <param name="world">The world of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="predicted">Whether a prediction places it.</param>
    /// <returns><see langword="false"/> when the context is not a client, or the entity is not a replicated entity the local player owns.</returns>
    [HotPath]
    bool SetPredicted(EntityWorld world, EntityId entity, bool predicted);

    /// <summary>
    /// Replays, on a client, the input of a past tick on the entity of the
    /// local player, for a prediction that starts again from a state of the
    /// server: writes the input submitted for that tick into the linked
    /// component, then runs the rules of the link
    /// (<see cref="IInputRules{TInput}.Apply"/>) with it and the input of the
    /// tick before. An exception of the rules is charged to the module that
    /// linked the inputs.
    /// </summary>
    /// <param name="world">The world of the entity.</param>
    /// <param name="entity">The entity of the local player.</param>
    /// <param name="tick">The number of the tick on the network (<see cref="INetworkInputs.Tick"/>).</param>
    /// <param name="time">The tick given to the rules.</param>
    /// <returns><see langword="false"/> when the context is not a client, the inputs are not linked, or no input was submitted for that tick, still kept (the last 64 ticks).</returns>
    [HotPath]
    bool ReplayInput(EntityWorld world, EntityId entity, ulong tick, in TickTime time);
}

/// <summary>What a server sent to one client.</summary>
public readonly record struct EntityReplicationStatistics
{
    /// <summary>Gets the snapshots sent, one message each.</summary>
    public long Snapshots { get; init; }

    /// <summary>Gets the bytes of the snapshots sent, without the headers of the packets.</summary>
    public long SnapshotBytes { get; init; }

    /// <summary>Gets the states of entities sent, each counted once per snapshot that holds it.</summary>
    public long EntitiesSent { get; init; }

    /// <summary>Gets the states of entities that waited for a later tick, for lack of budget, each counted once per tick.</summary>
    public long EntitiesDeferred { get; init; }

    /// <summary>Gets the entities the client sees now.</summary>
    public int VisibleEntities { get; init; }

    /// <summary>Gets how far behind, on average, the client is on the entities it sees and acknowledged once: for each, 0 when the state it acknowledged is current, otherwise the ticks since that state; 0 when it sees none.</summary>
    public double AverageAcknowledgedAge { get; init; }

    /// <summary>Gets the creations of entities the client acknowledged.</summary>
    public long Creations { get; init; }

    /// <summary>Gets the destructions of entities the client acknowledged.</summary>
    public long Destructions { get; init; }
}

/// <summary>What a client received from its server.</summary>
public readonly record struct EntityReceiveStatistics
{
    /// <summary>Gets the snapshots received and read.</summary>
    public long Snapshots { get; init; }

    /// <summary>Gets the bytes of the snapshots received.</summary>
    public long SnapshotBytes { get; init; }

    /// <summary>
    /// Gets the snapshots that were not acknowledged: those that could not be
    /// read to their end, older than one read already, or whose dimension had
    /// no world. The entities read before an error stay applied; the server
    /// sends the content again.
    /// </summary>
    public long Rejected { get; init; }

    /// <summary>Gets the replicated entities the client holds now.</summary>
    public int Entities { get; init; }

    /// <summary>Gets the entities created.</summary>
    public long Created { get; init; }

    /// <summary>Gets the entities the client destroyed: at the request of the server, or for a change of dimension or a closed connection.</summary>
    public long Destroyed { get; init; }

    /// <summary>Gets the ticks in which at least one entity was extrapolated, for lack of a newer state.</summary>
    public long ExtrapolatedTicks { get; init; }
}
