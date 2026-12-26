// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Voxel;
using Nobara.Voxel;

namespace Nobara.Fluid;

internal sealed partial class FluidReplication
{
    /// <summary>
    /// Takes the changes of the fluid layer on a client, and keeps the layer in
    /// agreement with the blocks that the client shows ahead of its server.
    /// </summary>
    /// <remarks>
    /// nVoxel writes a provisional block in the chunk, and leaves the channels of
    /// its cell to the server. A cube placed in water would so stand in its water:
    /// the cell shows what the block leaves, and what the server gave the cell is
    /// kept aside, until the request is settled. A refusal shows it again.
    /// </remarks>
    private sealed class Receiver : IChunkUpdateHandler, ITickSystem, IDisposable
    {
        /// <summary>The name of the system that shows the fluid of the settled cells again.</summary>
        public const string SystemName = "nobara.fluid.settled";

        private readonly FluidLayer _layer;
        private readonly IChannelIdentities _fluids;
        private readonly IProvisionalBlocks _provisional;
        private readonly List<IDisposable> _subscriptions = [];
        private readonly DenseChannelWrite[] _writes = new DenseChannelWrite[Chunk.Volume];

        /// <summary>The index on this side of each fluid of the server; 0 for one that it did not name.</summary>
        private readonly byte[] _indices = new byte[1 << FluidCell.TypeBits];
        private readonly Dictionary<(Grid Grid, BlockCoordinate Position), Covered> _covered = [];
        private readonly Logger _logger;

        public Receiver(ModuleContext context, INetwork network, ByteMessageType names, FluidLayer layer, FluidRegistry fluids)
        {
            _layer = layer;
            _fluids = fluids;
            _logger = context.Logger;
            IVoxelBatches batches = context.Resolve<IVoxelBatches>();
            _provisional = context.Resolve<IProvisionalBlocks>();
            _subscriptions.Add(network.Subscribe(context, names, (_, payload) => TakeNames(payload)));
            _subscriptions.Add(network.SubscribeConnections(context, connection =>
            {
                if (connection.State == ConnectionState.Connected) Array.Clear(_indices);
            }));
            _subscriptions.Add(batches.Subscribe(context, OnBatch));
            _subscriptions.Add(context.Resolve<IWorldSessions>().SubscribeEnded(context, _ => _covered.Clear()));
            _subscriptions.Add(context.Resolve<ITickSchedule>().AddSystem(context, SystemName, TickStages.World, this, new TickSystemOptions
            {
                After = ["nobara.voxel.batches"],
                Writes = [context.Resolve<IVoxelWorlds>().ChunkAccess],
                Side = Side.Client,
            }));
        }

        /// <summary>Gets the number of cells that hold a provisional block.</summary>
        internal int CoveredCells => _covered.Count;

        void IChunkUpdateHandler.Send(in TickTime time)
        {
        }

        /// <summary>Writes the cells of an update.</summary>
        [HotPath]
        public bool Apply(Grid terrain, Chunk chunk, ReadOnlySpan<byte> content)
        {
            int count = FluidUpdateWire.Read(content, _indices, _writes);
            if (count < 0) return false;
            Span<DenseChannelWrite> writes = _writes.AsSpan(0, count);
            if (_covered.Count != 0) KeepCovered(terrain, chunk, writes);
            _layer.Adopt(terrain, chunk, writes);
            return true;
        }

        /// <summary>Tells the change of a chunk in memory, which nVoxel tells for its blocks alone, and covers again the cells whose fluid the record replaced.</summary>
        public void Land(Grid terrain, Chunk chunk, bool isReload)
        {
            foreach ((Grid Grid, BlockCoordinate Position) key in _covered.Keys)
            {
                if (!ReferenceEquals(key.Grid, terrain) || VoxelCoordinates.ToChunk(key.Position) != chunk.Coordinate) continue;

                // A chunk that loads anew forgets its provisional cells, one that is replaced keeps them.
                if (_provisional.IsProvisional(terrain, key.Position)) Cover(key, chunk, _layer.Get(chunk, VoxelCoordinates.ToIndex(key.Position)));
                else _covered.Remove(key);
            }

            if (isReload) _layer.MarkAll(terrain, chunk);
        }

        /// <summary>Shows again the fluid of the cells whose request was settled without a change of block.</summary>
        [HotPath]
        public void Run(in TickTime time)
        {
            if (_covered.Count == 0) return;
            foreach (KeyValuePair<(Grid Grid, BlockCoordinate Position), Covered> pair in _covered)
            {
                if (!_provisional.IsProvisional(pair.Key.Grid, pair.Key.Position)) Uncover(pair.Key, pair.Value);
            }
        }

        public void Dispose()
        {
            foreach (IDisposable subscription in _subscriptions) subscription.Dispose();
            _covered.Clear();
        }

        /// <summary>Follows the blocks that the client shows ahead, those that a refusal takes back, and what the server gives a cell meanwhile.</summary>
        private void OnBatch(VoxelBatchNotification notification)
        {
            if (_provisional.Count == 0 && _covered.Count == 0) return;
            if (!notification.Grid.Storage.TryGetChunk(notification.Chunk, out Chunk? chunk)) return;
            for (int i = 0; i < notification.Changes.Count; i++)
            {
                int index = notification.Changes[i].LocalIndex;
                (Grid Grid, BlockCoordinate Position) key = (notification.Grid, FluidLayer.ToGrid(chunk!, index));
                bool isCovered = _covered.TryGetValue(key, out Covered covered);
                if (!_provisional.IsProvisional(key.Grid, key.Position))
                {
                    if (isCovered) Uncover(key, covered);
                    continue;
                }

                // What is not what the client wrote came from the server.
                FluidCell held = _layer.Get(chunk!, index);
                Cover(key, chunk!, isCovered && held == covered.Shown ? covered.Given : held);
            }
        }

        /// <summary>Keeps what the server gives the covered cells of an update, and leaves in the update what these cells show.</summary>
        [HotPath]
        private void KeepCovered(Grid terrain, Chunk chunk, Span<DenseChannelWrite> writes)
        {
            for (int i = 0; i < writes.Length; i++)
            {
                int index = writes[i].LocalIndex;
                (Grid Grid, BlockCoordinate Position) key = (terrain, FluidLayer.ToGrid(chunk, index));
                if (!_covered.ContainsKey(key)) continue;
                FluidCell given = FluidCell.FromRaw(writes[i].Value);
                FluidCell shown = Fit(chunk, index, given);
                _covered[key] = new Covered(given, shown);
                writes[i] = new DenseChannelWrite(index, shown.Raw);
            }
        }

        private void Cover((Grid Grid, BlockCoordinate Position) key, Chunk chunk, FluidCell given)
        {
            int index = VoxelCoordinates.ToIndex(key.Position);
            FluidCell shown = Fit(chunk, index, given);
            _covered[key] = new Covered(given, shown);
            _layer.Show(key.Grid, chunk, index, shown);
        }

        [HotPath]
        private void Uncover((Grid Grid, BlockCoordinate Position) key, Covered covered)
        {
            _covered.Remove(key);
            if (key.Grid.IsDestroyed || !key.Grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(key.Position), out Chunk? chunk)) return;
            int index = VoxelCoordinates.ToIndex(key.Position);

            // The server may have decided another block, or have written the cell since.
            FluidCell held = _layer.Get(chunk!, index);
            _layer.Show(key.Grid, chunk!, index, Fit(chunk!, index, held == covered.Shown ? covered.Given : held));

            // A difference may have emptied the cell under the provisional block, which nVoxel does not tell.
            _layer.MarkCell(key.Grid, chunk!, index);
        }

        [HotPath]
        private FluidCell Fit(Chunk chunk, int index, FluidCell cell) => cell.WithAmount(Math.Min(cell.Amount, _layer.GetCapacity(chunk, index).Amount));

        /// <summary>Takes the names of the fluids of the server, by index; a message that does not read names nothing, and the updates that need it are refused.</summary>
        private void TakeNames(ReadOnlySpan<byte> payload)
        {
            Array.Clear(_indices);
            var reader = new BitReader(payload);
            uint count = reader.ReadVarUInt32();
            for (int i = 1; i <= count && i < _indices.Length && !reader.HasError; i++)
            {
                string name = reader.ReadString(256);
                if (!reader.HasError && _fluids.TryGetIdentity(name, out uint identity)) _indices[i] = (byte)identity;
            }

            if (!reader.HasError && count < _indices.Length) return;
            Array.Clear(_indices);
            _logger.Warning("The names of the fluids of the server do not read.");
        }

        /// <summary>What the server gave a cell under a provisional block, and what the cell shows of it, which may be the same.</summary>
        [method: HotPath]
        private readonly record struct Covered(FluidCell Given, FluidCell Shown);
    }
}
