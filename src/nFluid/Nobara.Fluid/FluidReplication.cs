// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;
using Nobara.Network.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The only way from nFluid to nNetwork.Voxel, its optional dependency: the
/// updates that bring the changes of the layer of a server to the clients that
/// hold the chunks. The records of the chunks and the differences of their
/// blocks carry the layer without it.
/// </summary>
[UsesOptionalDependency(FluidInspection.NetworkModuleId)]
[UsesOptionalDependency(ModuleId)]
internal sealed partial class FluidReplication : IDisposable
{
    /// <summary>The identifier of nNetwork.Voxel.</summary>
    public const string ModuleId = "nobara.network.voxel";

    /// <summary>The name of the updates of the cells.</summary>
    public const string UpdatesName = "fluid.cells";

    /// <summary>The name of the message that gives the fluids that the indices of the updates stand for.</summary>
    public const string NamesName = "fluid.names";

    /// <summary>The longest message of names: each has 256 bytes at most, and its length.</summary>
    public const int MaxNamesSize = 1 + (IFluidRegistry.MaxFluids * (2 + 256));

    private readonly Sender? _sender;
    private readonly Receiver? _receiver;

    private FluidReplication(ModuleContext context, FluidLayer layer, FluidRegistry fluids)
    {
        INetwork network = context.Resolve<INetwork>();
        INetworkChunks chunks = context.Resolve<INetworkChunks>();

        // On the channel of the updates, so that the names come before the cells that use them.
        ByteMessageType names = network.DeclareBytes(NamesName, NetworkChannel.Chunks, MessageDirection.ServerToClient, MaxNamesSize);
        if (context.Side == Side.Server)
        {
            _sender = new Sender(context, network, names, layer, fluids);
            _sender.Updates = chunks.AddUpdates(context, UpdatesName, _sender);
        }
        else
        {
            _receiver = new Receiver(context, network, names, layer, fluids);
            chunks.AddUpdates(context, UpdatesName, _receiver);
        }
    }

    /// <summary>Gets the number of chunks whose sent cells a server remembers.</summary>
    public int Tracked => _sender?.Tracked ?? 0;

    /// <summary>Gets the number of chunks that some client of a server waits for, by lack of budget.</summary>
    public int Deferred => _sender?.Deferred ?? 0;

    /// <summary>Gets the number of cells that hold a provisional block, on a client.</summary>
    public int CoveredCells => _receiver?.CoveredCells ?? 0;

    /// <summary>Declares the messages. Call it during initialization, only when nNetwork.Voxel is active.</summary>
    /// <returns>What to dispose to stop.</returns>
    public static FluidReplication Create(ModuleContext context, FluidLayer layer, FluidRegistry fluids) => new(context, layer, fluids);

    /// <inheritdoc/>
    public void Dispose()
    {
        _sender?.Dispose();
        _receiver?.Dispose();
    }
}
