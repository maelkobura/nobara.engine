// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Game;
using Nobara.Network;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The only place where nFluid uses nNetwork, its optional dependency: the
/// fluids run on the server while the debug window is on the client, so the
/// window asks for a report, and a server in development mode answers. Nothing
/// is computed nor sent while no window asks.
/// </summary>
[UsesOptionalDependency(NetworkModuleId)]
internal sealed class FluidInspection : IDisposable
{
    /// <summary>The identifier of nNetwork.</summary>
    public const string NetworkModuleId = "nobara.network";

    private const string AskName = "fluid.inspect";
    private const string ReportName = "fluid.report";

    private readonly INetwork _network;
    private readonly ByteMessageType _ask;
    private readonly ByteMessageType _report;
    private readonly NetworkSubscription _subscription;

    private FluidInspection(ModuleContext context, INetwork network, FluidSimulation simulation)
    {
        // Both sides declare the messages whatever their mode: their tables must agree.
        _network = network;
        _ask = network.DeclareBytes(AskName, NetworkChannel.Messages, MessageDirection.ClientToServer, 1, new MessageRate(8, 8));
        _report = network.DeclareBytes(ReportName, NetworkChannel.Messages, MessageDirection.ServerToClient, FluidReport.MaximumSize);
        if (context.Side == Side.Client)
        {
            _subscription = network.Subscribe(context, _report, (_, payload) => Last = FluidReport.Read(payload) ?? Last);
            return;
        }

        IVoxelWorlds worlds = context.Resolve<IVoxelWorlds>();
        LoopAccess access = context.Jobs.DeclareLoopAccess("inspection of nFluid", [worlds.ChunkAccess], []);
        _subscription = network.Subscribe(context, _ask, (sender, payload) =>
        {
            if (!context.DevelopmentMode) return;
            Grid? grid = null;
            BlockCoordinate center = default;
            if (network.Areas.TryGet(sender, out InterestArea? area) && worlds.TryGetTerrain(area.Dimension, out grid)) center = VoxelCoordinates.ToBlock(area.Position);
            using LoopAccessScope scope = access.Enter();
            network.Send(sender, _report, simulation.Report(grid, center, withCells: payload is [not 0]).ToBytes());
        });
    }

    /// <summary>Gets the last report that the server sent, or <see langword="null"/> before the first one.</summary>
    public FluidReport? Last { get; private set; }

    /// <summary>Declares the messages. Call it during initialization, only when nNetwork is active.</summary>
    /// <returns>The inspection, or <see langword="null"/> without the service of nNetwork.</returns>
    public static FluidInspection? Create(ModuleContext context, FluidSimulation simulation) =>
        context.TryResolve(out INetwork? network) ? new FluidInspection(context, network, simulation) : null;

    /// <summary>Asks the server for a report, which comes some ticks later.</summary>
    /// <param name="cells">Whether the report holds the cells around the player.</param>
    /// <returns><see langword="false"/> without a connection to a server; the last report is then forgotten.</returns>
    public bool Ask(bool cells)
    {
        if (_network.Connections is [{ State: ConnectionState.Connected } server, ..]) return _network.Send(server, _ask, [cells ? (byte)1 : (byte)0]);
        Last = null;
        return false;
    }

    /// <summary>Stops listening to the messages.</summary>
    public void Dispose() => _subscription.Dispose();
}
