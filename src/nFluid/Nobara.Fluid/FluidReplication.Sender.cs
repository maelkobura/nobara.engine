// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Memory;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Voxel;
using Nobara.Voxel;

namespace Nobara.Fluid;

internal sealed partial class FluidReplication
{
    /// <summary>
    /// Sends the changes of the fluid layer to the clients that hold the chunks, a
    /// few times per second: the cells that changed since the last time, in their
    /// last state.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A cell that changed waits until it was sent. While it still changes, it is
    /// left out as long as what it holds is close to what the clients were sent;
    /// once it stopped for a whole interval, it is sent as it is, however small the
    /// difference. So what is at rest on the server is the same on the clients.
    /// </para>
    /// <para>
    /// The updates carry what the cells hold, not what was added to them: a client
    /// that received the chunk, or a difference of its blocks, meanwhile has a value
    /// of the server at least as old, and the next update of the cell replaces it.
    /// </para>
    /// <para>
    /// Each client has its own budget. Its nearest chunks go first; the cells of
    /// those that do not go are noted for this client, and go with a later update.
    /// A chunk that waits gains one chunk of distance each time, so that none waits
    /// for ever.
    /// </para>
    /// </remarks>
    private sealed class Sender : IChunkUpdateHandler, IDisposable
    {
        /// <summary>The times a chunk whose fluid stopped is looked at before what its clients hold is forgotten.</summary>
        private const int IdleRounds = 10;

        /// <summary>The length of a list from which the whole chunk may be shorter, once compressed.</summary>
        private const int WorthWhole = 512;

        /// <summary>The number of cells from which a chunk is copied whole rather than read cell by cell.</summary>
        private const int WorthCopy = 1024;

        private readonly INetwork _network;
        private readonly ByteMessageType _namesType;
        private readonly FluidLayer _layer;
        private readonly FluidRegistry _fluids;
        private readonly IChannelIdentities _identities;
        private readonly int _perSecond;
        private readonly int _threshold;
        private readonly double _rate;
        private readonly List<IDisposable> _subscriptions = [];
        private readonly Dictionary<Chunk, SentChunk> _chunks = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<NetworkConnection, Client> _clients = [];
        private readonly ObjectPool<SentChunk> _chunkPool = new(static () => new SentChunk(), static chunk => chunk.Reset(), capacity: 256);
        private readonly ObjectPool<Owed> _owedPool = new(static () => new Owed(), static owed => owed.Reset(), capacity: 256);
        private readonly List<NetworkConnection> _holders = [];
        private readonly List<ChunkUpdateMessage> _own = [];
        private ChunkUpdateMessage _whole = new();
        private readonly FluidCell[] _cells = new FluidCell[Chunk.Volume];
        private readonly byte[] _content = new byte[FluidUpdateWire.WholeSize];
        private readonly byte[] _names = new byte[MaxNamesSize];
        private readonly Comparison<Waiting> _nearest = static (left, right) => left.Distance.CompareTo(right.Distance);
        private ulong _round;

        public Sender(ModuleContext context, INetwork network, ByteMessageType names, FluidLayer layer, FluidRegistry fluids)
        {
            _network = network;
            _namesType = names;
            _layer = layer;
            _fluids = fluids;
            _identities = fluids;
            _perSecond = context.Settings.GetInt(FluidSettings.UpdatesPerSecond);
            _threshold = context.Settings.GetInt(FluidSettings.UpdateThreshold);
            _rate = context.Settings.GetInt(FluidSettings.UpdateRate) * 1024.0;
            _subscriptions.Add(layer.Subscribe(context, OnChanges));
            _subscriptions.Add(context.Resolve<IChunkLoading>().SubscribeResidency(context, OnResidency));
            _subscriptions.Add(context.Resolve<IWorldSessions>().SubscribeEnded(context, _ => Clear()));
        }

        /// <summary>Gets or sets the updates of nNetwork.Voxel.</summary>
        public ChunkUpdates Updates { [HotPath] get; set; } = null!;

        /// <summary>Gets the number of chunks whose sent cells are remembered.</summary>
        internal int Tracked => _chunks.Count;

        /// <summary>Gets the number of chunks that some client waits for, by lack of budget.</summary>
        internal int Deferred => _clients.Values.Sum(client => client.Owed.Count);

        /// <summary>Sends the updates, when their time has come.</summary>
        [HotPath]
        public void Send(in TickTime time)
        {
            ulong interval = (ulong)Math.Max(1, (int)Math.Round(1 / (time.Delta.TotalSeconds * _perSecond)));
            if (time.Tick % interval != 0) return;
            _round++;
            double refill = _rate * time.Delta.TotalSeconds * interval;
            foreach (KeyValuePair<NetworkConnection, Client> pair in _clients)
            {
                // Removing an entry does not disturb the enumeration of a dictionary.
                if (pair.Key.State != ConnectionState.Connected) Forget(pair.Key, pair.Value);
                else pair.Value.Tokens = Math.Min(pair.Value.Tokens + refill, Math.Max(refill, _rate / 4));
            }

            if (_chunks.Count == 0) return;
            foreach (KeyValuePair<Chunk, SentChunk> pair in _chunks) Prepare(pair.Key, pair.Value);
            foreach (KeyValuePair<NetworkConnection, Client> pair in _clients) Serve(pair.Key, pair.Value);
            foreach (KeyValuePair<Chunk, SentChunk> pair in _chunks)
            {
                SentChunk sent = pair.Value;
                sent.EndRound();
                if (sent.Idle > IdleRounds) Release(pair.Key, sent);
            }
        }

        bool IChunkUpdateHandler.Apply(Grid terrain, Chunk chunk, ReadOnlySpan<byte> content) => false;

        void IChunkUpdateHandler.Land(Grid terrain, Chunk chunk, bool isReload)
        {
        }

        public void Dispose()
        {
            foreach (IDisposable subscription in _subscriptions) subscription.Dispose();
            Clear();
        }

        /// <summary>Notes the cells that changed, in the chunks that a client holds: the others go whole to the clients that come.</summary>
        [HotPath]
        private void OnChanges(in FluidChanges changes)
        {
            if (!changes.Grid.IsTerrain) return;
            if (!_chunks.TryGetValue(changes.Chunk, out SentChunk? sent))
            {
                if (!Updates.IsHeld(changes.Grid, changes.Chunk.Coordinate)) return;
                sent = _chunkPool.Rent();
                sent.Grid = changes.Grid;
                _chunks.Add(changes.Chunk, sent);
            }

            ReadOnlySpan<ulong> cells = changes.Words;
            for (int i = 0; i < cells.Length; i++)
            {
                sent.Pending[i] |= cells[i];
                sent.Recent[i] |= cells[i];
            }
        }

        /// <summary>Chooses the cells of a chunk to send, and queues it for the clients that hold it.</summary>
        [HotPath]
        private void Prepare(Chunk chunk, SentChunk sent)
        {
            _holders.Clear();
            if (!sent.Grid!.IsDestroyed) Updates.GetHolders(sent.Grid, chunk.Coordinate, _holders);
            if (_holders.Count == 0)
            {
                Release(chunk, sent);
                return;
            }

            Choose(chunk, sent);
            if (sent.DueCount == 0 && sent.Owing == 0) return;
            for (int i = 0; i < _holders.Count; i++)
            {
                NetworkConnection connection = _holders[i];
                if (!_clients.TryGetValue(connection, out Client? client)) client = Add(connection);
                bool isLate = client.Owed.TryGetValue(chunk, out Owed? owed);
                if (sent.DueCount == 0 && !isLate) continue;
                double distance = _network.Areas.TryGet(connection, out InterestArea? area) ? Distance(area.Center, chunk.Coordinate) : 0;
                client.Queue.Add(new Waiting(chunk, sent, distance - (owed?.Rounds ?? 0)));
            }
        }

        [HotPath]
        private void Choose(Chunk chunk, SentChunk sent)
        {
            Read(chunk, sent.Pending);
            for (int word = 0; word < sent.Pending.Length; word++)
            {
                ulong due = 0;
                for (ulong bits = sent.Pending[word]; bits != 0; bits &= bits - 1)
                {
                    ulong bit = bits & (~bits + 1);
                    int index = (word << 6) + BitOperations.TrailingZeroCount(bits);
                    FluidCell cell = _cells[index];
                    if ((sent.Recent[word] & sent.Known[word] & bit) != 0 && IsClose(cell, sent.Cells[index])) continue;
                    due |= bit;
                    sent.Cells[index] = cell;
                }

                sent.Due[word] = due;
                sent.Known[word] |= due;
                sent.Pending[word] &= ~due;
                sent.Recent[word] = 0;
                sent.DueCount += BitOperations.PopCount(due);
                sent.HasPending |= sent.Pending[word] != 0;
            }
        }

        /// <summary>Tells whether nobody sees the difference between two contents: the same fluid with the same marks, in close amounts.</summary>
        [HotPath]
        private bool IsClose(FluidCell cell, FluidCell sent) =>
            cell == sent
            || (!cell.IsEmpty && cell.FluidIndex == sent.FluidIndex && cell.IsSource == sent.IsSource && cell.IsReservoir == sent.IsReservoir && Math.Abs(cell.Amount - sent.Amount) < _threshold);

        /// <summary>Sends a client what waits for it, the nearest chunks first, within its budget.</summary>
        [HotPath]
        private void Serve(NetworkConnection connection, Client client)
        {
            client.Queue.Sort(_nearest);
            for (int i = 0; i < client.Queue.Count; i++)
            {
                (Chunk chunk, SentChunk sent, _) = client.Queue[i];
                bool isLate = client.Owed.TryGetValue(chunk, out Owed? owed);
                if (client.Tokens <= 0)
                {
                    if (!isLate)
                    {
                        owed = _owedPool.Rent();
                        client.Owed.Add(chunk, owed);
                        sent.Owing++;
                    }

                    for (int word = 0; word < sent.Due.Length; word++) owed!.Cells[word] |= sent.Due[word];
                    owed!.Rounds++;
                    owed.Round = _round;
                    continue;
                }

                if (client.Named != _fluids.Count) SendNames(connection, client);
                if (isLate)
                {
                    for (int word = 0; word < sent.Due.Length; word++) owed!.Cells[word] |= sent.Due[word];
                    Send(connection, client, _own, Encode(chunk, owed!.Cells, _own));
                    Pay(client, chunk, sent, owed);
                    continue;
                }

                if (sent.MessageCount == 0) sent.MessageCount = Encode(chunk, sent.Due, sent.Messages);
                Send(connection, client, sent.Messages, sent.MessageCount);
            }

            client.Queue.Clear();

            // The client left the chunks that were not queued: it receives them whole when it comes back.
            foreach (KeyValuePair<Chunk, Owed> pair in client.Owed)
            {
                if (pair.Value.Round != _round) Pay(client, pair.Key, _chunks[pair.Key], pair.Value);
            }
        }

        [HotPath]
        private void Send(NetworkConnection connection, Client client, List<ChunkUpdateMessage> messages, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Updates.Send(connection, messages[i]);
                client.Tokens -= messages[i].Length;
            }
        }

        /// <summary>Makes the messages of some cells of a chunk: a list, cut when it is long, or the whole chunk, whichever is shorter.</summary>
        /// <returns>The number of messages.</returns>
        [HotPath]
        private int Encode(Chunk chunk, ulong[] mask, List<ChunkUpdateMessage> messages)
        {
            Read(chunk, mask);
            int count = 0;
            int length = 0;
            for (int next = 0; next < Chunk.Volume;)
            {
                int size = FluidUpdateWire.WriteList(_cells, mask, ref next, _content);
                if (size == 0) break;
                if (messages.Count == count) AddMessage(messages);

                // A list always fits in a message.
                Updates.TryEncode(chunk.Coordinate, _content.AsSpan(0, size), messages[count]);
                length += messages[count++].Length;
            }

            if (length <= WorthWhole) return count;
            _layer.Copy(chunk, _cells);
            FluidUpdateWire.WriteWhole(_cells, _content);
            if (!Updates.TryEncode(chunk.Coordinate, _content, _whole) || _whole.Length >= length) return count;
            (messages[0], _whole) = (_whole, messages[0]);
            return 1;
        }

        /// <summary>Reads the marked cells of a chunk, at their local index.</summary>
        [HotPath]
        private void Read(Chunk chunk, ulong[] mask)
        {
            int count = 0;
            for (int word = 0; word < mask.Length; word++) count += BitOperations.PopCount(mask[word]);
            if (count >= WorthCopy)
            {
                _layer.Copy(chunk, _cells);
                return;
            }

            for (int word = 0; word < mask.Length; word++)
            {
                for (ulong bits = mask[word]; bits != 0; bits &= bits - 1)
                {
                    int index = (word << 6) + BitOperations.TrailingZeroCount(bits);
                    _cells[index] = _layer.Get(chunk, index);
                }
            }
        }

        /// <summary>Gives a client the fluid behind each index, again when a chunk brought one that no module defines.</summary>
        [HotPath]
        private void SendNames(NetworkConnection connection, Client client)
        {
            int count = _fluids.Count;
            var writer = new BitWriter(_names);
            writer.WriteVarUInt32((uint)count);
            for (int i = 1; i <= count; i++)
            {
                ReadOnlySpan<byte> name = _identities.GetName((uint)i);
                writer.WriteVarUInt32((uint)name.Length);
                writer.WriteBytes(name);
            }

            _network.Send(connection, _namesType, writer.WrittenSpan);
            client.Named = count;
            client.Tokens -= writer.BytesWritten;
        }

        /// <summary>Forgets a chunk and what the clients wait for of it.</summary>
        [HotPath]
        private void Release(Chunk chunk, SentChunk sent)
        {
            if (sent.Owing != 0)
            {
                foreach (KeyValuePair<NetworkConnection, Client> pair in _clients)
                {
                    if (pair.Value.Owed.TryGetValue(chunk, out Owed? owed)) Pay(pair.Value, chunk, sent, owed);
                }
            }

            _chunks.Remove(chunk);
            _chunkPool.Return(sent);
        }

        /// <summary>Forgets what a client waits for of a chunk.</summary>
        [HotPath]
        private void Pay(Client client, Chunk chunk, SentChunk sent, Owed owed)
        {
            client.Owed.Remove(chunk);
            sent.Owing--;
            _owedPool.Return(owed);
        }

        [HotPath]
        private void Forget(NetworkConnection connection, Client client)
        {
            foreach (KeyValuePair<Chunk, Owed> pair in client.Owed) Pay(client, pair.Key, _chunks[pair.Key], pair.Value);
            _clients.Remove(connection);
        }

        /// <summary>Forgets a chunk that leaves memory: no client holds it, since the chunks of a client keep a ticket.</summary>
        private void OnResidency(ChunkResidencyChange change)
        {
            if (change.Kind == ChunkResidencyKind.Unloading && change.Grid.IsTerrain && change.Grid.Storage.TryGetChunk(change.Chunk, out Chunk? chunk) && _chunks.TryGetValue(chunk!, out SentChunk? sent)) Release(chunk!, sent);
        }

        [AllocatingWork("Once per client that receives an update.")]
        private Client Add(NetworkConnection connection)
        {
            var client = new Client { Tokens = _rate / 4 };
            _clients.Add(connection, client);
            return client;
        }

        [AllocatingWork("The messages of a chunk are kept with it, in its pool.")]
        private static void AddMessage(List<ChunkUpdateMessage> messages) => messages.Add(new ChunkUpdateMessage());

        private void Clear()
        {
            foreach (Client client in _clients.Values)
            {
                foreach (Owed owed in client.Owed.Values) _owedPool.Return(owed);
            }

            _clients.Clear();
            foreach (SentChunk sent in _chunks.Values) _chunkPool.Return(sent);
            _chunks.Clear();
        }

        /// <summary>Gets the distance of a chunk to the center of a client, in chunks, where a step along Y counts twice, as for the records.</summary>
        [HotPath]
        private static double Distance(AreaCell center, ChunkCoordinate chunk)
        {
            double x = (double)chunk.X - center.X;
            double y = 2 * ((double)chunk.Y - center.Y);
            double z = (double)chunk.Z - center.Z;
            return Math.Sqrt((x * x) + (y * y) + (z * z));
        }

        /// <summary>A chunk to send to a client.</summary>
        [method: HotPath]
        private readonly record struct Waiting(Chunk Chunk, SentChunk Sent, double Distance);

        /// <summary>What the clients that hold a chunk were sent of it.</summary>
        private sealed class SentChunk
        {
            /// <summary>The cells that changed since they were sent.</summary>
            public readonly ulong[] Pending = new ulong[Chunk.Volume / 64];

            /// <summary>The cells that changed since the last round.</summary>
            public readonly ulong[] Recent = new ulong[Chunk.Volume / 64];

            /// <summary>The cells of <see cref="Cells"/> that were sent.</summary>
            public readonly ulong[] Known = new ulong[Chunk.Volume / 64];

            /// <summary>The cells of this round.</summary>
            public readonly ulong[] Due = new ulong[Chunk.Volume / 64];

            /// <summary>The content of the cells as they were sent.</summary>
            public readonly FluidCell[] Cells = new FluidCell[Chunk.Volume];

            /// <summary>The messages of this round, of which the first <see cref="MessageCount"/> are used.</summary>
            public readonly List<ChunkUpdateMessage> Messages = [];
            public Grid? Grid;
            public int DueCount;
            public int MessageCount;
            public bool HasPending;

            /// <summary>The number of clients that wait for cells of the chunk.</summary>
            public int Owing;

            /// <summary>The rounds since the last one with something to do.</summary>
            public int Idle;

            [HotPath]
            public void EndRound()
            {
                Idle = DueCount != 0 || HasPending || Owing != 0 ? 0 : Idle + 1;
                DueCount = 0;
                MessageCount = 0;
                HasPending = false;
            }

            public void Reset()
            {
                Array.Clear(Pending);
                Array.Clear(Recent);
                Array.Clear(Known);
                Grid = null;
                Owing = 0;
                EndRound();
                Idle = 0;
            }
        }

        /// <summary>The cells of a chunk that a client was not sent, by lack of budget.</summary>
        private sealed class Owed
        {
            public readonly ulong[] Cells = new ulong[Chunk.Volume / 64];
            public int Rounds;
            public ulong Round;

            public void Reset()
            {
                Array.Clear(Cells);
                Rounds = 0;
                Round = 0;
            }
        }

        private sealed class Client
        {
            public readonly Dictionary<Chunk, Owed> Owed = new(ReferenceEqualityComparer.Instance);
            public readonly List<Waiting> Queue = [];
            public double Tokens;
            public int Named;
        }
    }
}
