// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The measurements of the streaming of chunks, for a debug window or a
/// benchmark. Resolve it with <c>context.Resolve&lt;INetworkChunks&gt;()</c>,
/// after declaring a dependency on <c>nobara.network.voxel</c>. Call every
/// member on the loop thread of the context.
/// </summary>
public interface INetworkChunks
{
    /// <summary>The most bytes of one attachment of a chunk (<see cref="AddAttachment"/>).</summary>
    const int MaxAttachmentSize = 32 * 1024;

    /// <summary>
    /// Adds data that a module sends with each chunk of the terrains: with the
    /// blocks when a client receives the chunk, or alone when the data
    /// changes later. Call it on both sides, while the module initializes: a
    /// server refuses a client that does not have the same attachments.
    /// </summary>
    /// <typeparam name="TContent">The content for one chunk.</typeparam>
    /// <param name="module">The module that adds it, which the faults of the handler are charged to.</param>
    /// <param name="name">The name of the attachment in the module, such as <c>biomes</c>.</param>
    /// <param name="handler">Writes, reads, and takes the contents.</param>
    /// <returns>The attachment, which a server gives the content of each chunk to.</returns>
    /// <exception cref="ArgumentException">The module has an attachment of that name already.</exception>
    /// <exception cref="InvalidOperationException">The context started: add attachments while initializing.</exception>
    ChunkAttachment<TContent> AddAttachment<TContent>(ModuleContext module, string name, IChunkAttachmentHandler<TContent> handler)
        where TContent : class;

    /// <summary>
    /// Adds a kind of update of the chunks of the terrains, for the data that
    /// a module writes in them without a batch of blocks, such as a channel
    /// written in place. Call it on both sides, while the module initializes.
    /// </summary>
    /// <param name="module">The module that adds it, which the faults of the handler are charged to.</param>
    /// <param name="name">The name of the message type of the updates, such as <c>fluid.cells</c>.</param>
    /// <param name="handler">Sends the updates on a server, and applies them on a client.</param>
    /// <returns>The updates, which the handler sends with.</returns>
    /// <exception cref="ArgumentException">A message type has the name already.</exception>
    /// <exception cref="InvalidOperationException">The context started: add updates while initializing.</exception>
    ChunkUpdates AddUpdates(ModuleContext module, string name, IChunkUpdateHandler handler);

    /// <summary>Gets what went through a kind of updates.</summary>
    /// <param name="name">The name given to <see cref="AddUpdates"/>.</param>
    /// <param name="connection">On a server, the connection of a client; on a client, the one to its server.</param>
    /// <param name="statistics">Receives the measurements, or the default when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when no module added such updates, and on a server when the connection has no area of interest.</returns>
    bool TryGetUpdateStatistics(string name, NetworkConnection connection, out ChunkUpdateStatistics statistics);

    /// <summary>Gets, on a server, what it sent to one client so far.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="statistics">Receives the measurements, or the default when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> on a client, and for a connection that has no area of interest: a client that has not entered the world, or that left.</returns>
    bool TryGetStatistics(NetworkConnection connection, out ChunkStreamStatistics statistics);

    /// <summary>Gets, on a client, what it received from its server on its last connection.</summary>
    /// <param name="statistics">Receives the measurements, or the default when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> on a server, and on a client before its first connection entered the world.</returns>
    bool TryGetReceiveStatistics(out ChunkReceiveStatistics statistics);

    /// <summary>
    /// Calls a handler for each display event a server sends with the
    /// differences of a chunk: the cause of a change of blocks, and what the
    /// effects of the client need (the cells, the kind of change, the actor).
    /// The handler runs on the loop thread of the client, as the difference
    /// arrives and before its blocks are applied; it never runs on a server.
    /// </summary>
    /// <param name="module">The module that subscribes, which a fault of the handler is imputed to.</param>
    /// <param name="handler">The handler. The event is its own: it may keep it.</param>
    /// <returns>The subscription; dispose it to stop.</returns>
    IDisposable SubscribeDisplayEvents(ModuleContext module, Action<ChunkDisplayEvent> handler);

    /// <summary>Gets what became of the block requests: on a client, those of its last connection; on a server, those of all its clients.</summary>
    /// <param name="statistics">Receives the measurements, or the default when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> on a client before its first connection.</returns>
    bool TryGetRequestStatistics(out BlockRequestStatistics statistics);
}

/// <summary>One cell a display event reports, with the states as the client knows them.</summary>
/// <param name="LocalIndex">The index of the cell in its chunk.</param>
/// <param name="OldState">The state before: air for a block that was placed.</param>
/// <param name="NewState">The state after: air for a block that was broken.</param>
public readonly record struct DisplayCell(int LocalIndex, uint OldState, uint NewState);

/// <summary>
/// The display event of a change of blocks: its cause and its actor, and the
/// cells it changed in the chunk. It serves the effects of the client (sounds,
/// particles, cracks), never the state of the world, which comes from the
/// blocks of the difference.
/// </summary>
public sealed class ChunkDisplayEvent
{
    internal ChunkDisplayEvent(ChunkCoordinate chunk, string cause, BlockActorKind actorKind, ulong actorEntity, NetworkEntityId actorNetworkId, string actorName, int cellCount, IReadOnlyList<DisplayCell> cells)
    {
        Chunk = chunk;
        Cause = cause;
        ActorKind = actorKind;
        ActorEntity = actorEntity;
        ActorNetworkId = actorNetworkId;
        ActorName = actorName;
        CellCount = cellCount;
        Cells = cells;
    }

    /// <summary>Gets the chunk the event happened in: of the terrain, or of <see cref="Grid"/>.</summary>
    public ChunkCoordinate Chunk { get; }

    /// <summary>Gets the replicated grid the event happened in, or <see langword="null"/> for the terrain.</summary>
    public Grid? Grid { get; internal set; }

    /// <summary>Gets the name of the cause of the change, such as <c>hand</c> or <c>explosion</c> (<c>BlockCause.Name</c>).</summary>
    public string Cause { get; }

    /// <summary>Gets what the actor was.</summary>
    public BlockActorKind ActorKind { get; }

    /// <summary>Gets the identifier of the entity of the actor on the server, for <see cref="BlockActorKind.Entity"/>; it names no entity of the client.</summary>
    public ulong ActorEntity { get; }

    /// <summary>
    /// Gets the network identifier of the entity of the actor when it is the
    /// entity of a player and the server replicates it; the default value
    /// otherwise, including for the entities of other actors, which the
    /// server does not translate.
    /// </summary>
    public NetworkEntityId ActorNetworkId { get; }

    /// <summary>
    /// Gets whether the actor is a replicated entity the local player owns:
    /// the change was caused by the local player, and the client already
    /// predicted it when the change came from one of its requests. A game uses
    /// it not to play twice an effect it played at the prediction.
    /// </summary>
    public bool IsLocalActor { get; internal set; }

    /// <summary>Gets the name of the command or of the plugin of the actor; empty otherwise.</summary>
    public string ActorName { get; }

    /// <summary>Gets the number of cells the cause changed in the chunk, which may be more than <see cref="Cells"/> lists.</summary>
    public int CellCount { get; }

    /// <summary>Gets the first cells of the change, at most 32, in the order of the server: enough for the position, and the kind of change, of an effect.</summary>
    public IReadOnlyList<DisplayCell> Cells { get; }
}

/// <summary>
/// What became of the block requests: on a client, those it sent its server
/// on its last connection; on a server, those its clients sent it since it
/// started.
/// </summary>
/// <param name="Sent">The requests a client sent; zero on a server.</param>
/// <param name="Received">The requests a server received; zero on a client.</param>
/// <param name="Accepted">The requests the server applied, if only in part.</param>
/// <param name="Refused">The requests the server refused: a check or a hook said no.</param>
/// <param name="Expired">The requests a client stopped waiting for, without an answer of its server; zero on a server.</param>
/// <param name="Rejected">The requests a server refused unread: malformed, or above the rate of <see cref="NetworkVoxelSettings.RequestRate"/>; zero on a client.</param>
/// <param name="Pending">The requests that wait: for an answer on a client, for their batch on a server.</param>
public readonly record struct BlockRequestStatistics(long Sent, long Received, long Accepted, long Refused, long Expired, long Rejected, int Pending);

/// <summary>What a server sent to one client, since the client entered the world.</summary>
/// <param name="ChunksSent">The number of chunk records sent.</param>
/// <param name="BytesSent">The bytes of the messages that carried them, compressed, with the flag of each fragment.</param>
/// <param name="RawBytes">The bytes of the same chunks and heights before compression.</param>
/// <param name="PendingChunks">The chunks of the area of the client that wait to be sent.</param>
/// <param name="SimulationAreaTime">The simulated time from the creation of the area, or from its last move to another dimension, until every chunk of the simulation extent was sent; <see langword="null"/> until then.</param>
/// <param name="ViewLimit">The cap on the view radius of the area (<see cref="InterestArea.ViewLimit"/>), or <see langword="null"/> without one.</param>
/// <param name="Diffs">What it sent of the changes of the chunks it holds.</param>
/// <param name="AttachmentsSent">The attachments sent alone, because their data changed in a chunk the client held (<see cref="ChunkAttachment{TContent}.Set"/>).</param>
/// <param name="AttachmentBytes">The bytes of the messages that carried them.</param>
public readonly record struct ChunkStreamStatistics(long ChunksSent, long BytesSent, long RawBytes, int PendingChunks, TimeSpan? SimulationAreaTime, int? ViewLimit, DiffStreamStatistics Diffs = default, long AttachmentsSent = 0, long AttachmentBytes = 0);

/// <summary>What a server sent to one client of the changes of the chunks it holds, since the client entered the world.</summary>
/// <param name="ListDiffs">The differences sent as a list of cells.</param>
/// <param name="FullDiffs">The differences sent as the whole chunk, the more compact of the two.</param>
/// <param name="CompressedDiffs">The differences whose payload was compressed, above the threshold of <see cref="NetworkVoxelSettings.DiffCompressionThreshold"/>.</param>
/// <param name="BytesSent">The bytes of the messages that carried them, compressed, with the flag of each fragment.</param>
/// <param name="RawBytes">The bytes of the same differences before compression.</param>
/// <param name="Resends">The times the client asked for a chunk again, whole, because it could not apply a difference.</param>
public readonly record struct DiffStreamStatistics(long ListDiffs, long FullDiffs, long CompressedDiffs, long BytesSent, long RawBytes, long Resends = 0)
{
    /// <summary>Gets the number of differences sent.</summary>
    public long Total => ListDiffs + FullDiffs;
}

/// <summary>What a client received from its server, since its connection entered the world.</summary>
/// <param name="ChunksReceived">The number of chunk records received whole, with a valid header.</param>
/// <param name="BytesReceived">The bytes of the messages that carried chunk records, with the flag of each fragment, refused ones included.</param>
/// <param name="RejectedRecords">The records refused: a malformed fragment or header, or a chunk that does not read, which is then left empty.</param>
/// <param name="SimulationAreaLoadTime">The time from the receipt of the area, or from its last move to another dimension, until the server had sent the simulation extent and every chunk of it was loaded, and meshed with nVoxel.Renderer; <see langword="null"/> until then.</param>
/// <param name="Diffs">What it received of the changes of its chunks.</param>
/// <param name="AttachmentsReceived">The attachments received alone.</param>
/// <param name="AttachmentsRejected">The attachments whose bytes do not read, with a chunk or alone.</param>
public readonly record struct ChunkReceiveStatistics(long ChunksReceived, long BytesReceived, long RejectedRecords, TimeSpan? SimulationAreaLoadTime, DiffReceiveStatistics Diffs = default, long AttachmentsReceived = 0, long AttachmentsRejected = 0);

/// <summary>What a client received of the changes of its chunks, since its connection entered the world.</summary>
/// <param name="DiffsReceived">The differences received whole, with a valid header.</param>
/// <param name="BytesReceived">The bytes of the messages that carried them, with the flag of each fragment.</param>
/// <param name="DiffsApplied">The differences applied to a chunk.</param>
/// <param name="VersionMismatches">The differences whose version before is not the one of the chunk: each was dropped and its chunk asked again, whole. The server and the channel make this never happen; a count above zero is a bug.</param>
/// <param name="DiffsRejected">The differences that do not read: a malformed header, payload, or cell. Their chunk is asked again, whole.</param>
/// <param name="ResendsRequested">The times the client asked for a chunk again.</param>
public readonly record struct DiffReceiveStatistics(long DiffsReceived, long BytesReceived, long DiffsApplied, long VersionMismatches, long DiffsRejected, long ResendsRequested);

/// <summary>The published measurements: those of the streamer on a server, those of the receiver on a client.</summary>
internal sealed class NetworkChunks : INetworkChunks
{
    private readonly List<DisplaySubscription> _subscriptions = [];

    /// <summary>Gets the attachments that modules add to the chunks.</summary>
    public ChunkAttachmentRegistry Attachments { get; } = new();

    /// <summary>Gets the kinds of updates that modules send, by <see cref="ChunkUpdates.Index"/>.</summary>
    public List<ChunkUpdates> Updates { get; } = [];

    /// <summary>Gets or sets the network of the context, once the extension initialized.</summary>
    public INetwork? Network { get; set; }

    /// <summary>Gets or sets the streamer of a server, once the extension initialized.</summary>
    public ChunkStreamer? Streamer { get; set; }

    /// <summary>Gets or sets the receiver of a client, once the extension initialized.</summary>
    public ChunkReceiver? Receiver { get; set; }

    /// <summary>Gets or sets the block requests of a server.</summary>
    public BlockRequestServer? Requests { get; set; }

    /// <summary>Gets or sets the block requests of a client.</summary>
    public BlockRequestRouter? Router { get; set; }

    /// <inheritdoc/>
    public bool TryGetStatistics(NetworkConnection connection, out ChunkStreamStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (Streamer is null)
        {
            statistics = default;
            return false;
        }

        return Streamer.TryGetStatistics(connection, out statistics);
    }

    /// <inheritdoc/>
    public bool TryGetReceiveStatistics(out ChunkReceiveStatistics statistics)
    {
        if (Receiver is null)
        {
            statistics = default;
            return false;
        }

        return Receiver.TryGetStatistics(out statistics);
    }

    /// <inheritdoc/>
    public bool TryGetRequestStatistics(out BlockRequestStatistics statistics)
    {
        if (Requests is not null)
        {
            statistics = Requests.Statistics;
            return true;
        }

        if (Router is not null)
        {
            return Router.TryGetStatistics(out statistics);
        }

        statistics = default;
        return false;
    }

    /// <inheritdoc/>
    public ChunkAttachment<TContent> AddAttachment<TContent>(ModuleContext module, string name, IChunkAttachmentHandler<TContent> handler)
        where TContent : class => Attachments.Add(module, name, handler);

    /// <inheritdoc/>
    public ChunkUpdates AddUpdates(ModuleContext module, string name, IChunkUpdateHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        if (Attachments.Closed || Network is null) throw new InvalidOperationException($"Module '{module.Module.Id}' adds the chunk updates '{name}' outside its initialization: declare a dependency on '{NetworkVoxelModule.ModuleId}', and add them while the module initializes.");

        // On the channel of the chunks, which keeps the updates in order with the records and the differences.
        ByteMessageType type = Network.DeclareBytes(name, NetworkChannel.Chunks, MessageDirection.ServerToClient, ChunkUpdates.MaxMessageSize, MessageRate.Unlimited);
        var updates = new ChunkUpdates(module, name, handler, type, Updates.Count) { Streamer = Streamer };
        Updates.Add(updates);
        Receiver?.Attach(updates);
        return updates;
    }

    /// <inheritdoc/>
    public bool TryGetUpdateStatistics(string name, NetworkConnection connection, out ChunkUpdateStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(connection);
        statistics = default;
        if (Updates.Find(updates => updates.Name == name) is not { } found) return false;
        if (Streamer is not null) return Streamer.TryGetUpdateStatistics(found, connection, out statistics);
        if (Receiver is null) return false;
        statistics = Receiver.GetUpdateStatistics(found);
        return true;
    }

    /// <inheritdoc/>
    public IDisposable SubscribeDisplayEvents(ModuleContext module, Action<ChunkDisplayEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new DisplaySubscription(this, module, handler);
        _subscriptions.Add(subscription);
        return subscription;
    }

    /// <summary>Hands a display event to the subscribers, each fault imputed to its module.</summary>
    /// <param name="chunkEvent">The event.</param>
    public void Raise(ChunkDisplayEvent chunkEvent)
    {
        for (int i = 0; i < _subscriptions.Count; i++)
        {
            DisplaySubscription subscription = _subscriptions[i];
            try
            {
                subscription.Handler(chunkEvent);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                subscription.Module.Logger.Error($"A handler of the display events of chunks failed: {exception.Message}");
            }
        }
    }

    private sealed class DisplaySubscription(NetworkChunks owner, ModuleContext module, Action<ChunkDisplayEvent> handler) : IDisposable
    {
        public ModuleContext Module { get; } = module;

        public Action<ChunkDisplayEvent> Handler { get; } = handler;

        public void Dispose() => owner._subscriptions.Remove(this);
    }
}
