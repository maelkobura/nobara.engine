// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Items;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

public sealed class RegistryTableTests
{
    [Fact]
    public void Sends_the_block_states_and_the_items_of_the_server()
    {
        using Pair pair = Pair.Udp(configure: h => h.WithRegistries = true, configureClient: h => h.WithRegistries = true);

        SessionTable states = Table(pair.Client.Network, pair.ClientConnection!, "blocks.states");
        SessionTable items = Table(pair.Client.Network, pair.ClientConnection!, "items.types");
        IBlockRegistry blocks = pair.Server.Probe.Context.Resolve<IBlockRegistry>();
        Assert.Equal(blocks.StateCount, states.Count);
        Assert.Equal(blocks.Describe(0), states.GetIdentifier(0));
        Assert.Equal(0, states.ToLocal(0));
        Assert.Equal(pair.Server.Probe.Context.Resolve<IItemRegistry>().Items.Count, items.Count);
    }

    private static SessionTable Table(INetwork network, NetworkConnection connection, string name) =>
        network.SessionTables.Registrations.Single(r => r.Name == name).GetTable(connection)!;
}
