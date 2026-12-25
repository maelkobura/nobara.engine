// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Game;
using Nobara.Items;
using ItemBlockFace = Nobara.Items.BlockFace;

namespace Nobara.Voxel;

/// <summary>A value of block data detached while a block is replaced.</summary>
public readonly record struct BlockDataEntry(IBlockDataType Type, object Value);

/// <summary>The block data detached from one cell by a batch.</summary>
public sealed class RemovedBlockData
{
    internal RemovedBlockData(IReadOnlyList<BlockDataEntry> values) => Values = values;

    /// <summary>Gets the detached values, in their declaration order.</summary>
    public IReadOnlyList<BlockDataEntry> Values { get; }
}

/// <summary>One cell reported by a voxel batch notification.</summary>
public readonly struct VoxelBlockChange
{
    /// <summary>Initializes a changed-cell notification.</summary>
    [HotPath]
    public VoxelBlockChange(int localIndex, uint oldState, uint newState, bool dataChanged, RemovedBlockData? removedData)
    {
        LocalIndex = localIndex;
        OldState = oldState;
        NewState = newState;
        DataChanged = dataChanged;
        RemovedData = removedData;
    }

    /// <summary>Gets the local index in the chunk.</summary>
    public int LocalIndex { get; }

    /// <summary>Gets the state before the batch.</summary>
    public uint OldState { get; }

    /// <summary>Gets the state after the batch.</summary>
    public uint NewState { get; }

    /// <summary>Gets whether block data or channels changed.</summary>
    public bool DataChanged { get; }

    /// <summary>Gets the data detached from the old cell.</summary>
    public RemovedBlockData? RemovedData { get; }
}

/// <summary>A notification for one chunk after one batch was applied.</summary>
public sealed class VoxelBatchNotification
{
    internal VoxelBatchNotification(Grid grid, ChunkCoordinate chunk, IReadOnlyList<VoxelBlockChange> changes, BlockCause cause, bool technical, BlockActor actor = default, bool hasRemovedData = false)
    {
        Grid = grid;
        Chunk = chunk;
        Changes = changes;
        Cause = cause;
        IsTechnical = technical;
        Actor = actor;
        HasRemovedData = hasRemovedData;
    }

    /// <summary>Gets the changed grid.</summary>
    public Grid Grid { get; }

    /// <summary>Gets the changed chunk.</summary>
    public ChunkCoordinate Chunk { get; }

    /// <summary>
    /// Gets the changes in local chunk-index order. Those of a chunk that a
    /// provider filled (<see cref="BlockCause.Generation"/>) can be read only
    /// while the handler runs, on any thread: a handler copies those it keeps.
    /// Reading one afterward may throw <see cref="InvalidOperationException"/>.
    /// </summary>
    public IReadOnlyList<VoxelBlockChange> Changes { get; }

    /// <summary>Gets the cause carried by the batch.</summary>
    public BlockCause Cause { get; }

    /// <summary>Gets whether the batch was a technical modification.</summary>
    public bool IsTechnical { get; }

    /// <summary>Gets who acted: the actor of the batch, or <see cref="BlockActorKind.None"/> for a chunk produced by a provider.</summary>
    public BlockActor Actor { get; }

    /// <summary>
    /// Gets whether a change has <see cref="VoxelBlockChange.RemovedData"/>. A
    /// handler that only follows block data reads it first, rather than going
    /// through the changes: a chunk that loads reports up to 32,768 of them,
    /// and removes no data.
    /// </summary>
    public bool HasRemovedData { get; }
}

/// <summary>A revocable voxel notification subscription.</summary>
public sealed class VoxelNotificationHandle : IDisposable
{
    private readonly VoxelBatches _batches;

    internal VoxelNotificationHandle(VoxelBatches batches, VoxelBatches.NotificationSubscription subscription)
    {
        _batches = batches;
        Subscription = subscription;
    }

    /// <summary>Gets whether the subscription was revoked.</summary>
    public bool IsRevoked => Subscription.Revoked;

    internal VoxelBatches.NotificationSubscription Subscription { get; }

    /// <summary>Revokes the subscription.</summary>
    public void Dispose() => _batches.Revoke(Subscription);
}

/// <summary>A handle for a batch submitted to the voxel tick.</summary>
public sealed class VoxelBatchHandle
{
    internal VoxelBatchHandle(BlockBatch batch) => Batch = batch;

    /// <summary>Gets the nBlocks batch, including the final removals.</summary>
    public BlockBatch Batch { get; }

    /// <summary>Gets whether the batch has been applied or cancelled. A batch that still waits when the world session ends is dropped, and never completes.</summary>
    public bool IsCompleted { get; internal set; }

    internal Action? CompletedCallback { get; set; }

    /// <summary>Gets whether the batch was cancelled.</summary>
    public bool IsCancelled => Batch.IsCancelled;

    /// <summary>
    /// Gets the number of the request sent to the server when the action is
    /// shown ahead of it, on a client connected to a server
    /// (<see cref="IProvisionalBlocks"/>); 0 for an action the context decides.
    /// </summary>
    public uint Request { get; internal init; }
}

/// <summary>
/// One write of block data or of a dense channel, on one cell, for
/// <see cref="IVoxelBatches.WriteMetadata"/>. Build it with
/// <see cref="SetData"/>, <see cref="RemoveData"/> or <see cref="SetChannel"/>.
/// </summary>
public readonly struct CellMetadataWrite
{
    private CellMetadataWrite(BlockCoordinate position, IBlockDataType? dataType, object? value, DenseChannelDefinition? channel, uint channelValue)
    {
        Position = position;
        DataType = dataType;
        Value = value;
        Channel = channel;
        ChannelValue = channelValue;
    }

    /// <summary>Gets the cell, in the coordinates of the grid.</summary>
    public BlockCoordinate Position { get; }

    /// <summary>Gets the block data type written or removed; <see langword="null"/> for a write of a channel.</summary>
    public IBlockDataType? DataType { get; }

    /// <summary>Gets the block data value written; <see langword="null"/> to remove the data of the type.</summary>
    public object? Value { get; }

    /// <summary>Gets the dense channel written; <see langword="null"/> for a write of block data.</summary>
    public DenseChannelDefinition? Channel { get; }

    /// <summary>Gets the value written to the channel.</summary>
    public uint ChannelValue { get; }

    /// <summary>Attaches block data to a cell, or replaces what it holds of that type.</summary>
    /// <param name="position">The cell.</param>
    /// <param name="type">The type of the data.</param>
    /// <param name="value">The value, of <see cref="IBlockDataType.DataType"/>.</param>
    /// <returns>The write.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> or <paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not of the CLR type of <paramref name="type"/>.</exception>
    public static CellMetadataWrite SetData(BlockCoordinate position, IBlockDataType type, object value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(value);
        if (!type.DataType.IsInstanceOfType(value))
        {
            throw new ArgumentException($"The value is not a {type.DataType.Name}, the type of '{type.Name}'.", nameof(value));
        }

        return new CellMetadataWrite(position, type, value, null, 0);
    }

    /// <summary>Removes the block data of one type from a cell.</summary>
    /// <param name="position">The cell.</param>
    /// <param name="type">The type of the data.</param>
    /// <returns>The write.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is <see langword="null"/>.</exception>
    public static CellMetadataWrite RemoveData(BlockCoordinate position, IBlockDataType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new CellMetadataWrite(position, type, null, null, 0);
    }

    /// <summary>Sets the value of a dense channel on a cell.</summary>
    /// <param name="position">The cell.</param>
    /// <param name="channel">The channel; not the natural channel, which only the cause of a batch changes.</param>
    /// <param name="value">The value, which the width of the channel holds.</param>
    /// <returns>The write.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="channel"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="channel"/> is the natural channel.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> does not fit the width of the channel.</exception>
    public static CellMetadataWrite SetChannel(BlockCoordinate position, DenseChannelDefinition channel, uint value)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (ReferenceEquals(channel, Chunk.NaturalChannel))
        {
            throw new ArgumentException("The natural channel changes with the cause of a batch, not by a write.", nameof(channel));
        }

        if (channel.Bits != DenseChannelBits.ThirtyTwo && value >= 1u << (int)channel.Bits)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"The channel '{channel.Name}' holds {(int)channel.Bits} bits.");
        }

        return new CellMetadataWrite(position, null, null, channel, value);
    }
}

/// <summary>A block requested by a placing action.</summary>
public readonly struct BlockPlacement
{
    /// <summary>Initializes a placement.</summary>
    [HotPath]
    public BlockPlacement(BlockCoordinate position, uint state) => (Position, State) = (position, state);

    /// <summary>Gets the origin cell.</summary>
    public BlockCoordinate Position { get; }

    /// <summary>Gets the state to place.</summary>
    public uint State { get; }
}

/// <summary>
/// The voxel batches, block actions, and chunk notifications of one context.
/// </summary>
public interface IVoxelBatches
{
    /// <summary>Submits an action batch for the next World tick.</summary>
    VoxelBatchHandle Submit(BlockBatch batch);

    /// <summary>Submits a technical batch without action hooks.</summary>
    VoxelBatchHandle SubmitTechnical(BlockBatch batch);

    /// <summary>Queues a placing action, expanding multi-blocks atomically.</summary>
    /// <remarks>
    /// On a client connected to a server, for a grid the server decides, the
    /// placement is a request: the blocks show at the next World tick as
    /// provisional changes, <see cref="IBlockHooks.PlacePredicted"/> fires,
    /// and the server decides (<see cref="IProvisionalBlocks"/>).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">A cell of a block is outside the bounds of the grid.</exception>
    /// <exception cref="InvalidOperationException">A cell of a block does not hold air, two blocks share a cell, or too many requests wait for the server.</exception>
    VoxelBatchHandle Place(Grid grid, BlockActor actor, BlockCause cause, IReadOnlyList<BlockPlacement> placements);

    /// <summary>Queues a breaking action, expanding multi-blocks atomically.</summary>
    /// <remarks>
    /// On a client connected to a server, for a grid the server decides, the
    /// breaking is a request, shown ahead as <see cref="Place"/> is, with
    /// <see cref="IBlockHooks.BreakPredicted"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A block of several cells is incomplete, or too many requests wait for the server.</exception>
    VoxelBatchHandle Break(Grid grid, BlockActor actor, BlockCause cause, IReadOnlyList<BlockCoordinate> positions);

    /// <summary>Uses one block and fires the consumable interaction hook.</summary>
    /// <remarks>
    /// On a client connected to a server, for a grid the server decides, the
    /// use is also sent to the server, which fires the hook for real; the
    /// subscribers of the client tell whether the use is consumed, and change
    /// no block.
    /// </remarks>
    bool Interact(Grid grid, BlockActor actor, BlockCoordinate position, ItemBlockFace face);

    /// <summary>
    /// Queues writes of block data and dense channels on cells that keep their
    /// block, as a technical batch: no hooks, and one ordinary notification
    /// per chunk touched (<see cref="VoxelBlockChange.DataChanged"/>, the
    /// block data removed in <see cref="VoxelBlockChange.RemovedData"/>), for
    /// the remesh, the replication and the recalculation of collision and mass.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="actor">Who writes.</param>
    /// <param name="cause">Why; carried by the notifications.</param>
    /// <param name="writes">The writes, applied in order; the last write to a value wins. A write that leaves a value as it was does not notify.</param>
    /// <returns>The handle, completed on the next World tick.</returns>
    /// <remarks>A write to a chunk that is not in memory when the batch applies is dropped; writes are not a way to load a chunk.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">A cell is outside the bounds of the grid.</exception>
    VoxelBatchHandle WriteMetadata(Grid grid, BlockActor actor, BlockCause cause, IReadOnlyList<CellMetadataWrite> writes);

    /// <summary>Tells whether a batch that has not applied yet changes blocks or data of a grid, such as one half of a split or of a merge.</summary>
    /// <param name="grid">The grid.</param>
    /// <returns>Whether one waits. Destroying the grid then would lose its changes.</returns>
    /// <remarks>It goes through every waiting batch. Call it on the loop thread.</remarks>
    bool HasPending(Grid grid);

    /// <summary>Subscribes to chunk notifications.</summary>
    VoxelNotificationHandle Subscribe(ModuleContext module, Action<VoxelBatchNotification> handler, BlockType? type = null, BlockTag? tag = null, IBlockDataType? dataType = null);
}

internal sealed partial class VoxelBatches : IVoxelBatches, ITickSystem, IItemHandler<PlaceableBlock>, IDisposable
{
    private readonly ModuleContext context;
    private readonly VoxelWorlds worlds;
    private IBlockRegistry blocks = null!;
    private IBlockHooks hooks = null!;
    private IMultiBlockRegistry multiBlocks = null!;
    private readonly List<PendingBatch> _pending = [];
    private readonly List<NeighborChange> _neighbors = [];
    private readonly List<NotificationSubscription> _subscriptions = [];
    private readonly Action _runCallback;
    private readonly Action<Grid, BlockActor, BlockCause, BlockPlacement> _placeOneCallback;
    private readonly Func<Grid, uint, ItemBlockFace, Vector3, uint> _orientCallback;
    private readonly Func<Grid, BlockCoordinate, uint, bool> _canPlaceCallback;
    private readonly Func<ulong, Grid?> _resolveGridCallback;
    private ItemHandlerHandle? _placeableHandler;
    private ulong _nextMultiBlock = 1;
    private readonly List<IVoxelChangeObserver> _observers = [];
    private readonly List<PendingBatch> _waiting = [];
    private readonly Action<Grid, Chunk, LoadedChanges> _notifyFillCallback;
    private ChunkLoader? _loader;
    private List<DenseChannelWriter> _writers = [];
    private readonly List<ReplacedChannelCell> _replaced = [];
    private readonly List<(DenseChannelWriter Writer, int Start, int End)> _replacedBy = [];

    public VoxelBatches(ModuleContext context, VoxelWorlds worlds)
    {
        this.context = context;
        this.worlds = worlds;
        _runCallback = ProcessTick;
        _placeOneCallback = PlaceOne;
        _orientCallback = Orient;
        _canPlaceCallback = CanPlace;
        _resolveGridCallback = worlds.ResolveOrNull;
        _notifyFillCallback = NotifyFill;
        Provisional = new ProvisionalLayer(QueueSettle, QueueSettleAll);
    }

    internal void AttachLoading(ChunkLoader loader, params IVoxelChangeObserver[] observers)
    {
        _loader = loader;
        _loader.Provisional = Provisional;
        _observers.AddRange(observers);
    }

    /// <summary>Takes the list of the modules that write a channel in place, which hear of the blocks that change under its values.</summary>
    internal void AttachWriters(List<DenseChannelWriter> writers) => _writers = writers;

    /// <summary>
    /// Moves the channel values of a cell without a block to another grid, for
    /// a split or a merge. A target cell that has a block, or a value of its
    /// own, keeps what it has.
    /// </summary>
    internal void MoveChannels(Grid source, Chunk from, int index, Grid target, BlockCoordinate destination)
    {
        if (!from.HasChannelValue(index) || target.Bounds is { } bounds && !bounds.Contains(destination)) return;
        bool isTaken = target.GetBlock(destination) != 0;
        Chunk to = target.Storage.GetOrCreateChunk(VoxelCoordinates.ToChunk(destination));
        int targetIndex = VoxelCoordinates.ToIndex(destination);
        foreach (DenseChannel channel in from.Channels)
        {
            DenseChannelDefinition definition = channel.Definition;
            uint value = channel.Get(index);
            if (value == definition.DefaultValue) continue;
            if (isTaken || to.GetChannel(definition, targetIndex) != definition.DefaultValue)
            {
                foreach (DenseChannelWriter writer in _writers)
                {
                    if (writer.Channel == definition) writer.Lost?.Invoke(target, to, targetIndex, value);
                }

                continue;
            }

            to.SetChannel(definition, targetIndex, value);
            from.SetChannel(definition, index, definition.DefaultValue);
            foreach (DenseChannelWriter writer in _writers)
            {
                if (writer.Channel != definition) continue;
                writer.Moved?.Invoke(source, from, index);
                writer.Moved?.Invoke(target, to, targetIndex);
            }
        }
    }

    /// <summary>Tells the writers of the values that a block about to arrive with its own replaces.</summary>
    internal void TellOverwritten(Chunk from, int index, Grid target, Chunk to, int targetIndex)
    {
        foreach (DenseChannelWriter writer in _writers)
        {
            if (writer.Lost is null || from.GetChannel(writer.Channel, index) == writer.Channel.DefaultValue) continue;
            uint value = to.GetChannel(writer.Channel, targetIndex);
            if (value != writer.Channel.DefaultValue) writer.Lost(target, to, targetIndex, value);
        }
    }

    /// <summary>Queues the result of a chunk provider, applied in the order of batches as a technical batch of cause generation.</summary>
    internal void SubmitFill(ProductionSlot slot) => _pending.Add(new PendingBatch(null!, true, BatchAction.Fill, null!, slot));

    public void Initialize(IBlockRegistry blocks, IBlockHooks hooks, IMultiBlockRegistry multiBlocks, ITickSchedule schedule, IItemUsage usage)
    {
        this.blocks = blocks;
        this.hooks = hooks;
        this.multiBlocks = multiBlocks;
        schedule.AddSystem(context, "nobara.voxel.batches", TickStages.World, this, new TickSystemOptions { Writes = [worlds.ChunkAccess, worlds.EntityStructure] });
        // Predicted: a client connected to a server shows the placement ahead, and sends it as a request.
        _placeableHandler = usage.AddHandler(context, blocks.Placeable, usage.UseOnBlock, this, predicted: true);
    }

    public void Dispose()
    {
        _placeableHandler?.Dispose();
        _placeableHandler = null;
    }

    internal IBlockRegistry Blocks => blocks;

    internal IMultiBlockRegistry MultiBlocks => multiBlocks;

    [HotPath]
    public UseResult Use(in ItemUse<PlaceableBlock> use)
    {
        Grid? grid = use.Target.Kind == UseTargetKind.Block ? _resolveGridCallback(use.Target.Grid) : null;
        if (grid is null) return UseResult.Pass;
        long x = use.Target.X;
        long y = use.Target.Y;
        long z = use.Target.Z;
        switch (use.Target.Face)
        {
            case ItemBlockFace.Down: y--; break;
            case ItemBlockFace.Up: y++; break;
            case ItemBlockFace.North: z--; break;
            case ItemBlockFace.South: z++; break;
            case ItemBlockFace.West: x--; break;
            case ItemBlockFace.East: x++; break;
        }

        if (!FitsInt(x) || !FitsInt(y) || !FitsInt(z)) return UseResult.Pass;
        BlockCoordinate placement = new((int)x, (int)y, (int)z);
        uint state = _orientCallback(grid, use.Value.State, use.Target.Face, use.Target.Direction);

        // A player can aim at a cell that cannot take the block: the use does nothing instead of throwing.
        if (!_canPlaceCallback(grid, placement, state) || !CanRequest(grid)) return UseResult.Pass;
        _placeOneCallback(grid, BlockActor.OfEntity(use.Actor.Entity), BlockCause.Hand, new BlockPlacement(placement, state));
        return UseResult.Handled;
    }

    /// <summary>Tells whether every cell of the block, in the bounds of the grid, holds air.</summary>
    private bool CanPlace(Grid grid, BlockCoordinate position, uint state)
    {
        if (!multiBlocks.IsMultiBlock(state)) return IsFree(grid, position);
        IReadOnlyList<BlockCell> footprint = multiBlocks.GetFootprint(state);
        for (int part = 0; part < footprint.Count; part++)
        {
            BlockCell offset = footprint[part];
            long x = (long)position.X + offset.X;
            long y = (long)position.Y + offset.Y;
            long z = (long)position.Z + offset.Z;
            if (!FitsInt(x) || !FitsInt(y) || !FitsInt(z)) return false;
            if (!IsFree(grid, new BlockCoordinate((int)x, (int)y, (int)z))) return false;
        }

        return true;
    }

    [HotPath]
    private static bool FitsInt(long value) => value is >= int.MinValue and <= int.MaxValue;

    private bool IsFree(Grid grid, BlockCoordinate position) =>
        (grid.Bounds is not { } bounds || bounds.Contains(position)) && grid.GetBlock(position) == blocks.Air.DefaultState;

    private void PlaceOne(Grid grid, BlockActor actor, BlockCause cause, BlockPlacement placement) => Place(grid, actor, cause, [placement]);

    private uint Orient(Grid grid, uint state, ItemBlockFace face, Vector3 direction)
    {
        BlockType type = blocks.TypeOf(state);
        if (!type.TryGetProperty("orientation", out StateProperty? property)) return state;

        // On a top or bottom face, a horizontal block faces the actor, from the direction of the ray in the grid.
        if (type.Orientations == BlockOrientations.Horizontal && face is ItemBlockFace.Up or ItemBlockFace.Down && TowardActor(Vector3.Transform(direction, Quaternion.Inverse(grid.Transform.Rotation))) is string toward)
        {
            return blocks.With(state, property, property.IndexOf(toward));
        }

        string name = face switch
        {
            ItemBlockFace.Down => "down",
            ItemBlockFace.Up => "up",
            ItemBlockFace.East => "east",
            ItemBlockFace.South => "south",
            ItemBlockFace.West => "west",
            _ => "north",
        };
        for (int value = 0; value < property.Count; value++)
        {
            if (string.Equals(property.Values[value], name, StringComparison.Ordinal)) return blocks.With(state, property, value);
        }

        return state;
    }

    /// <summary>Gets the horizontal direction opposite to a look direction, or <see langword="null"/> for a vertical one.</summary>
    private static string? TowardActor(Vector3 direction)
    {
        float x = -direction.X;
        float z = -direction.Z;
        if (MathF.Abs(x) < 1e-6f && MathF.Abs(z) < 1e-6f) return null;
        if (MathF.Abs(x) >= MathF.Abs(z)) return x > 0 ? "east" : "west";
        return z > 0 ? "south" : "north";
    }

    public VoxelBatchHandle Submit(BlockBatch batch) => Enqueue(batch, technical: false, InferKind(batch));

    public VoxelBatchHandle SubmitTechnical(BlockBatch batch) => Enqueue(batch, technical: true, BatchAction.Technical);

    public VoxelBatchHandle WriteMetadata(Grid grid, BlockActor actor, BlockCause cause, IReadOnlyList<CellMetadataWrite> writes)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(cause);
        ArgumentNullException.ThrowIfNull(writes);
        var copy = new CellMetadataWrite[writes.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = writes[i];
            ValidateCell(grid, copy[i].Position);
        }

        var batch = new BlockBatch(0) { Actor = actor, Cause = cause };
        var handle = new VoxelBatchHandle(batch);
        _pending.Add(new PendingBatch(batch, true, BatchAction.Metadata, handle, null, new MetadataWrites(grid, copy)));
        return handle;
    }

    public VoxelBatchHandle Place(Grid grid, BlockActor actor, BlockCause cause, IReadOnlyList<BlockPlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(cause);
        ArgumentNullException.ThrowIfNull(placements);
        var batch = new BlockBatch(placements.Count) { Actor = actor, Cause = cause };
        var occupied = new HashSet<BlockCoordinate>();
        foreach (BlockPlacement placement in placements)
        {
            BlockType type = blocks.TypeOf(placement.State);
            IReadOnlyList<BlockCell> footprint = multiBlocks.IsMultiBlock(placement.State) ? multiBlocks.GetFootprint(placement.State) : [new BlockCell(0, 0, 0)];
            ulong group = footprint.Count > 1 ? _nextMultiBlock++ : 0;
            for (int part = 0; part < footprint.Count; part++)
            {
                BlockCell offset = footprint[part];
                BlockCoordinate position = new(checked(placement.Position.X + offset.X), checked(placement.Position.Y + offset.Y), checked(placement.Position.Z + offset.Z));
                ValidateCell(grid, position);
                if (!occupied.Add(position) || grid.GetBlock(position) != blocks.Air.DefaultState)
                {
                    throw new InvalidOperationException($"Cannot place '{type.ObjectId}' at {position}: the cell is occupied or repeated.");
                }

                uint state = placement.State;
                if (type.TryGetProperty("part", out StateProperty? partProperty)) state = blocks.With(state, partProperty, part);
                batch.Add(new BlockChange(ToPosition(grid, position), 0, state, group));
            }
        }

        if (Provisional.Routes(grid, out IBlockRequestRouter router))
        {
            return Request(router, batch, BatchAction.ProvisionalPlace, BlockRequest.Place(OpenRequest(router), grid, placements));
        }

        return Enqueue(batch, technical: false, BatchAction.Placing);
    }

    public VoxelBatchHandle Break(Grid grid, BlockActor actor, BlockCause cause, IReadOnlyList<BlockCoordinate> positions)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(cause);
        ArgumentNullException.ThrowIfNull(positions);
        var batch = new BlockBatch(positions.Count) { Actor = actor, Cause = cause };
        var visited = new HashSet<BlockCoordinate>();
        foreach (BlockCoordinate position in positions)
        {
            ValidateCell(grid, position);
            uint state = grid.GetBlock(position);
            if (state == blocks.Air.DefaultState || !visited.Add(position)) continue;
            IReadOnlyList<BlockCell> footprint = multiBlocks.IsMultiBlock(state) ? multiBlocks.GetFootprint(state) : [new BlockCell(0, 0, 0)];
            ulong group = footprint.Count > 1 ? _nextMultiBlock++ : 0;
            BlockCoordinate origin = multiBlocks.IsMultiBlock(state) ? multiBlocks.GetOrigin(state, position) : position;
            for (int part = 0; part < footprint.Count; part++)
            {
                BlockCell offset = footprint[part];
                BlockCoordinate cell = new(checked(origin.X + offset.X), checked(origin.Y + offset.Y), checked(origin.Z + offset.Z));
                ValidateCell(grid, cell);
                uint cellState = grid.GetBlock(cell);
                if (cellState == blocks.Air.DefaultState) throw new InvalidOperationException($"Cannot break incomplete multi-block at {origin}.");
                visited.Add(cell);
                batch.Add(new BlockChange(ToPosition(grid, cell), cellState, blocks.Air.DefaultState, group));
            }
        }

        if (batch.Count > 0 && Provisional.Routes(grid, out IBlockRequestRouter router))
        {
            return Request(router, batch, BatchAction.ProvisionalBreak, BlockRequest.Break(OpenRequest(router), grid, positions));
        }

        return Enqueue(batch, technical: false, BatchAction.Breaking);
    }

    public bool Interact(Grid grid, BlockActor actor, BlockCoordinate position, ItemBlockFace face)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ValidateCell(grid, position);
        uint state = grid.GetBlock(position);
        if (state == blocks.Air.DefaultState) return false;

        // The server fires the hook for real; the subscribers of the client predict whether the use is consumed.
        if (Provisional.Routes(grid, out IBlockRequestRouter router)) router.Send(BlockRequest.Interact(grid, position, face));
        if (!hooks.HasSubscribers(hooks.Interact, state)) return false;
        return hooks.Fire(hooks.Interact, state, new BlockInteraction(actor, ToPosition(grid, position), state, face));
    }

    public VoxelNotificationHandle Subscribe(ModuleContext module, Action<VoxelBatchNotification> handler, BlockType? type = null, BlockTag? tag = null, IBlockDataType? dataType = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        if (type is not null && tag is not null) throw new ArgumentException("A notification subscription chooses a type or a tag, not both.");
        var subscription = new NotificationSubscription(module, handler, type, tag, dataType);
        _subscriptions.Add(subscription);
        return new VoxelNotificationHandle(this, subscription);
    }

    public bool HasPending(Grid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        foreach (PendingBatch pending in _pending)
        {
            if (pending.Metadata is { } metadata)
            {
                if (ReferenceEquals(metadata.Grid, grid)) return true;
                continue;
            }

            // What a provider produced is only for the grids that load through tickets, and has no batch.
            if (pending.Batch is not { IsCancelled: false } batch) continue;
            ReadOnlySpan<BlockChange> changes = batch.Changes;
            for (int i = 0; i < changes.Length; i++)
            {
                if (changes[i].Position.Grid == grid.Identifier && !batch.IsRemoved(i)) return true;
            }
        }

        return false;
    }

    public void Run(in TickTime time)
    {
        _runCallback();
    }

    private void ProcessTick()
    {
        int count = _pending.Count;
        ProcessNeighbors();
        for (int i = 0; i < count; i++)
        {
            PendingBatch pending = _pending[i];

            // A batch that writes in a chunk a provider is producing waits for it, so it applies over the generated blocks.
            if (pending.Action is BatchAction.Placing or BatchAction.Breaking or BatchAction.Technical && WaitsForLoading(pending.Batch)) _waiting.Add(pending);
            else Process(pending);
        }

        if (count > 0) _pending.RemoveRange(0, count);
        if (_waiting.Count > 0)
        {
            _pending.InsertRange(0, _waiting);
            _waiting.Clear();
        }
    }

    private bool WaitsForLoading(BlockBatch batch)
    {
        if (_loader is null || batch.IsCancelled) return false;
        ReadOnlySpan<BlockChange> changes = batch.Changes;
        for (int i = 0; i < changes.Length; i++)
        {
            if (batch.IsRemoved(i) || !worlds.TryGet(changes[i].Position.Grid, out Grid? grid) || grid!.Residency != GridResidency.Tickets) continue;
            ChunkCoordinate chunk = VoxelCoordinates.ToChunk(new BlockCoordinate(changes[i].Position.X, changes[i].Position.Y, changes[i].Position.Z));
            if (!grid.Storage.TryGetChunk(chunk, out _) && _loader.TryGetEntry(grid, chunk, out ChunkEntry? entry) && entry!.State == ChunkLoadState.Loading) return true;
        }

        return false;
    }

    /// <summary>
    /// Forgets what waits for the next World tick, at the end of a session:
    /// the grids it changes go with the session. The settlements that wait go
    /// too, so every provisional change is forgotten, with its request.
    /// </summary>
    internal void DropPending()
    {
        _pending.Clear();
        _neighbors.Clear();
        foreach (uint request in Provisional.PendingNumbers()) Provisional.TakeRequest(request, _settled);
        _settled.Clear();
    }

    internal void Revoke(NotificationSubscription subscription) => subscription.Revoked = true;

    private VoxelBatchHandle Enqueue(BlockBatch batch, bool technical, BatchAction action)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var handle = new VoxelBatchHandle(batch);
        _pending.Add(new PendingBatch(batch, technical, action, handle, null));
        return handle;
    }

    private static BatchAction InferKind(BlockBatch batch) =>
        batch.Changes.Length > 0 && batch.Changes[0].NewState == 0 ? BatchAction.Breaking : BatchAction.Placing;

    private void Process(PendingBatch pending)
    {
        if (pending.Fill is { } fill)
        {
            _loader!.ApplyFill(fill, _notifyFillCallback);
            return;
        }

        switch (pending.Action)
        {
            case BatchAction.ProvisionalPlace or BatchAction.ProvisionalBreak:
                ProcessProvisional(pending);
                return;
            case BatchAction.Settle:
                ProcessSettle(pending.Request);
                return;
            case BatchAction.SettleAll:
                ProcessSettleAll();
                return;
        }

        BlockBatch batch = pending.Batch;
        if (pending.Metadata is { } metadata)
        {
            ApplyMetadata(metadata, batch);
            Complete(pending);
            return;
        }

        if (batch.IsCancelled || batch.RemainingCount == 0)
        {
            Complete(pending);
            return;
        }

        if (pending.Action == BatchAction.Placing && HasSubscribers(hooks.Placing, batch, usesOldState: false) && !hooks.Fire(hooks.Placing, batch))
        {
            Complete(pending);
            return;
        }

        if (pending.Action == BatchAction.Breaking && HasSubscribers(hooks.Breaking, batch, usesOldState: true) && !hooks.Fire(hooks.Breaking, batch))
        {
            Complete(pending);
            return;
        }

        var operations = new Dictionary<(ulong Grid, ChunkCoordinate Chunk), ChunkOperation>();
        ReadOnlySpan<BlockChange> changes = batch.Changes;
        for (int i = 0; i < changes.Length; i++)
        {
            if (batch.IsRemoved(i)) continue;
            BlockChange change = changes[i];
            Grid grid = worlds.Resolve(change.Position.Grid);
            BlockCoordinate position = new(change.Position.X, change.Position.Y, change.Position.Z);
            grid.Storage.Contains(position);
            ChunkCoordinate chunkCoordinate = VoxelCoordinates.ToChunk(position);

            // A cell a client shows ahead of its server keeps what it shows: the state the server sends goes under it.
            if (Absorb(grid, chunkCoordinate, position, change.NewState, batch.PreserveData)) continue;
            Chunk chunk = grid.Storage.GetOrCreateChunk(chunkCoordinate);
            var key = (change.Position.Grid, chunkCoordinate);
            if (!operations.TryGetValue(key, out ChunkOperation? operation))
            {
                operation = new ChunkOperation(grid, chunk);
                operations.Add(key, operation);
            }

            operation.Cells.Add(new PendingCell(i, VoxelCoordinates.ToIndex(position), change));
        }

        if (operations.Count > 0)
        {
            var handles = new JobHandle[operations.Count];
            int handleIndex = 0;
            foreach (ChunkOperation operation in operations.Values)
            {
                var job = new ApplyChunkJob(operation, batch.Cause.Equals(BlockCause.Generation), batch.PreserveData);
                handles[handleIndex++] = context.Jobs.Schedule(job, new JobAccess([], [operation.Chunk.AccessData]));
            }

            context.Jobs.Combine(handles).Complete();
            foreach (ChunkOperation operation in operations.Values)
            {
                CollectReplaced(operation.Chunk, operation.Changes);
                if (!batch.PreserveData)
                {
                    for (int i = 0; i < operation.Changes.Count; i++)
                    {
                        VoxelBlockChange change = operation.Changes[i];
                        RemovedBlockData? removed = operation.Chunk.DetachAndReset(change.LocalIndex);
                        operation.HasRemovedData |= removed is not null;
                        operation.Changes[i] = new VoxelBlockChange(change.LocalIndex, change.OldState, change.NewState, change.DataChanged || removed is not null, removed);
                    }
                }

                RaiseReplaced(operation.Grid, operation.Chunk, batch, wasReset: !batch.PreserveData);
                foreach (IVoxelChangeObserver observer in _observers) observer.OnApplied(operation.Grid, operation.Chunk, operation.Changes);
                Notify(operation, batch, pending.Technical);
                QueueNeighbors(operation);
            }
        }

        if (pending.Action is BatchAction.Placing or BatchAction.Breaking)
        {
            BlockBatchHook after = pending.Action == BatchAction.Breaking ? hooks.Broken : hooks.Placed;
            hooks.Fire(after, batch);
        }

        Complete(pending);
    }

    /// <summary>Notes, before the metadata of the changed cells is reset, the values of the channels whose writer asked for them.</summary>
    private void CollectReplaced(Chunk chunk, List<VoxelBlockChange> changes)
    {
        _replaced.Clear();
        _replacedBy.Clear();
        foreach (DenseChannelWriter writer in _writers)
        {
            if (writer.Replaced is null || !chunk.HasChannel(writer.Channel)) continue;
            int start = _replaced.Count;
            foreach (VoxelBlockChange change in changes)
            {
                uint value = chunk.GetChannel(writer.Channel, change.LocalIndex);
                if (value != writer.Channel.DefaultValue) _replaced.Add(new ReplacedChannelCell(change.LocalIndex, change.OldState, chunk.GetState(change.LocalIndex), value));
            }

            if (_replaced.Count == start) continue;
            Span<ReplacedChannelCell> cells = CollectionsMarshal.AsSpan(_replaced)[start..];
            MemoryExtensions.Sort(cells, static (left, right) => left.LocalIndex.CompareTo(right.LocalIndex));

            // A batch may list a cell twice: the writer hears of it once.
            int kept = 1;
            for (int i = 1; i < cells.Length; i++)
            {
                if (cells[i].LocalIndex != cells[kept - 1].LocalIndex) cells[kept++] = cells[i];
            }

            _replaced.RemoveRange(start + kept, cells.Length - kept);
            _replacedBy.Add((writer, start, start + kept));
        }
    }

    private void RaiseReplaced(Grid grid, Chunk chunk, BlockBatch batch, bool wasReset)
    {
        foreach ((DenseChannelWriter writer, int start, int end) in _replacedBy)
        {
            writer.Replaced?.Invoke(new ReplacedChannelCells(grid, chunk, batch.Cause, batch.Actor, wasReset, CollectionsMarshal.AsSpan(_replaced)[start..end]));
        }

        _replacedBy.Clear();
        _replaced.Clear();
    }

    /// <summary>Applies the writes of a metadata batch on the loop thread, chunk by chunk, and notifies each chunk that changed.</summary>
    private void ApplyMetadata(MetadataWrites metadata, BlockBatch batch)
    {
        Grid grid = metadata.Grid;
        if (grid.IsDestroyed) return;
        var byChunk = new Dictionary<ChunkCoordinate, SortedDictionary<int, List<BlockDataEntry>?>>();
        foreach (CellMetadataWrite write in metadata.Writes)
        {
            ChunkCoordinate coordinate = VoxelCoordinates.ToChunk(write.Position);
            if (!grid.Storage.TryGetChunk(coordinate, out Chunk? chunk) || chunk is null) continue;
            int index = VoxelCoordinates.ToIndex(write.Position);
            bool changed;
            object? previous = null;
            if (write.Channel is { } channel) changed = chunk.SetChannel(channel, index, write.ChannelValue);
            else changed = chunk.ApplyBlockData(write.DataType!, index, write.Value, out previous);
            if (!changed) continue;
            if (!byChunk.TryGetValue(coordinate, out SortedDictionary<int, List<BlockDataEntry>?>? cells))
            {
                cells = [];
                byChunk.Add(coordinate, cells);
            }

            cells.TryGetValue(index, out List<BlockDataEntry>? removed);
            if (write.Value is null && previous is not null) (removed ??= []).Add(new BlockDataEntry(write.DataType!, previous));
            cells[index] = removed;
        }

        foreach ((ChunkCoordinate coordinate, SortedDictionary<int, List<BlockDataEntry>?> cells) in byChunk)
        {
            Chunk chunk = grid.Storage.GetOrCreateChunk(coordinate);
            var changes = new List<VoxelBlockChange>(cells.Count);
            bool hasRemovedData = false;
            foreach ((int index, List<BlockDataEntry>? removed) in cells)
            {
                uint state = chunk.GetState(index);
                hasRemovedData |= removed is not null;
                changes.Add(new VoxelBlockChange(index, state, state, true, removed is null ? null : new RemovedBlockData(removed)));
            }

            CollectReplaced(chunk, changes);
            RaiseReplaced(grid, chunk, batch, wasReset: false);
            foreach (IVoxelChangeObserver observer in _observers) observer.OnApplied(grid, chunk, changes);
            Notify(new VoxelBatchNotification(grid, coordinate, changes, batch.Cause, technical: true, batch.Actor, hasRemovedData));
        }
    }

    private static void Complete(PendingBatch pending)
    {
        pending.Handle.IsCompleted = true;
        pending.Handle.CompletedCallback?.Invoke();
    }

    private void ProcessNeighbors()
    {
        if (_neighbors.Count == 0) return;
        NeighborChange[] current = _neighbors.ToArray();
        _neighbors.Clear();
        var seen = new HashSet<(ulong Grid, BlockCoordinate Position, BlockPosition Neighbor)>();
        foreach (NeighborChange change in current)
        {
            if (!seen.Add((change.Position.Grid, new BlockCoordinate(change.Position.X, change.Position.Y, change.Position.Z), change.Neighbor))) continue;
            if (!worlds.TryGet(change.Position.Grid, out Grid? grid)) continue;
            BlockCoordinate position = new(change.Position.X, change.Position.Y, change.Position.Z);
            uint state = grid!.GetBlock(position);
            if (state != blocks.Air.DefaultState && hooks.HasSubscribers(hooks.NeighborChanged, state))
            {
                hooks.Fire(hooks.NeighborChanged, state, change with { State = state });
            }
        }
    }

    private void Notify(ChunkOperation operation, BlockBatch batch, bool technical)
    {
        if (operation.Changes.Count == 0) return;
        operation.Changes.Sort((left, right) => left.LocalIndex.CompareTo(right.LocalIndex));
        Notify(new VoxelBatchNotification(operation.Grid, operation.Chunk.Coordinate, operation.Changes, batch.Cause, technical, batch.Actor, operation.HasRemovedData));
    }

    private bool HasSubscriptions()
    {
        foreach (NotificationSubscription subscription in _subscriptions)
        {
            if (!subscription.Revoked) return true;
        }

        return false;
    }

    /// <summary>Tells the blocks of a chunk that its grid was created with, as those of a chunk that a provider filled.</summary>
    internal void NotifyFilled(Grid grid, Chunk chunk)
    {
        if (!HasSubscriptions()) return;
        var changes = new List<VoxelBlockChange>();
        for (int i = 0; i < Chunk.Volume; i++)
        {
            uint state = chunk.GetState(i);
            if (state != 0) changes.Add(new VoxelBlockChange(i, 0, state, false, null));
        }

        NotifyGenerated(grid, chunk, changes);
    }

    // A provider result: the cells it changed, already in local-index order, read from buffers that serve another chunk afterward.
    private void NotifyFill(Grid grid, Chunk chunk, LoadedChanges changes)
    {
        try
        {
            NotifyGenerated(grid, chunk, changes);
        }
        finally
        {
            changes.Close();
        }
    }

    private void NotifyGenerated(Grid grid, Chunk chunk, IReadOnlyList<VoxelBlockChange> changes)
    {
        if (changes.Count == 0 || !HasSubscriptions()) return;
        Notify(new VoxelBatchNotification(grid, chunk.Coordinate, changes, BlockCause.Generation, technical: true));
    }

    private void Notify(VoxelBatchNotification notification)
    {
        foreach (NotificationSubscription subscription in _subscriptions)
        {
            if (subscription.Revoked) continue;
            IReadOnlyList<VoxelBlockChange> filtered = Filter(notification.Changes, subscription, out bool? hasRemovedData);
            if (filtered.Count == 0) continue;
            if (ReferenceEquals(filtered, notification.Changes))
            {
                subscription.Handler(notification);
                continue;
            }

            subscription.Handler(new VoxelBatchNotification(notification.Grid, notification.Chunk, filtered, notification.Cause, notification.IsTechnical, notification.Actor, hasRemovedData ?? notification.HasRemovedData));
        }
    }

    // Tells whether the changes kept have removed data, or null when the subscription keeps them all.
    private IReadOnlyList<VoxelBlockChange> Filter(IReadOnlyList<VoxelBlockChange> changes, NotificationSubscription subscription, out bool? hasRemovedData)
    {
        hasRemovedData = null;
        if (subscription.Type is null && subscription.Tag is null && subscription.DataType is null) return changes;
        if (changes is LoadedChanges loaded)
        {
            // A chunk that loads removes no data, and its palette tells at once that it has no block of the type or tag.
            if (subscription.Type is null && subscription.Tag is null) return changes;
            if (!MayMatch(loaded, subscription)) return [];
        }

        var filtered = new List<VoxelBlockChange>();
        hasRemovedData = false;
        foreach (VoxelBlockChange change in changes)
        {
            uint state = change.NewState == blocks.Air.DefaultState ? change.OldState : change.NewState;
            if (!Matches(state, subscription)) continue;
            RemovedBlockData? data = subscription.DataType is null || change.RemovedData is null ? change.RemovedData : Only(change.RemovedData, subscription.DataType);
            hasRemovedData |= data is not null;
            filtered.Add(new VoxelBlockChange(change.LocalIndex, change.OldState, change.NewState, change.DataChanged, data));
        }

        return filtered;
    }

    private bool Matches(uint state, NotificationSubscription subscription) =>
        (subscription.Type is null || ReferenceEquals(blocks.TypeOf(state), subscription.Type))
        && (subscription.Tag is null || blocks.HasTag(state, subscription.Tag));

    // Whether a chunk that took the content of a provider may have a change that a subscription asked for.
    private bool MayMatch(LoadedChanges changes, NotificationSubscription subscription)
    {
        ReadOnlySpan<uint> states = changes.NewStates;
        if (states.IsEmpty) return true;
        foreach (uint state in states)
        {
            if (state != blocks.Air.DefaultState && Matches(state, subscription)) return true;
        }

        return false;
    }

    private static RemovedBlockData? Only(RemovedBlockData data, IBlockDataType type)
    {
        BlockDataEntry[] values = data.Values.Where(value => ReferenceEquals(value.Type, type)).ToArray();
        return values.Length == 0 ? null : new RemovedBlockData(values);
    }

    private void QueueNeighbors(ChunkOperation operation)
    {
        foreach (VoxelBlockChange change in operation.Changes)
        {
            BlockCoordinate cell = FromLocal(operation.Chunk.Coordinate, change.LocalIndex);
            QueueNeighbor(operation, cell, -1, 0, 0, change);
            QueueNeighbor(operation, cell, 1, 0, 0, change);
            QueueNeighbor(operation, cell, 0, -1, 0, change);
            QueueNeighbor(operation, cell, 0, 1, 0, change);
            QueueNeighbor(operation, cell, 0, 0, -1, change);
            QueueNeighbor(operation, cell, 0, 0, 1, change);
        }
    }

    private void QueueNeighbor(ChunkOperation operation, BlockCoordinate cell, int x, int y, int z, VoxelBlockChange change)
    {
        BlockCoordinate position;
        try
        {
            position = new BlockCoordinate(checked(cell.X + x), checked(cell.Y + y), checked(cell.Z + z));
            operation.Grid.Storage.Contains(position);
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or OverflowException)
        {
            return;
        }

        _neighbors.Add(new NeighborChange(new BlockPosition(operation.Grid.Identifier, position.X, position.Y, position.Z), 0, new BlockPosition(operation.Grid.Identifier, cell.X, cell.Y, cell.Z), change.OldState, change.NewState));
    }

    private bool HasSubscribers(BlockBatchHook hook, BlockBatch batch, bool usesOldState)
    {
        ReadOnlySpan<BlockChange> changes = batch.Changes;
        for (int i = 0; i < changes.Length; i++)
        {
            if (!batch.IsRemoved(i) && hooks.HasSubscribers(hook, usesOldState ? changes[i].OldState : changes[i].NewState)) return true;
        }

        return false;
    }

    private static BlockPosition ToPosition(Grid grid, BlockCoordinate position) => new(grid.Identifier, position.X, position.Y, position.Z);

    private static BlockCoordinate FromLocal(ChunkCoordinate chunk, int index)
    {
        int x = index & 31;
        int z = (index >> 5) & 31;
        int y = index >> 10;
        return VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(x, y, z));
    }

    private static void ValidateCell(Grid grid, BlockCoordinate position) => grid.Storage.Contains(position);

    private enum BatchAction
    {
        Placing,
        Breaking,
        Technical,
        Fill,
        Metadata,
        ProvisionalPlace,
        ProvisionalBreak,
        Settle,
        SettleAll,
    }

    private readonly record struct PendingBatch(BlockBatch Batch, bool Technical, BatchAction Action, VoxelBatchHandle Handle, ProductionSlot? Fill, MetadataWrites? Metadata = null, uint Request = 0);

    private sealed record MetadataWrites(Grid Grid, CellMetadataWrite[] Writes);

    private readonly record struct PendingCell(int BatchIndex, int LocalIndex, BlockChange Change);

    private sealed class ChunkOperation
    {
        public ChunkOperation(Grid grid, Chunk chunk)
        {
            Grid = grid;
            Chunk = chunk;
            Apply = ApplyStates;
        }

        public Grid Grid { get; }
        public Chunk Chunk { get; }
        public List<PendingCell> Cells { get; } = [];
        public List<VoxelBlockChange> Changes { get; } = [];
        public bool HasRemovedData { get; set; }
        public Action<bool?> Apply { get; }

        private void ApplyStates(bool? natural)
        {
            foreach (PendingCell cell in Cells)
            {
                BlockApplyResult result = Chunk.ApplyState(cell.LocalIndex, cell.Change.NewState, natural);
                Changes.Add(new VoxelBlockChange(cell.LocalIndex, result.OldState, result.NewState, result.DataChanged, null));
            }
        }
    }

    private struct ApplyChunkJob : IJob
    {
        private readonly ChunkOperation _operation;
        private readonly bool _natural;
        private readonly bool _preserveNatural;

        [HotPath]
        public ApplyChunkJob(ChunkOperation operation, bool natural, bool preserveNatural)
        {
            _operation = operation;
            _natural = natural;
            _preserveNatural = preserveNatural;
        }

        [HotPath]
        public void Execute()
        {
            _operation.Apply(_preserveNatural ? null : _natural);
        }
    }

    internal sealed class NotificationSubscription(ModuleContext module, Action<VoxelBatchNotification> handler, BlockType? type, BlockTag? tag, IBlockDataType? dataType)
    {
        public ModuleContext Module { get; } = module;
        public Action<VoxelBatchNotification> Handler { get; } = handler;
        public BlockType? Type { get; } = type;
        public BlockTag? Tag { get; } = tag;
        public IBlockDataType? DataType { get; } = dataType;
        public bool Revoked { get; set; }
    }
}
