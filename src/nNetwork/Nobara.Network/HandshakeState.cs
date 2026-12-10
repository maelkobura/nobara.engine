// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;

namespace Nobara.Network;

/// <summary>A step of the handshake, on the side that waits in it.</summary>
internal enum HandshakeStep
{
    /// <summary>Server: waits for the hello of the client.</summary>
    Hello,

    /// <summary>Client: waits for the hello of the server.</summary>
    ServerHello,

    /// <summary>Client: the module that verifies the identity of servers decides.</summary>
    ServerIdentity,

    /// <summary>Client: the module that gives the credentials prepares them.</summary>
    Credentials,

    /// <summary>Server: waits for the credentials and the modules of the client.</summary>
    Authenticate,

    /// <summary>Server: the authentication module decides.</summary>
    Authentication,

    /// <summary>Server: waits for the list of the resources of a module whose content differs.</summary>
    Content,

    /// <summary>Client: waits for the session index tables.</summary>
    Tables,

    /// <summary>Server: waits for the client to accept the session index tables.</summary>
    Ready,

    /// <summary>Server: waits for its world session to be active.</summary>
    World,

    /// <summary>Server: the module that places players chooses the entry; client: waits for it.</summary>
    WorldEntry,
}

/// <summary>What a connection keeps while its handshake runs.</summary>
internal sealed class HandshakeState : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();

    public HandshakeState(HandshakeStep step, double deadline)
    {
        Step = step;
        Deadline = deadline;
    }

    public HandshakeStep Step { get; private set; }

    /// <summary>Gets when the step times out, in seconds of the clock of the network.</summary>
    public double Deadline { get; private set; }

    public CancellationToken Cancellation => _cancellation.Token;

    /// <summary>Gets or sets the ephemeral key of this side, until the secret is derived.</summary>
    public ECDiffieHellman? Ephemeral { get; set; }

    /// <summary>Gets or sets the hello of the client, as sent: the client signs nothing, the server signs it.</summary>
    public byte[] ClientHello { get; set; } = [];

    public byte[] ClientRandom { get; set; } = [];

    /// <summary>Gets or sets the name the client declared, on a server.</summary>
    public string PlayerName { get; set; } = string.Empty;

    /// <summary>Gets or sets the credentials of the client, on a server.</summary>
    public byte[]? Credentials { get; set; }

    /// <summary>Gets or sets the modules of the client, on a server.</summary>
    public List<ModuleFingerprint>? Modules { get; set; }

    /// <summary>Gets or sets the identity the authentication gave, on a server.</summary>
    public PlayerIdentity Identity { get; set; }

    /// <summary>Gets or sets the module whose resources are compared one by one, on a server.</summary>
    public string? ContentModule { get; set; }

    /// <summary>Gets the resources the client listed for <see cref="ContentModule"/>.</summary>
    public List<ResourceFingerprint> ContentList { get; } = [];

    /// <summary>Gets the tables the client receives, by name.</summary>
    public Dictionary<string, Handshake.TableReceipt> Tables { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the work of a module that the handshake waits for: it returns <see langword="true"/> once it is done.</summary>
    public Func<bool>? Pending { get; set; }

    /// <summary>Moves to a step, with a new deadline.</summary>
    public void Enter(HandshakeStep step, double deadline)
    {
        Step = step;
        Deadline = deadline;
    }

    /// <summary>Cancels the work of modules that the handshake waits for.</summary>
    public void Cancel()
    {
        Pending = null;
        if (!_cancellation.IsCancellationRequested)
        {
            _cancellation.Cancel();
        }
    }

    public void Dispose()
    {
        Cancel();
        _cancellation.Dispose();
        Ephemeral?.Dispose();
        Ephemeral = null;
    }
}
