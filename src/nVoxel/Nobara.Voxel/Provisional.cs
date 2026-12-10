// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using ItemBlockFace = Nobara.Items.BlockFace;

namespace Nobara.Voxel;

/// <summary>The kind of a block action that a client sends its server.</summary>
public enum BlockRequestKind : byte
{
    /// <summary>Places blocks: <see cref="IVoxelBatches.Place"/>.</summary>
    Place,

    /// <summary>Breaks blocks: <see cref="IVoxelBatches.Break"/>.</summary>
    Break,

    /// <summary>Uses a block: <see cref="IVoxelBatches.Interact"/>.</summary>
    Interact,
}

/// <summary>
/// A block action of a client connected to a server, which the router sends
/// to the server: it is valid during the call to
/// <see cref="IBlockRequestRouter.Send"/> only.
/// </summary>
public readonly struct BlockRequest
{
    private readonly IReadOnlyList<BlockPlacement>? _placements;
    private readonly IReadOnlyList<BlockCoordinate>? _positions;

    private BlockRequest(uint number, BlockRequestKind kind, Grid grid, IReadOnlyList<BlockPlacement>? placements, IReadOnlyList<BlockCoordinate>? positions, BlockCoordinate position, ItemBlockFace face)
    {
        Number = number;
        Kind = kind;
        Grid = grid;
        _placements = placements;
        _positions = positions;
        Position = position;
        Face = face;
    }

    /// <summary>Gets the number of the request, which the server gives back when it settled it; 0 for a use, which the client does not show ahead.</summary>
    public uint Number { get; }

    /// <summary>Gets the kind of action.</summary>
    public BlockRequestKind Kind { get; }

    /// <summary>Gets the grid of the client.</summary>
    public Grid Grid { get; }

    /// <summary>Gets the blocks to place, by their origin cell, for <see cref="BlockRequestKind.Place"/>; empty otherwise.</summary>
    public IReadOnlyList<BlockPlacement> Placements => _placements ?? [];

    /// <summary>Gets the cells to break, for <see cref="BlockRequestKind.Break"/>; empty otherwise.</summary>
    public IReadOnlyList<BlockCoordinate> Positions => _positions ?? [];

    /// <summary>Gets the block used, for <see cref="BlockRequestKind.Interact"/>.</summary>
    public BlockCoordinate Position { get; }

    /// <summary>Gets the face used, for <see cref="BlockRequestKind.Interact"/>.</summary>
    public ItemBlockFace Face { get; }

    internal static BlockRequest Place(uint number, Grid grid, IReadOnlyList<BlockPlacement> placements) =>
        new(number, BlockRequestKind.Place, grid, placements, null, default, ItemBlockFace.None);

    internal static BlockRequest Break(uint number, Grid grid, IReadOnlyList<BlockCoordinate> positions) =>
        new(number, BlockRequestKind.Break, grid, null, positions, default, ItemBlockFace.None);

    internal static BlockRequest Interact(Grid grid, BlockCoordinate position, ItemBlockFace face) =>
        new(0, BlockRequestKind.Interact, grid, null, null, position, face);
}

/// <summary>
/// What turns the block actions of a client connected to a server into
/// requests to that server: the network installs it with
/// <see cref="IProvisionalBlocks.Route"/> while the client is connected.
/// </summary>
public interface IBlockRequestRouter
{
    /// <summary>Gets whether the router can send one more request; <see langword="false"/> when too many wait for the server.</summary>
    bool CanSend { [HotPath] get; }

    /// <summary>Tells whether the actions on a grid go to the server: its terrain and the grids it replicates, not the grids of the client alone.</summary>
    /// <param name="grid">The grid.</param>
    /// <returns><see langword="true"/> when the server decides the blocks of the grid.</returns>
    [HotPath]
    bool Routes(Grid grid);

    /// <summary>Sends a request; called by nVoxel on the loop thread, from the action, before the change shows.</summary>
    /// <param name="request">The request, valid during the call.</param>
    void Send(in BlockRequest request);
}

/// <summary>What the provisional changes of a client did, since the context started.</summary>
/// <param name="Requests">The requests numbered: placements and breakings sent to the server.</param>
/// <param name="CellsShown">The cells written ahead of the server.</param>
/// <param name="Settled">The requests settled.</param>
/// <param name="CellsKept">The cells a settled request left as they were shown: the server decided the same.</param>
/// <param name="CellsReverted">The cells a settled request turned back to what the server gave them, then remeshed.</param>
/// <param name="CellsAbsorbed">The changes the server sent for a cell while it was provisional, kept under it.</param>
public readonly record struct ProvisionalStatistics(long Requests, long CellsShown, long Settled, long CellsKept, long CellsReverted, long CellsAbsorbed);

/// <summary>
/// The layer of provisional changes of a client: the blocks it places or
/// breaks show at once, ahead of the server, and each takes back what the
/// server decided once the server settled its request.
/// </summary>
/// <remarks>
/// <para>
/// A provisional change is written in the chunk, so every read sees it at
/// no cost: <see cref="Grid.GetBlock"/>, the queries, the collision of the
/// characters, the meshing. The layer keeps, for each cell, the number of
/// the last request that wrote it and the state the server gave it. A change
/// the server sends for such a cell updates that state, and leaves the cell
/// shown as it is.
/// </para>
/// <para>
/// <see cref="Settle"/> gives each cell of a request back the state the
/// server gave it: the same as shown when the server accepted (nothing moves,
/// nothing is remeshed), the former one when it refused (the cell is written
/// back, and its chunk remeshed). A cell that a later request wrote again
/// waits for that one.
/// </para>
/// </remarks>
public interface IProvisionalBlocks
{
    /// <summary>Gets whether a router turns the actions of the context into requests.</summary>
    bool IsRouted { get; }

    /// <summary>Gets the number of cells shown ahead of the server.</summary>
    int Count { get; }

    /// <summary>Gets the number of requests sent and not settled.</summary>
    int PendingRequests { get; }

    /// <summary>Gets what the provisional changes did.</summary>
    ProvisionalStatistics Statistics { get; }

    /// <summary>
    /// Installs the router of a client connected to a server: from then on,
    /// <see cref="IVoxelBatches.Place"/> and <see cref="IVoxelBatches.Break"/>
    /// on a grid it routes show their blocks as provisional changes and send
    /// a numbered request, and <see cref="IVoxelBatches.Interact"/> sends the
    /// use.
    /// </summary>
    /// <param name="module">The module of the router.</param>
    /// <param name="router">The router.</param>
    /// <returns>The handle that removes the router; requests not settled stay until <see cref="SettleAll"/>.</returns>
    /// <exception cref="InvalidOperationException">A router is already installed.</exception>
    IDisposable Route(ModuleContext module, IBlockRequestRouter router);

    /// <summary>
    /// Settles a request: at the next tick of the system <c>World</c>, after
    /// the batches submitted before, each of its cells takes back the state
    /// the server gave it. A request settled twice, or unknown, is ignored.
    /// </summary>
    /// <param name="request">The number of the request.</param>
    void Settle(uint request);

    /// <summary>Settles every request, such as when the connection closes.</summary>
    void SettleAll();

    /// <summary>Tells whether a cell is shown ahead of the server.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <returns><see langword="true"/> when a request not settled wrote it.</returns>
    [HotPath]
    bool IsProvisional(Grid grid, BlockCoordinate position);

    /// <summary>Gets the state the server gave a cell shown ahead of it.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <param name="state">Receives the state.</param>
    /// <returns><see langword="false"/> when the cell is not provisional: its state is in the chunk.</returns>
    [HotPath]
    bool TryGetAuthoritative(Grid grid, BlockCoordinate position, out uint state);
}

/// <summary>The cells a client shows ahead of its server, and the state the server gave each.</summary>
internal sealed class ProvisionalLayer : IProvisionalBlocks
{
    private readonly Dictionary<CellKey, ProvisionalCell> _cells = [];
    private readonly Dictionary<ChunkKey, int> _chunks = [];
    private readonly Dictionary<uint, List<CellKey>> _byRequest = [];
    private readonly Stack<List<CellKey>> _lists = new();
    private readonly Action<uint> _queueSettle;
    private readonly Action _queueSettleAll;
    private ProvisionalStatistics _statistics;
    private uint _lastRequest;

    public ProvisionalLayer(Action<uint> queueSettle, Action queueSettleAll)
    {
        _queueSettle = queueSettle;
        _queueSettleAll = queueSettleAll;
    }

    public IBlockRequestRouter? Router { get; private set; }

    public bool IsRouted => Router is not null;

    public int Count => _cells.Count;

    public int PendingRequests => _byRequest.Count;

    public ProvisionalStatistics Statistics => _statistics;

    public IDisposable Route(ModuleContext module, IBlockRequestRouter router)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(router);
        if (Router is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' routes the block actions, which another router already does.");
        }

        Router = router;
        return new RouteHandle(this, router);
    }

    public void Settle(uint request) => _queueSettle(request);

    public void SettleAll() => _queueSettleAll();

    [HotPath]
    public bool IsProvisional(Grid grid, BlockCoordinate position) =>
        _cells.Count != 0 && _cells.ContainsKey(new CellKey(grid.Identifier, position));

    [HotPath]
    public bool TryGetAuthoritative(Grid grid, BlockCoordinate position, out uint state)
    {
        if (_cells.Count != 0 && _cells.TryGetValue(new CellKey(grid.Identifier, position), out ProvisionalCell cell))
        {
            state = cell.Authoritative;
            return true;
        }

        state = 0;
        return false;
    }

    /// <summary>Tells whether the router sends the actions on a grid.</summary>
    [HotPath]
    public bool Routes(Grid grid, out IBlockRequestRouter router)
    {
        router = Router!;
        return router is not null && router.Routes(grid);
    }

    /// <summary>Gives the next number of request, never 0.</summary>
    public uint Open()
    {
        _lastRequest = _lastRequest == uint.MaxValue ? 1 : _lastRequest + 1;
        _statistics = _statistics with { Requests = _statistics.Requests + 1 };
        _byRequest.TryAdd(_lastRequest, _lists.Count > 0 ? _lists.Pop() : []);
        return _lastRequest;
    }

    /// <summary>Records a cell written ahead of the server; a cell already provisional keeps the state the server gave it.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk of the cell.</param>
    /// <param name="position">The cell.</param>
    /// <param name="request">The request that writes it.</param>
    /// <param name="shown">The state it shows before the write.</param>
    public void Record(Grid grid, ChunkCoordinate chunk, BlockCoordinate position, uint request, uint shown)
    {
        var key = new CellKey(grid.Identifier, position);
        if (_cells.TryGetValue(key, out ProvisionalCell cell))
        {
            _cells[key] = cell with { Request = request };
        }
        else
        {
            _cells.Add(key, new ProvisionalCell(request, shown));
            var chunkKey = new ChunkKey(grid.Identifier, chunk);
            _chunks[chunkKey] = _chunks.GetValueOrDefault(chunkKey) + 1;
        }

        if (_byRequest.TryGetValue(request, out List<CellKey>? cells))
        {
            cells.Add(key);
        }

        _statistics = _statistics with { CellsShown = _statistics.CellsShown + 1 };
    }

    /// <summary>
    /// Takes a state the server gave a cell: when the cell is provisional,
    /// the layer keeps the state under it, and the cell is not written.
    /// </summary>
    /// <param name="grid">The identifier of the grid.</param>
    /// <param name="position">The cell.</param>
    /// <param name="state">The state the server gives it.</param>
    /// <param name="changed">Receives whether the state the server gives differs from the one it gave before.</param>
    /// <returns><see langword="true"/> when the cell is provisional, and the write is absorbed.</returns>
    [HotPath]
    public bool TryAbsorb(ulong grid, BlockCoordinate position, uint state, out bool changed)
    {
        changed = false;
        var key = new CellKey(grid, position);
        if (_cells.Count == 0 || !_cells.TryGetValue(key, out ProvisionalCell cell))
        {
            return false;
        }

        if (cell.Authoritative != state)
        {
            changed = true;
            _cells[key] = cell with { Authoritative = state };
        }

        _statistics = _statistics with { CellsAbsorbed = _statistics.CellsAbsorbed + 1 };
        return true;
    }

    /// <summary>Tells whether a chunk holds provisional cells.</summary>
    [HotPath]
    public bool Holds(Grid grid, ChunkCoordinate chunk) => _chunks.Count != 0 && _chunks.ContainsKey(new ChunkKey(grid.Identifier, chunk));

    /// <summary>
    /// Shows again the provisional cells of a chunk whose content the server
    /// replaced: each keeps the state of the content as the state the server
    /// gives it, and the cell shows what it showed. The changes of the
    /// content are corrected to what shows.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk, filled with the content of the server.</param>
    /// <param name="changes">The cells the content changed, in local-index order.</param>
    public void Reapply(Grid grid, Chunk chunk, List<VoxelBlockChange> changes)
    {
        if (!Holds(grid, chunk.Coordinate))
        {
            return;
        }

        var keys = new List<CellKey>();
        foreach (CellKey key in _cells.Keys)
        {
            if (key.Grid == grid.Identifier && VoxelCoordinates.ToChunk(key.Position) == chunk.Coordinate)
            {
                keys.Add(key);
            }
        }

        foreach (CellKey key in keys)
        {
            int index = VoxelCoordinates.ToIndex(key.Position);
            int found = Find(changes, index);
            if (found < 0)
            {
                // The content holds what the cell shows.
                _cells[key] = _cells[key] with { Authoritative = chunk.GetState(index) };
                continue;
            }

            VoxelBlockChange change = changes[found];
            _cells[key] = _cells[key] with { Authoritative = change.NewState };
            chunk.ApplyState(index, change.OldState, natural: null);
            changes.RemoveAt(found);
        }
    }

    private static int Find(List<VoxelBlockChange> changes, int index)
    {
        int low = 0;
        int high = changes.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            int current = changes[middle].LocalIndex;
            if (current == index)
            {
                return middle;
            }

            if (current < index)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return -1;
    }

    /// <summary>Forgets the provisional cells of a chunk that loads anew: its content is the server's.</summary>
    public void ForgetChunk(Grid grid, ChunkCoordinate chunk)
    {
        if (!_chunks.Remove(new ChunkKey(grid.Identifier, chunk)))
        {
            return;
        }

        var forgotten = new List<CellKey>();
        foreach (CellKey key in _cells.Keys)
        {
            if (key.Grid == grid.Identifier && VoxelCoordinates.ToChunk(key.Position) == chunk)
            {
                forgotten.Add(key);
            }
        }

        foreach (CellKey key in forgotten)
        {
            _cells.Remove(key);
        }
    }

    /// <summary>Takes the cells of a request out of the layer, for its settlement.</summary>
    /// <param name="request">The request.</param>
    /// <param name="into">Receives each cell the request still holds, with the state the server gave it.</param>
    /// <returns><see langword="false"/> when the request is unknown or already settled.</returns>
    public bool TakeRequest(uint request, List<(ulong Grid, BlockCoordinate Position, uint Authoritative)> into)
    {
        if (!_byRequest.Remove(request, out List<CellKey>? cells))
        {
            return false;
        }

        foreach (CellKey key in cells)
        {
            // A later request that wrote the cell again settles it.
            if (_cells.TryGetValue(key, out ProvisionalCell cell) && cell.Request == request)
            {
                _cells.Remove(key);
                var chunkKey = new ChunkKey(key.Grid, VoxelCoordinates.ToChunk(key.Position));
                if (_chunks.TryGetValue(chunkKey, out int count))
                {
                    if (count <= 1)
                    {
                        _chunks.Remove(chunkKey);
                    }
                    else
                    {
                        _chunks[chunkKey] = count - 1;
                    }
                }

                into.Add((key.Grid, key.Position, cell.Authoritative));
            }
        }

        cells.Clear();
        _lists.Push(cells);
        _statistics = _statistics with { Settled = _statistics.Settled + 1 };
        return true;
    }

    /// <summary>Lists the requests not settled.</summary>
    public uint[] PendingNumbers() => [.. _byRequest.Keys];

    /// <summary>Counts what a settlement did.</summary>
    public void CountSettled(int kept, int reverted) =>
        _statistics = _statistics with { CellsKept = _statistics.CellsKept + kept, CellsReverted = _statistics.CellsReverted + reverted };

    private void Unroute(IBlockRequestRouter router)
    {
        if (ReferenceEquals(Router, router))
        {
            Router = null;
        }
    }

    private readonly record struct CellKey
    {
        [HotPath]
        public CellKey(ulong grid, BlockCoordinate position) => (Grid, Position) = (grid, position);

        public ulong Grid { get; }

        public BlockCoordinate Position { get; }
    }

    private readonly record struct ChunkKey
    {
        [HotPath]
        public ChunkKey(ulong grid, ChunkCoordinate chunk) => (Grid, Chunk) = (grid, chunk);

        public ulong Grid { get; }

        public ChunkCoordinate Chunk { get; }
    }

    /// <summary>A cell shown ahead of the server: the last request that wrote it, and the state the server gave it.</summary>
    private readonly record struct ProvisionalCell(uint Request, uint Authoritative);

    private sealed class RouteHandle(ProvisionalLayer layer, IBlockRequestRouter router) : IDisposable
    {
        public void Dispose() => layer.Unroute(router);
    }
}
