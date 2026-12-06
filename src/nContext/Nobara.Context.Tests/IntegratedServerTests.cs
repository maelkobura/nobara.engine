// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context.Tests.Support;
using Nobara.Core;
using F = Nobara.Formats;

namespace Nobara.Context.Tests;

/// <summary>
/// What <see cref="IIntegratedServer"/> refuses. The path of a solo game, with
/// a server context and the memory transport, is tested with the network
/// module.
/// </summary>
public sealed class IntegratedServerTests : IDisposable
{
    private const string Boot = "state:example.boot";

    private readonly ContextHarness _harness = new() { ClientState = Boot, ServerState = Boot };
    private Probe _flow = null!;

    public void Dispose() => _harness.Dispose();

    private IIntegratedServer Server => _flow.Context.Resolve<IIntegratedServer>();

    private void Flow() =>
        _harness.Module("example.flow", [(Boot, F.Side.Unspecified)], p =>
        {
            _flow = p;
            p.OnInitialize = probe => probe.State(Boot);
        });

    [Fact]
    public void A_dedicated_server_cannot_start_an_integrated_server_and_is_not_one()
    {
        Flow();
        using Engine engine = _harness.Start(Side.Server);

        Assert.False(Server.IsIntegratedServer);
        Assert.False(Server.CanStart);
        Assert.Equal(IntegratedServerState.None, Server.State);
        Assert.Throws<NotSupportedException>(Server.Start);
        Assert.Throws<InvalidOperationException>(Server.Stop);
        Assert.Equal(IntegratedServerState.None, Server.State);
    }

    [Fact]
    public void A_client_can_start_one_and_stopping_none_does_nothing()
    {
        Flow();
        using Engine engine = _harness.Start(Side.Client);

        Assert.False(Server.IsIntegratedServer);
        Assert.True(Server.CanStart);
        Server.Stop();
        Assert.Equal(IntegratedServerState.None, Server.State);
        Assert.Null(Server.UnexpectedStop);
    }
}
