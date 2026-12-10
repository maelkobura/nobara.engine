// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Network.Tests.Samples;

/// <summary>
/// The authentication of a fictional farming game, as the guide "Plug in an
/// authentication module" shows it: a cooperative lets in the farmers it
/// invited, each with a code, and every farmer enters the world at the farm.
/// </summary>
internal static class Cooperative
{
    /// <summary>Plugs the server side in; called when the module initializes.</summary>
    public static void PlugServer(ModuleContext context, IReadOnlyDictionary<string, PlayerIdentity> invitations)
    {
        INetworkPlayers players = context.Resolve<INetwork>().Players;
        players.SetAuthenticator(context, new InvitationCheck(invitations));
        players.SetWorldEntryProvider(context, new FarmGate());
    }

    /// <summary>Plugs the client side in; called when the module initializes.</summary>
    public static void PlugClient(ModuleContext context, string code, ICollection<string> knownServers)
    {
        INetworkPlayers players = context.Resolve<INetwork>().Players;
        players.SetCredentialsProvider(context, new Invitation(code));
        players.SetServerIdentityVerifier(context, new KnownServers(knownServers));
    }
}

/// <summary>Checks the code of an invitation on the server.</summary>
internal sealed class InvitationCheck(IReadOnlyDictionary<string, PlayerIdentity> invitations) : IPlayerAuthenticator
{
    public ValueTask<AuthenticationResult> AuthenticateAsync(NetworkConnection connection, string playerName, ReadOnlyMemory<byte> credentials, CancellationToken cancellation)
    {
        string code = Encoding.UTF8.GetString(credentials.Span);
        if (!invitations.TryGetValue(code, out PlayerIdentity farmer))
        {
            return ValueTask.FromResult(AuthenticationResult.Refuse("This invitation is unknown to the cooperative."));
        }

        // The invitation names the farmer, whatever name the client declared: its UUID keys the saved data of the farmer.
        return ValueTask.FromResult(AuthenticationResult.Accept(farmer));
    }
}

/// <summary>Places every farmer at the gate of the farm.</summary>
internal sealed class FarmGate : IWorldEntryProvider
{
    public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) =>
        ValueTask.FromResult(new WorldEntry(DimensionId.Default, new WorldPosition(0, 2, 0, new Vector3(8.5f, 1f, 8.5f))));
}

/// <summary>Sends the code of the invitation, on the client.</summary>
internal sealed class Invitation(string code) : ICredentialsProvider
{
    public ValueTask<ReadOnlyMemory<byte>> GetCredentialsAsync(NetworkConnection connection, CancellationToken cancellation) =>
        ValueTask.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(code));
}

/// <summary>Trusts the key a server shows the first time, then refuses any other key for it.</summary>
internal sealed class KnownServers(ICollection<string> known) : IServerIdentityVerifier
{
    public ValueTask<bool> VerifyAsync(NetworkConnection connection, ServerIdentity identity, CancellationToken cancellation)
    {
        string entry = connection.RemoteAddress + " " + identity.Fingerprint;
        if (known.Contains(entry))
        {
            return ValueTask.FromResult(true);
        }

        bool firstVisit = !known.Any(k => k.StartsWith(connection.RemoteAddress + " ", StringComparison.Ordinal));
        if (firstVisit)
        {
            known.Add(entry);
        }

        return ValueTask.FromResult(firstVisit);
    }
}
