// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Core.Resources;
using Nobara.Formats;
using Nobara.Storage.Records;
using Nobara.Voxel;

namespace Nobara.Storage;

/// <summary>
/// The only place where the module uses nBlocks and nVoxel, its optional
/// dependencies: the inventory of a block is block data of its cell, at the
/// origin of a multi-block, which nVoxel saves with the chunk and never sends
/// to the clients.
/// </summary>
[UsesOptionalDependency(BlocksModuleId)]
[UsesOptionalDependency(VoxelModuleId)]
internal sealed class BlockInventories : IInventoryOwnerKind
{
    public const string BlocksModuleId = "nobara.blocks";

    public const string VoxelModuleId = "nobara.voxel";

    /// <summary>The name of the block data.</summary>
    public const string DataName = "nobara.storage.inventory";

    private readonly InventoryOwners _owners;
    private readonly IBlockRegistry _blocks;
    private readonly IMultiBlockRegistry _multiBlocks;
    private readonly IVoxelWorlds _worlds;
    private readonly BlockDataType<Holder> _type;

    // The inventories in use, by chunk: those to close when it leaves memory.
    private readonly Dictionary<(ulong Grid, ChunkCoordinate Chunk), List<Holder>> _used = [];
    private string?[] _names = [];

    private BlockInventories(ModuleContext context, InventoryOwners owners)
    {
        _owners = owners;
        _blocks = context.Resolve<IBlockRegistry>();
        _multiBlocks = context.Resolve<IMultiBlockRegistry>();
        _worlds = context.Resolve<IVoxelWorlds>();
        _type = new BlockDataType<Holder>(
            DataName,
            (holder, destination) => holder.ToRecord(owners.Inventories.Stacks).WriteTo(destination),
            static source => new Holder(InventoryRecord.Parser.ParseFrom(source)));
        context.Resolve<IChunkSerialization>().Declare(context, _type);
        context.Resolve<IVoxelBatches>().Subscribe(context, OnBatch);
        context.Resolve<IChunkLoading>().SubscribeResidency(context, OnResidencyChanged);
    }

    /// <summary>Lets blocks have inventories. Call it during initialization, only when both modules are active.</summary>
    /// <returns>What reads the layouts of the blocks, to call once the layouts are loaded.</returns>
    public static Action<ModuleContext, FreeProperty> Add(ModuleContext context, InventoryOwners owners)
    {
        var blocks = new BlockInventories(context, owners);
        owners.Add(InventoryOwnerKind.Block, blocks);
        return blocks.Start;
    }

    public InventoryLayout? LayoutOf(in InventoryOwner owner) =>
        Locate(owner, out _, out _, out uint state) && _names[state] is { } name && _owners.Inventories.TryGetLayout(name, out InventoryLayout? layout) ? layout : null;

    public InventoryHolder? Find(in InventoryOwner owner)
    {
        if (!Locate(owner, out Chunk? chunk, out BlockCoordinate origin, out _)
            || !chunk.TryGetBlockDataValue(_type, VoxelCoordinates.ToIndex(origin), out object? value))
        {
            return null;
        }

        var holder = (Holder)value;
        holder.Place(owner.Grid, origin, chunk);
        return holder;
    }

    public InventoryHolder Attach(in InventoryOwner owner)
    {
        if (!Locate(owner, out Chunk? chunk, out BlockCoordinate origin, out _))
        {
            throw new InvalidOperationException($"There is no {owner} in memory.");
        }

        var holder = new Holder(null);
        holder.Place(owner.Grid, origin, chunk);
        chunk.AttachBlockData(_type, VoxelCoordinates.ToIndex(origin), holder);
        return holder;
    }

    public void OnOpened(InventoryHolder holder)
    {
        var opened = (Holder)holder;
        if (!_used.TryGetValue(opened.Key, out List<Holder>? holders))
        {
            _used[opened.Key] = holders = [];
        }

        holders.Add(opened);
    }

    public void Clear() => _used.Clear();

    private void Start(ModuleContext context, FreeProperty property)
    {
        GenericElement?[] values = _blocks.ResolveProperty(context, property);
        var names = new string?[values.Length];
        var problems = new List<BlockProblem>();
        for (uint state = 0; state < (uint)values.Length; state++)
        {
            if (values[state] is not { } element)
            {
                continue;
            }

            string name = names[state] = element.Value?.Text ?? string.Empty;
            BlockType type = _blocks.TypeOf(state);
            if (!_owners.Inventories.TryGetLayout(name, out _) && !problems.Exists(p => p.ObjectId == type.ObjectId))
            {
                problems.Add(new BlockProblem(type.ObjectId, $"<{property.Name}> names '{name}', which is no inventory layout of this distribution.", element.Source));
            }
        }

        if (problems.Count > 0)
        {
            throw new BlockLoadException(problems);
        }

        _names = names;
    }

    // The chunk, the cell that holds the data, and the state of a block in memory.
    private bool Locate(in InventoryOwner owner, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Chunk? chunk, out BlockCoordinate origin, out uint state)
    {
        chunk = null;
        origin = new BlockCoordinate(owner.X, owner.Y, owner.Z);
        state = 0;
        if (!_worlds.TryGet(owner.Grid, out Grid? grid) || grid.IsDestroyed || !grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(origin), out Chunk? found) || found is null)
        {
            return false;
        }

        state = found.GetState(VoxelCoordinates.ToIndex(origin));
        if (state == _blocks.Air.DefaultState)
        {
            return false;
        }

        if (_multiBlocks.IsMultiBlock(state) && !_multiBlocks.IsOrigin(state))
        {
            origin = _multiBlocks.GetOrigin(state, origin);
            if (!grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(origin), out found) || found is null)
            {
                return false;
            }

            state = found.GetState(VoxelCoordinates.ToIndex(origin));
        }

        chunk = found;
        return true;
    }

    private void OnBatch(VoxelBatchNotification notification)
    {
        // A split and a merge move blocks from a grid to another one, which has the same data and is told first.
        bool moves = notification.Cause.Equals(BlockCause.Split) || notification.Cause.Equals(BlockCause.Merge);

        // Most notifications are chunks that load: they remove no inventory, and going through their blocks costs a part of the tick.
        if (!moves && !notification.HasRemovedData)
        {
            return;
        }

        foreach (VoxelBlockChange change in notification.Changes)
        {
            if (change.RemovedData is { } removed)
            {
                foreach (BlockDataEntry entry in removed.Values)
                {
                    if (ReferenceEquals(entry.Type, _type))
                    {
                        OnRemoved((Holder)entry.Value, notification.Grid, CellOf(notification.Chunk, change.LocalIndex), moves);
                    }
                }
            }
            else if (moves && change.NewState != _blocks.Air.DefaultState
                && notification.Grid.Storage.TryGetChunk(notification.Chunk, out Chunk? chunk) && chunk is not null
                && chunk.TryGetBlockDataValue(_type, change.LocalIndex, out object? value) && value is Holder { Inventory: not null } holder)
            {
                Forget(holder);
                holder.Place(notification.Grid.Identifier, CellOf(notification.Chunk, change.LocalIndex), chunk);
                OnOpened(holder);
            }
        }
    }

    private void OnRemoved(Holder holder, Grid grid, BlockCoordinate cell, bool moved)
    {
        if (moved)
        {
            return;
        }

        if (holder.Inventory is not null)
        {
            Forget(holder);
        }

        _owners.OnDestroyed(holder, InventoryOwner.OfBlock(grid.Identifier, cell.X, cell.Y, cell.Z), PlaceOf(grid, cell));
    }

    private void OnResidencyChanged(ChunkResidencyChange change)
    {
        if (change.Kind == ChunkResidencyKind.Unloading && _used.Remove((change.Grid.Identifier, change.Chunk), out List<Holder>? holders))
        {
            foreach (Holder holder in holders)
            {
                _owners.OnUnloaded(holder);
            }
        }
    }

    private void Forget(Holder holder)
    {
        if (_used.TryGetValue(holder.Key, out List<Holder>? holders) && holders.Remove(holder) && holders.Count == 0)
        {
            _used.Remove(holder.Key);
        }
    }

    private static BlockCoordinate CellOf(ChunkCoordinate chunk, int localIndex) =>
        VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(localIndex & 31, localIndex >> 10, (localIndex >> 5) & 31));

    // Without a transform, by whole chunks: a float would lose the block far from the origin.
    private static InventoryPlace PlaceOf(Grid grid, BlockCoordinate cell) => new(
        grid.Dimension,
        grid.Transform == WorldTransform.Identity
            ? VoxelCoordinates.ToWorldPosition(cell).Offset(new Vector3(0.5f))
            : VoxelCoordinates.ToWorldPosition(cell, grid.Transform));

    /// <summary>The inventory of a block. The place is known once something looks for it.</summary>
    private sealed class Holder(InventoryRecord? record) : InventoryHolder(record)
    {
        private ulong _grid;
        private BlockCoordinate _cell;
        private Chunk? _chunk;

        public (ulong Grid, ChunkCoordinate Chunk) Key => (_grid, VoxelCoordinates.ToChunk(_cell));

        public override InventoryOwner Owner => InventoryOwner.OfBlock(_grid, _cell.X, _cell.Y, _cell.Z);

        public void Place(ulong grid, BlockCoordinate cell, Chunk chunk) => (_grid, _cell, _chunk) = (grid, cell, chunk);

        public override void MarkChanged() => _chunk?.MarkBlockDataChanged();
    }
}
