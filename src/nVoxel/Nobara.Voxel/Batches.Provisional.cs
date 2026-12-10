// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>
/// The provisional changes of a client connected to a server: the actions it
/// shows ahead of the server, and their settlement.
/// </summary>
/// <remarks>
/// They are applied on the loop thread, in the order of the batches: a few
/// cells, which a job per chunk would not speed up. They fire neither the
/// action hooks of the server nor <c>NeighborChanged</c>: the effects of an
/// action come from the server with its changes.
/// </remarks>
internal sealed partial class VoxelBatches
{
    /// <summary>The cause of the notifications of the cells a settlement writes back.</summary>
    private static readonly BlockCause SettleCause = new("voxel.settle");

    private readonly List<(ulong Grid, BlockCoordinate Position, uint Authoritative)> _settled = [];

    /// <summary>Gets the provisional changes of the context.</summary>
    internal ProvisionalLayer Provisional { get; }

    /// <summary>Tells whether an action on a grid can be made: always, unless it would be a request that the router cannot send now.</summary>
    [HotPath]
    private bool CanRequest(Grid grid) => !Provisional.Routes(grid, out IBlockRequestRouter router) || router.CanSend;

    private uint OpenRequest(IBlockRequestRouter router)
    {
        if (!router.CanSend)
        {
            throw new InvalidOperationException("Too many block requests wait for the server: the action is refused until it answers.");
        }

        return Provisional.Open();
    }

    /// <summary>Sends a request, and queues the change it shows ahead of the server.</summary>
    private VoxelBatchHandle Request(IBlockRequestRouter router, BlockBatch batch, BatchAction action, in BlockRequest request)
    {
        try
        {
            router.Send(request);
        }
        catch
        {
            // The number was opened for nothing: settling it forgets it.
            QueueSettle(request.Number);
            throw;
        }

        var handle = new VoxelBatchHandle(batch) { Request = request.Number };
        _pending.Add(new PendingBatch(batch, false, action, handle, null, null, request.Number));
        return handle;
    }

    private void QueueSettle(uint request) => _pending.Add(new PendingBatch(null!, true, BatchAction.Settle, null!, null, null, request));

    private void QueueSettleAll() => _pending.Add(new PendingBatch(null!, true, BatchAction.SettleAll, null!, null));

    /// <summary>Writes the cells of a request in their chunks, keeping under each the state the server gave it.</summary>
    private void ProcessProvisional(PendingBatch pending)
    {
        BlockBatch batch = pending.Batch;
        var operations = new Dictionary<(Grid Grid, ChunkCoordinate Chunk), (Chunk Chunk, List<VoxelBlockChange> Changes)>();
        bool skipped = false;
        ReadOnlySpan<BlockChange> changes = batch.Changes;
        for (int i = 0; i < changes.Length; i++)
        {
            BlockChange change = changes[i];
            BlockCoordinate position = new(change.Position.X, change.Position.Y, change.Position.Z);
            ChunkCoordinate coordinate = VoxelCoordinates.ToChunk(position);

            // A chunk of the terrain the client does not hold shows nothing: the server sends it with its blocks. A
            // grid kept in memory has no chunk where it is empty: the cell starts one, as the server does.
            if (!worlds.TryResolve(change.Position.Grid, out Grid? grid) || grid!.IsDestroyed || !TryGetShownChunk(grid, coordinate, out Chunk? chunk))
            {
                skipped = true;
                continue;
            }

            int index = VoxelCoordinates.ToIndex(position);
            uint shown = chunk.GetState(index);
            Provisional.Record(grid, coordinate, position, pending.Request, shown);
            if (shown == change.NewState)
            {
                continue;
            }

            // The data of the cell stays: it belongs to the state of the server, which a refusal shows again.
            chunk.ApplyState(index, change.NewState, natural: null);
            if (!operations.TryGetValue((grid, coordinate), out (Chunk Chunk, List<VoxelBlockChange> Changes) operation))
            {
                operation = (chunk, []);
                operations.Add((grid, coordinate), operation);
            }

            operation.Changes.Add(new VoxelBlockChange(index, shown, change.NewState, false, null));
        }

        foreach (((Grid grid, ChunkCoordinate _), (Chunk chunk, List<VoxelBlockChange> list)) in operations)
        {
            list.Sort((left, right) => left.LocalIndex.CompareTo(right.LocalIndex));
            foreach (IVoxelChangeObserver observer in _observers) observer.OnApplied(grid, chunk, list);
            Notify(new VoxelBatchNotification(grid, chunk.Coordinate, list, batch.Cause, technical: false, batch.Actor));
        }

        BlockBatchHook hook = pending.Action == BatchAction.ProvisionalBreak ? hooks.BreakPredicted : hooks.PlacePredicted;
        BlockBatch shownBatch = skipped ? Shown(batch) : batch;
        if (shownBatch.Count > 0 && HasSubscribers(hook, shownBatch, usesOldState: hook.UsesOldState))
        {
            hooks.Fire(hook, shownBatch);
        }

        Complete(pending);
    }

    private static bool TryGetShownChunk(Grid grid, ChunkCoordinate coordinate, out Chunk chunk)
    {
        if (grid.Storage.TryGetChunk(coordinate, out Chunk? held) && held is not null)
        {
            chunk = held;
            return true;
        }

        if (grid.Residency == GridResidency.Kept)
        {
            chunk = grid.Storage.GetOrCreateChunk(coordinate);
            return true;
        }

        chunk = null!;
        return false;
    }

    /// <summary>Copies the cells of a batch whose chunk the client holds, for the hooks: they see what shows.</summary>
    private BlockBatch Shown(BlockBatch batch)
    {
        var shown = new BlockBatch(batch.Count) { Actor = batch.Actor, Cause = batch.Cause };
        foreach (BlockChange change in batch.Changes)
        {
            BlockCoordinate position = new(change.Position.X, change.Position.Y, change.Position.Z);
            if (worlds.TryResolve(change.Position.Grid, out Grid? grid) && Provisional.IsProvisional(grid!, position))
            {
                shown.Add(change);
            }
        }

        return shown;
    }

    /// <summary>
    /// Takes a state the server gives a cell: a provisional cell keeps what it
    /// shows, and the state goes under it. When that state changes, the data
    /// of the cell, which belongs to it, is reset as the write would have done.
    /// </summary>
    /// <returns><see langword="true"/> when the cell is provisional, and must not be written.</returns>
    private bool Absorb(Grid grid, ChunkCoordinate coordinate, BlockCoordinate position, uint state, bool preserveData)
    {
        if (!Provisional.TryAbsorb(grid.Identifier, position, state, out bool changed))
        {
            return false;
        }

        if (changed && !preserveData && grid.Storage.TryGetChunk(coordinate, out Chunk? chunk) && chunk is not null)
        {
            chunk.DetachAndReset(VoxelCoordinates.ToIndex(position));
        }

        return true;
    }

    private void ProcessSettle(uint request)
    {
        _settled.Clear();
        if (Provisional.TakeRequest(request, _settled))
        {
            ApplySettled();
        }
    }

    private void ProcessSettleAll()
    {
        _settled.Clear();
        foreach (uint request in Provisional.PendingNumbers())
        {
            Provisional.TakeRequest(request, _settled);
        }

        ApplySettled();
    }

    /// <summary>Gives each settled cell back the state the server gave it, and notifies the chunks where it differs from what showed.</summary>
    private void ApplySettled()
    {
        if (_settled.Count == 0)
        {
            return;
        }

        int kept = 0;
        int reverted = 0;
        var operations = new Dictionary<(Grid Grid, ChunkCoordinate Chunk), (Chunk Chunk, List<VoxelBlockChange> Changes)>();
        foreach ((ulong gridId, BlockCoordinate position, uint authoritative) in _settled)
        {
            ChunkCoordinate coordinate = VoxelCoordinates.ToChunk(position);
            if (!worlds.TryResolve(gridId, out Grid? grid) || grid!.IsDestroyed || !grid.Storage.TryGetChunk(coordinate, out Chunk? chunk) || chunk is null)
            {
                continue;
            }

            int index = VoxelCoordinates.ToIndex(position);
            uint shown = chunk.GetState(index);
            if (shown == authoritative)
            {
                kept++;
                continue;
            }

            reverted++;
            chunk.ApplyState(index, authoritative, natural: null);
            if (!operations.TryGetValue((grid, coordinate), out (Chunk Chunk, List<VoxelBlockChange> Changes) operation))
            {
                operation = (chunk, []);
                operations.Add((grid, coordinate), operation);
            }

            operation.Changes.Add(new VoxelBlockChange(index, shown, authoritative, false, null));
        }

        _settled.Clear();
        Provisional.CountSettled(kept, reverted);
        foreach (((Grid grid, ChunkCoordinate _), (Chunk chunk, List<VoxelBlockChange> list)) in operations)
        {
            list.Sort((left, right) => left.LocalIndex.CompareTo(right.LocalIndex));
            foreach (IVoxelChangeObserver observer in _observers) observer.OnApplied(grid, chunk, list);
            Notify(new VoxelBatchNotification(grid, chunk.Coordinate, list, SettleCause, technical: true));
        }
    }
}
