// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net.Sockets;
using Nobara.Cli.Testing;

namespace Nobara.Cli.Tests;

/// <summary>The ports that <c>nobara test</c> chooses for a run.</summary>
public sealed class FreePortsTests
{
    [Fact]
    public void Each_name_has_a_port_of_its_own()
    {
        Dictionary<string, int>? ports = FreePorts.Choose(["game", "query"]);

        Assert.NotNull(ports);
        Assert.Equal(2, ports.Values.Distinct().Count());
        Assert.All(ports.Values, port => Assert.InRange(port, 1, 65535));
    }

    [Fact]
    public void Goes_past_a_block_of_ports_reserved_over_tcp()
    {
        // A system may reserve hundreds of ports in a row over TCP, which it still gives over UDP.
        var refused = new HashSet<int>();
        Dictionary<string, int>? ports = FreePorts.Choose(["game"], port =>
            refused.Count < 300 ? Refuse(port) : new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp));

        Assert.NotNull(ports);
        Assert.Equal(300, refused.Count);
        Assert.DoesNotContain(ports["game"], refused);

        Socket? Refuse(int port)
        {
            Assert.True(refused.Add(port), $"port {port} was given twice");
            return null;
        }
    }

    [Fact]
    public void Gives_nothing_when_no_port_is_free()
    {
        Assert.Null(FreePorts.Choose(["game"], _ => null, attempts: 3));
    }
}
