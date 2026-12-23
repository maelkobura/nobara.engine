// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Sockets;

namespace Nobara.Cli.Testing;

/// <summary>Chooses the ports of a run: free now over UDP and TCP on the loopback.</summary>
internal static class FreePorts
{
    // Windows gives the ports in order, and reserves blocks of hundreds of them for TCP alone: the search has to be
    // able to walk through several blocks.
    private const int DefaultAttempts = 4096;

    /// <summary>Chooses a different port for each name.</summary>
    /// <param name="names">The names of the ports.</param>
    /// <param name="holdTcp">Holds a port over TCP, or gives <see langword="null"/> when it cannot; a test replaces it.</param>
    /// <param name="attempts">How many ports to try for each name.</param>
    /// <returns>The port of each name, or <see langword="null"/> when none was found for one of them.</returns>
    public static Dictionary<string, int>? Choose(IReadOnlyList<string> names, Func<int, Socket?>? holdTcp = null, int attempts = DefaultAttempts)
    {
        holdTcp ??= HoldTcp;
        var ports = new Dictionary<string, int>(StringComparer.Ordinal);

        // All held until each is chosen: the ports differ, and a port refused over TCP is not given again.
        var held = new List<Socket>();
        try
        {
            foreach (string name in names)
            {
                for (int attempt = 0; attempt < attempts && !ports.ContainsKey(name); attempt++)
                {
                    if (Hold(0, SocketType.Dgram, ProtocolType.Udp) is not { } udp)
                    {
                        return null;
                    }

                    held.Add(udp);
                    int port = ((IPEndPoint)udp.LocalEndPoint!).Port;
                    if (holdTcp(port) is { } tcp)
                    {
                        held.Add(tcp);
                        ports[name] = port;
                    }
                }

                if (!ports.ContainsKey(name))
                {
                    return null;
                }
            }
        }
        finally
        {
            foreach (Socket socket in held)
            {
                socket.Dispose();
            }
        }

        return ports;
    }

    private static Socket? HoldTcp(int port) => Hold(port, SocketType.Stream, ProtocolType.Tcp);

    private static Socket? Hold(int port, SocketType type, ProtocolType protocol)
    {
        Socket? socket = null;
        try
        {
            socket = new Socket(AddressFamily.InterNetwork, type, protocol);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return socket;
        }
        catch (SocketException)
        {
            socket?.Dispose();
            return null;
        }
    }
}
