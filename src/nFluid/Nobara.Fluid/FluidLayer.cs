// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>The fluid layer of a context: a dense channel of nVoxel, which nFluid writes in place.</summary>
internal sealed class FluidLayer : IFluidLayer, ITickSystem
{
    /// <summary>The name of the channel, in saves and on the network.</summary>
    public const string ChannelName = "nobara.fluid.cells";

    /// <summary>The name of the system that tells the changes.</summary>
    public const string SystemName = "nobara.fluid.changes";

    /// <summary>The name of the system of nNetwork.Voxel that sends the chunks.</summary>
    private const string StreamSystemName = "nobara.network.voxel.stream";

    /// <summary>The name of the system of nLighting that spreads the light.</summary>
    private const string LightSystemName = "nobara.lighting.propagation";

    private readonly FluidRegistry _fluids;
    private readonly CapacityTable _capacities;
    private readonly DenseChannelDefinition _channel;
    private readonly bool _isServer;
    private readonly List<Subscription> _subscriptions = [];
    private readonly Stack<ChunkChanges> _pool = [];
    private Dictionary<Chunk, ChunkChanges> _changes = new(ReferenceEqualityComparer.Instance);
    private Dictionary<Chunk, ChunkChanges> _told = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(Chunk Chunk, int Index)> _consumed = [];
    private long _consumedVolume;
    private DenseChannelWriter _writer = null!;

    public FluidLayer(FluidRegistry fluids, CapacityTable capacities, bool isServer)
    {
        _fluids = fluids;
        _capacities = capacities;
        _isServer = isServer;
        _channel = new DenseChannelDefinition(ChannelName, DenseChannelBits.Sixteen) { IsReplicated = true, Identities = fluids };
    }

    /// <summary>Gets or sets what hears each cell that changes, except those that the simulation writes.</summary>
    internal Action<Grid, Chunk, int>? Written { [HotPath] get; set; }

    /// <summary>Gets or sets what takes a volume that left its cell, to put it elsewhere; <see langword="false"/> when it does not take it, and the volume is told as lost.</summary>
    internal Func<Grid, Chunk, DisplacedFluid, bool>? Displacing { get; set; }

    /// <summary>Gets the writer of the channel, for the work that nFluid does in jobs.</summary>
    internal DenseChannelWriter Writer { [HotPath] get => _writer; }

    public DenseChannelDefinition Channel => _channel;

    public void Initialize(ModuleContext context)
    {
        IChunkSerialization serialization = context.Resolve<IChunkSerialization>();
        serialization.Declare(context, _channel);
        _writer = serialization.ClaimWriter(context, _channel);
        context.Resolve<ITickSchedule>().AddSystem(context, SystemName, TickStages.Late, this, new TickSystemOptions
        {
            // What the clients receive, and the light, follow the changes of the tick.
            Before = [StreamSystemName, LightSystemName],
            Writes = [context.Resolve<IVoxelWorlds>().ChunkAccess],
        });
        context.Resolve<IWorldSessions>().SubscribeEnded(context, _ => Clear(_changes));
        if (!_isServer)
        {
            _writer.Replaced = OnReceived;
            return;
        }

        _writer.Replaced = OnReplaced;
        _writer.Moved = (grid, chunk, index) => Mark(grid, chunk, index).HasEmptied |= Get(chunk, index).IsEmpty;
        _writer.Lost = OnLost;
    }

    [HotPath]
    public FluidCell Get(Grid grid, BlockCoordinate position)
    {
        ArgumentNullException.ThrowIfNull(grid);
        return grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(position), out Chunk? chunk) ? Get(chunk!, VoxelCoordinates.ToIndex(position)) : FluidCell.Empty;
    }

    [HotPath]
    public void Get(Grid grid, ReadOnlySpan<BlockCoordinate> positions, Span<FluidCell> cells)
    {
        if (positions.Length != cells.Length) throw new ArgumentException("Each cell read has one result.", nameof(cells));
        for (int i = 0; i < positions.Length; i++) cells[i] = Get(grid, positions[i]);
    }

    [HotPath]
    public FluidCell Get(Chunk chunk, int localIndex)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return FluidCell.FromRaw(chunk.GetChannel(_channel, localIndex));
    }

    [HotPath]
    public bool Copy(Chunk chunk, Span<FluidCell> cells)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (cells.Length != Chunk.Volume) throw new ArgumentException("A chunk is copied to one cell per block.", nameof(cells));

        // A cell is its value in the channel, 16 bits.
        Span<ushort> values = MemoryMarshal.Cast<FluidCell, ushort>(cells);
        if (!chunk.CopyChannel(_channel, values)) return false;
        for (int i = 0; i < values.Length; i++) cells[i] = FluidCell.FromRaw(values[i]);
        return true;
    }

    [HotPath]
    public FluidCapacity GetCapacity(Grid grid, BlockCoordinate position)
    {
        ArgumentNullException.ThrowIfNull(grid);
        return grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(position), out Chunk? chunk) ? _capacities.Get(chunk!, VoxelCoordinates.ToIndex(position)) : default;
    }

    [HotPath]
    public FluidCapacity GetCapacity(Chunk chunk, int localIndex)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return _capacities.Get(chunk, localIndex);
    }

    [HotPath]
    public FluidCapacity GetCapacity(uint blockState) => _capacities.Get(blockState);

    [HotPath]
    public void SetContent(ChunkContent content, ReadOnlySpan<FluidCell> cells)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (cells.Length != Chunk.Volume) throw new ArgumentException("A chunk has one cell per block.", nameof(cells));
        ReadOnlySpan<uint> states = content.States;
        for (int index = cells.IndexOfAnyExcept(FluidCell.Empty); (uint)index < (uint)cells.Length; index++)
        {
            FluidCell cell = cells[index];
            if (cell.IsEmpty) continue;
            cell = cell.WithAmount(Math.Min(cell.Amount, _capacities.Get(states[index]).Amount));
            if (!cell.IsEmpty) content.SetChannel(_channel, index, cell.Raw);
        }
    }

    [HotPath]
    public bool Set(Grid grid, BlockCoordinate position, FluidCell cell)
    {
        if (!TryLocate(grid, position, create: !cell.IsEmpty, out Chunk? chunk, out int index) || cell.Amount > _capacities.Get(chunk!, index).Amount) return false;
        Write(grid, chunk!, index, cell);
        return true;
    }

    [HotPath]
    public int Set(Grid grid, ReadOnlySpan<FluidWrite> writes)
    {
        int accepted = 0;
        foreach (FluidWrite write in writes)
        {
            if (Set(grid, write.Position, write.Cell)) accepted++;
        }

        return accepted;
    }

    [HotPath]
    public int Fill(Grid grid, BlockCoordinate position, Fluid fluid, int amount)
    {
        ArgumentNullException.ThrowIfNull(fluid);
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (!TryLocate(grid, position, create: amount > 0, out Chunk? chunk, out int index)) return 0;
        FluidCell cell = Get(chunk!, index);
        if (!cell.IsEmpty && !cell.Holds(fluid)) return 0;
        int added = Math.Min(amount, _capacities.Get(chunk!, index).Amount - cell.Amount);
        if (added <= 0) return 0;
        Write(grid, chunk!, index, cell.IsEmpty ? new FluidCell(fluid, added) : cell.WithAmount(cell.Amount + added));
        return added;
    }

    [HotPath]
    public long Fill(Grid grid, ReadOnlySpan<BlockCoordinate> positions, Fluid fluid, long volume)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(volume);
        long left = volume;
        for (int i = 0; i < positions.Length && left > 0; i++) left -= Fill(grid, positions[i], fluid, (int)Math.Min(left, FluidCell.Full));
        return volume - left;
    }

    [HotPath]
    public int Drain(Grid grid, BlockCoordinate position, int amount, out Fluid? fluid)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        fluid = null;
        if (!TryLocate(grid, position, create: false, out Chunk? chunk, out int index)) return 0;
        FluidCell cell = Get(chunk!, index);
        int taken = Math.Min(amount, cell.Amount);
        if (taken == 0) return 0;
        fluid = _fluids.Get(cell);
        if (!cell.IsReservoir) Write(grid, chunk!, index, cell.WithoutSource().WithAmount(cell.Amount - taken));
        return taken;
    }

    [HotPath]
    public long Drain(Grid grid, ReadOnlySpan<BlockCoordinate> positions, Fluid fluid, long volume)
    {
        ArgumentNullException.ThrowIfNull(fluid);
        ArgumentOutOfRangeException.ThrowIfNegative(volume);
        RequireServer();
        long left = volume;
        for (int i = 0; i < positions.Length && left > 0; i++)
        {
            if (Get(grid, positions[i]).Holds(fluid)) left -= Drain(grid, positions[i], (int)Math.Min(left, FluidCell.Full), out _);
        }

        return volume - left;
    }

    public IDisposable Subscribe(ModuleContext module, FluidChangesHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);

        // The subscriptions that ended leave here, and not while the changes are told.
        if (_told.Count == 0) _subscriptions.RemoveAll(s => s.Handler is null);
        var subscription = new Subscription(handler);
        _subscriptions.Add(subscription);
        return subscription;
    }

    /// <summary>Tells the changes of the tick, one call per chunk and subscriber.</summary>
    [HotPath]
    public void Run(in TickTime time)
    {
        if (_changes.Count == 0) return;

        // What a handler writes goes to the other set, for the next tick.
        (_changes, _told) = (_told, _changes);
        try
        {
            foreach (KeyValuePair<Chunk, ChunkChanges> pair in _told) Tell(pair.Key, pair.Value);
        }
        finally
        {
            Clear(_told);
        }
    }

    [HotPath]
    private void Tell(Chunk chunk, ChunkChanges changes)
    {
        // The chunk may have left memory since, and its grid too.
        Grid grid = changes.Grid!;
        if (grid.IsDestroyed || !grid.Storage.TryGetChunk(chunk.Coordinate, out Chunk? current) || !ReferenceEquals(current, chunk)) return;
        if (changes.HasEmptied) _writer.Release(chunk);
        for (int i = 0; i < _subscriptions.Count; i++)
        {
            _subscriptions[i].Handler?.Invoke(new FluidChanges(grid, chunk, changes.Cells, CollectionsMarshal.AsSpan(changes.Displaced)));
        }
    }

    /// <summary>
    /// Puts back what a new block leaves room for: nVoxel empties the channels
    /// of a cell whose block is replaced, and keeps them when the block only
    /// changes state, whose capacity may shrink.
    /// </summary>
    private void OnReplaced(in ReplacedChannelCells replaced)
    {
        // The fluid of a cell that a split or a merge emptied went with its block.
        bool left = replaced.WasReset && (replaced.Cause.Equals(BlockCause.Split) || replaced.Cause.Equals(BlockCause.Merge));
        foreach (ReplacedChannelCell change in replaced.Cells)
        {
            FluidCell before = FluidCell.FromRaw(change.Value);
            bool isConsumed = _consumed.Count > 0 && _consumed.Remove((replaced.Chunk, change.LocalIndex));
            FluidCell after = left || isConsumed ? FluidCell.Empty : before.WithAmount(Math.Min(before.Amount, _capacities.Get(replaced.Chunk, change.LocalIndex).Amount));
            _writer.Set(replaced.Chunk, change.LocalIndex, after.Raw);

            // A block that arrives with its fluid, by a split or a merge, is a change of this grid even when all of it fits.
            if (after == before && !replaced.Cause.Equals(BlockCause.Split) && !replaced.Cause.Equals(BlockCause.Merge)) continue;
            ChunkChanges changes = Mark(replaced.Grid, replaced.Chunk, change.LocalIndex);
            changes.HasEmptied |= after.IsEmpty;
            if (left || before.IsReservoir || before.Amount == after.Amount || _fluids.Get(before) is not { Mode: FluidMode.Volume } fluid) continue;
            if (isConsumed)
            {
                _consumedVolume += before.Amount;
                continue;
            }

            Displace(replaced.Grid, replaced.Chunk, changes, new DisplacedFluid(change.LocalIndex, fluid, before.Amount - after.Amount));
        }
    }

    /// <summary>On a client, tells the cells that a difference of the server gave another block or another fluid.</summary>
    private void OnReceived(in ReplacedChannelCells replaced)
    {
        ChunkChanges changes = Track(replaced.Grid, replaced.Chunk);
        changes.HasEmptied = true;
        foreach (ReplacedChannelCell cell in replaced.Cells) changes.Cells[cell.LocalIndex >> 6] |= 1UL << (cell.LocalIndex & 63);
    }

    /// <summary>On a client, writes the cells that the server sent.</summary>
    [HotPath]
    internal void Adopt(Grid grid, Chunk chunk, ReadOnlySpan<DenseChannelWrite> writes)
    {
        Span<ulong> changed = stackalloc ulong[Chunk.Volume / 64];
        changed.Clear();
        if (_writer.Write(chunk, writes, changed) == 0) return;
        ChunkChanges changes = Track(grid, chunk);
        changes.HasEmptied = true;
        for (int i = 0; i < changed.Length; i++) changes.Cells[i] |= changed[i];
    }

    /// <summary>On a client, writes what a cell shows, beside what the server sent.</summary>
    [HotPath]
    internal void Show(Grid grid, Chunk chunk, int index, FluidCell cell) => Write(grid, chunk, index, cell);

    /// <summary>Notes that a cell may have changed.</summary>
    [HotPath]
    internal void MarkCell(Grid grid, Chunk chunk, int index) => Mark(grid, chunk, index);

    /// <summary>Notes that every cell of a chunk may have changed.</summary>
    internal void MarkAll(Grid grid, Chunk chunk) => Array.Fill(Track(grid, chunk).Cells, ulong.MaxValue);

    // The cell keeps its own fluid, or takes the one of the block that arrives: only the volume without a cell is told.
    private void OnLost(Grid grid, Chunk chunk, int index, uint value)
    {
        FluidCell cell = FluidCell.FromRaw(value);
        if (cell.IsReservoir || _fluids.Get(cell) is not { Mode: FluidMode.Volume } fluid) return;
        Displace(grid, chunk, Mark(grid, chunk, index), new DisplacedFluid(index, fluid, cell.Amount));
    }

    private void Displace(Grid grid, Chunk chunk, ChunkChanges changes, DisplacedFluid volume)
    {
        if (Displacing?.Invoke(grid, chunk, volume) != true) changes.Displaced.Add(volume);
    }

    /// <summary>Notes that the block that comes into a cell is made of the fluid there: the fluid goes, and is not pushed out.</summary>
    internal void Consume(Chunk chunk, int index) => _consumed.Add((chunk, index));

    /// <summary>Forgets the cells of <see cref="Consume"/>, whose blocks are there now.</summary>
    /// <returns>The volume that these blocks took, for the fluids of the mode <see cref="FluidMode.Volume"/>.</returns>
    internal long EndConsuming()
    {
        _consumed.Clear();
        (long volume, _consumedVolume) = (_consumedVolume, 0);
        return volume;
    }

    /// <summary>Tells a volume that found no room, with the changes of the tick.</summary>
    internal void TellLost(Grid grid, Chunk chunk, DisplacedFluid volume) => Track(grid, chunk).Displaced.Add(volume);

    [HotPath]
    private void Write(Grid grid, Chunk chunk, int index, FluidCell cell)
    {
        if (_writer.Set(chunk, index, cell.Raw)) Mark(grid, chunk, index).HasEmptied |= cell.IsEmpty;
    }

    /// <summary>Gets the position in its grid of a cell of a chunk.</summary>
    [HotPath]
    internal static BlockCoordinate ToGrid(Chunk chunk, int index) => VoxelCoordinates.ToBlock(chunk.Coordinate, new LocalBlockCoordinate(index & 31, index >> 10, (index >> 5) & 31));

    /// <summary>Tells whether a chunk may hold fluid: <see langword="false"/> when every cell is empty.</summary>
    [HotPath]
    internal bool HasFluid(Chunk chunk) => chunk.HasChannel(_channel);

    /// <summary>Gets what is noted of a chunk in this tick, for the simulation, which writes the channel by itself and marks the cells there.</summary>
    [HotPath]
    internal ChunkChanges Track(Grid grid, Chunk chunk) => _changes.TryGetValue(chunk, out ChunkChanges? changes) ? changes : TakeChanges(grid, chunk);

    [HotPath]
    private ChunkChanges Mark(Grid grid, Chunk chunk, int index)
    {
        ChunkChanges changes = Track(grid, chunk);
        changes.Cells[index >> 6] |= 1UL << (index & 63);
        Written?.Invoke(grid, chunk, index);
        return changes;
    }

    [AllocatingWork("The marks of a chunk are kept in a pool, which grows to the number of chunks that change in a tick.")]
    private ChunkChanges TakeChanges(Grid grid, Chunk chunk)
    {
        if (!_pool.TryPop(out ChunkChanges? changes)) changes = new ChunkChanges();
        changes.Grid = grid;
        _changes.Add(chunk, changes);
        return changes;
    }

    [HotPath]
    private bool TryLocate(Grid grid, BlockCoordinate position, bool create, out Chunk? chunk, out int index)
    {
        ArgumentNullException.ThrowIfNull(grid);
        RequireServer();
        index = VoxelCoordinates.ToIndex(position);
        chunk = null;
        if (grid.Bounds is { } bounds && !bounds.Contains(position)) return false;
        ChunkCoordinate coordinate = VoxelCoordinates.ToChunk(position);
        if (grid.Storage.TryGetChunk(coordinate, out chunk)) return true;

        // The chunks of a grid that keeps them exist from their first block or fluid on; those of a terrain load.
        if (!create || grid.Residency != GridResidency.Kept) return false;
        chunk = CreateChunk(grid, coordinate);
        return true;
    }

    [AllocatingWork("The first fluid of a chunk of a grid that has no chunk there yet.")]
    private static Chunk CreateChunk(Grid grid, ChunkCoordinate coordinate) => grid.Storage.GetOrCreateChunk(coordinate);

    [HotPath]
    private void RequireServer()
    {
        if (!_isServer) throw new InvalidOperationException("Only the server writes the fluid layer: a client holds a copy of it.");
    }

    [HotPath]
    private void Clear(Dictionary<Chunk, ChunkChanges> changes)
    {
        foreach (ChunkChanges item in changes.Values)
        {
            item.Reset();
            _pool.Push(item);
        }

        changes.Clear();
    }

    private sealed class Subscription(FluidChangesHandler handler) : IDisposable
    {
        public FluidChangesHandler? Handler { [HotPath] get; private set; } = handler;

        public void Dispose() => Handler = null;
    }
}

/// <summary>What changed in a chunk since the last time it was told.</summary>
internal sealed class ChunkChanges
{
    public readonly ulong[] Cells = new ulong[Chunk.Volume / 64];
    public readonly List<DisplacedFluid> Displaced = [];
    public Grid? Grid;
    public bool HasEmptied;

    [HotPath]
    public void Reset()
    {
        Array.Clear(Cells);
        Displaced.Clear();
        Grid = null;
        HasEmptied = false;
    }
}
