// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Loop;
using Nobara.Network.Entities;

[assembly: ModuleEntry(typeof(Nobara.Network.Voxel.NetworkVoxelModule))]

namespace Nobara.Network.Voxel;

/// <summary>
/// The entry of the extension that streams the chunks of the voxel world from
/// a server to its clients. Client and server declare the same message types
/// as they initialize; a server streams the chunks of the area of interest of
/// each client, and a client loads them as the provider of its terrain. It
/// publishes <see cref="INetworkChunks"/>.
/// </summary>
public sealed class NetworkVoxelModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.network.voxel";

    private readonly NetworkChunks _chunks = new();
    private LoopSubscription? _update;

    /// <summary>Gets the message types of the extension, once it initialized; internal for the tests.</summary>
    internal ChunkWire? Wire { get; private set; }

    /// <summary>Gets the streamer of a server, once it initialized; internal for the tests.</summary>
    internal ChunkStreamer? Streamer => _chunks.Streamer;

    /// <summary>Gets the receiver of a client, once it initialized; internal for the tests.</summary>
    internal ChunkReceiver? Receiver => _chunks.Receiver;

    /// <summary>Gets the block requests of a server, once it initialized; internal for the tests.</summary>
    internal BlockRequestServer? Requests => _chunks.Requests;

    /// <summary>Gets the block requests of a client, once it initialized; internal for the tests.</summary>
    internal BlockRequestRouter? Router => _chunks.Router;

    /// <summary>Gets the replication of the grids, once it initialized; internal for the tests.</summary>
    internal GridReplication? Grids { get; private set; }

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        context.Publish<INetworkChunks>(_chunks);
        if (context.Side == Side.Client)
        {
            // After the receipt of the messages of the frame, which nNetwork subscribed before.
            var update = new ReceiverUpdate(_chunks);
            _update = context.Loop.FindPhase(NetworkModule.ReceivePhase) is not null
                ? context.Loop.Subscribe(NetworkModule.ReceivePhase, update)
                : context.Loop.SubscribeFrameStart(update);
        }
        else
        {
            // Out of the tick systems, before the simulation: a cap releases chunks, whose unloading runs the handlers of other modules.
            var update = new ReducerUpdate(_chunks);
            _update = context.Loop.FindPhase(NetworkModule.ReceivePhase) is not null
                ? context.Loop.Subscribe(NetworkModule.ReceivePhase, update)
                : context.Loop.SubscribeFrameStart(update);
        }
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        INetwork network = context.Resolve<INetwork>();
        Wire = new ChunkWire(network);
        _chunks.Network = network;
        _chunks.Attachments.Attach(context, network);
        Grids = new GridReplication(context, context.Resolve<INetworkEntities>());
        if (context.Side == Side.Server)
        {
            _chunks.Streamer = new ChunkStreamer(context, network, Wire, _chunks.Attachments, _chunks.Updates);
            Grids.Streamer = _chunks.Streamer;
            _chunks.Requests = new BlockRequestServer(context, network, Wire, _chunks.Streamer);
        }
        else
        {
            _chunks.Receiver = new ChunkReceiver(context, network, Wire, _chunks.Attachments, _chunks.Updates, _chunks.Raise) { Grids = Grids };
            Grids.Receiver = _chunks.Receiver;
            _chunks.Router = new BlockRequestRouter(context, network, Wire, _chunks.Receiver, Grids);
        }
    }

    /// <inheritdoc/>
    public void Start(ModuleContext context)
    {
        _chunks.Attachments.Closed = true;
        if (_chunks.Streamer is not { } streamer) return;
        foreach (ChunkAttachment attachment in _chunks.Attachments.Attachments) attachment.Changed = streamer.OnAttachmentChanged;
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _update?.Dispose();
        _update = null;
        _chunks.Requests?.Dispose();
        _chunks.Requests = null;
        _chunks.Router?.Dispose();
        _chunks.Router = null;
        Grids?.Dispose();
        Grids = null;
        _chunks.Streamer?.Dispose();
        _chunks.Streamer = null;
        _chunks.Receiver?.Dispose();
        _chunks.Receiver = null;
    }

    /// <summary>Runs the receiver of a client once a frame.</summary>
    private sealed class ReceiverUpdate(NetworkChunks chunks) : IPhaseHandler
    {
        public void Run(in PhaseTime time)
        {
            chunks.Receiver?.Update(time.Delta);
            chunks.Router?.Update(time.Delta);
        }
    }

    /// <summary>Runs the reducer of the views of a server once a frame.</summary>
    private sealed class ReducerUpdate(NetworkChunks chunks) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => chunks.Streamer?.Reducer.Update();
    }
}

/// <summary>The names of the configuration keys of nNetwork.Voxel.</summary>
public static class NetworkVoxelSettings
{
    /// <summary>
    /// The rate, in KiB per second, at which a server sends chunks to each
    /// client, 1,024 by default, from 16 to 1,048,576. Scope
    /// <c>distribution</c>, server only.
    /// </summary>
    public const string Rate = "networkvoxel.rate";

    /// <summary>
    /// The size, in bytes, from which a server compresses the payload of a
    /// difference of a chunk, 256 by default, from 0 to 65,536. Below it, the
    /// gain does not cover the cost. Scope <c>distribution</c>, server only.
    /// </summary>
    public const string DiffCompressionThreshold = "networkvoxel.diffCompressionThreshold";

    /// <summary>
    /// The farthest, in blocks, from the position of the entity of a player
    /// to the center of a cell, at which a server accepts a block request of
    /// the player on the cell, 8 by default, from 1 to 64. Scope
    /// <c>distribution</c>, server only.
    /// </summary>
    public const string Reach = "networkvoxel.reach";

    /// <summary>
    /// The block requests a server accepts from one client each second, 20
    /// by default, from 1 to 1,000, in bursts of twice as many; a request
    /// above it is refused, and the client told. Scope <c>distribution</c>,
    /// server only.
    /// </summary>
    public const string RequestRate = "networkvoxel.requestRate";
}
