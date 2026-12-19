// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Nobara.Core;

namespace Nobara.Network;

/// <summary>The handshake of the connections, the players, the hooks of modules, and the session index tables.</summary>
internal sealed partial class NetworkService : INetworkPlayers, ISessionTables
{
    /// <summary>How long a side that refused waits before it closes, so that the other side reads the refusal.</summary>
    private const double RefusalGrace = 1.0;

    private readonly HandshakeReceiver _handshakeReceiver;
    private readonly List<NetworkPlayer> _players = [];
    private readonly List<SessionTableRegistration> _tables = [];
    private bool _encryption = true;
    private double _handshakeTimeout = 10;
    private string _playerName = "Player";
    private ServerIdentityKey? _identityKey;
    private Hook<IPlayerAuthenticator>? _authenticator;
    private Hook<IWorldEntryProvider>? _entryProvider;

    // In the order in which they were added; one removed keeps its place, since a handshake may be behind it.
    private readonly List<Hook<IPlayerEntryStep>> _entrySteps = [];

    private Hook<StrongBox<Guid>>? _worldId;
    private Hook<ICredentialsProvider>? _credentialsProvider;
    private Hook<IServerIdentityVerifier>? _identityVerifier;
    private bool _warnedUnverified;

    /// <summary>Gets or sets whether the world session of the server is active: players enter the world only then.</summary>
    public Func<bool> IsWorldOpen { get; set; } = () => true;

    /// <summary>A client finished receiving the session index tables of its connection.</summary>
    public Action<NetworkConnection>? ClientTablesReceived { get; set; }

    /// <summary>A client entered the world: its connection is <see cref="ConnectionState.Connected"/>.</summary>
    public Action<NetworkConnection>? ClientEntered { get; set; }

    /// <summary>The connection of a client closed, at any step.</summary>
    public Action<NetworkConnection>? ClientClosed { get; set; }

    /// <summary>A player who had entered the world left a server.</summary>
    public Action<NetworkPlayer, DisconnectReason>? PlayerLeft { get; set; }

    /// <summary>Gets the fingerprint of the identity key of the server, once loaded, for the tests.</summary>
    internal string? IdentityFingerprint => _identityKey?.Fingerprint;

    public INetworkPlayers Players => this;

    public ISessionTables SessionTables => this;

    IReadOnlyList<NetworkPlayer> INetworkPlayers.Players => _players;

    IReadOnlyList<SessionTableRegistration> ISessionTables.Registrations => _tables;

    public NetworkPlayer? Find(Guid uuid)
    {
        foreach (NetworkPlayer player in _players)
        {
            if (player.Identity.Uuid == uuid)
            {
                return player;
            }
        }

        return null;
    }

    public NetworkSubscription SetAuthenticator(ModuleContext module, IPlayerAuthenticator authenticator) =>
        SetHook(ref _authenticator, module, authenticator, server: true, "authenticates players");

    public NetworkSubscription SetWorldEntryProvider(ModuleContext module, IWorldEntryProvider provider) =>
        SetHook(ref _entryProvider, module, provider, server: true, "chooses where players enter the world");

    public NetworkSubscription AddEntryStep(ModuleContext module, IPlayerEntryStep step)
    {
        Hook<IPlayerEntryStep>? hook = null;
        SetHook(ref hook, module, step, server: true, "prepares the entry of players");
        _entrySteps.Add(hook!);
        return hook!;
    }

    public Guid WorldId => Active(_worldId)?.Value.Value ?? Guid.Empty;

    public NetworkSubscription SetWorldId(ModuleContext module, Guid worldId)
    {
        if (worldId == Guid.Empty)
        {
            throw new ArgumentException("The identity of a world is not the empty UUID.", nameof(worldId));
        }

        return SetHook(ref _worldId, module, new StrongBox<Guid>(worldId), server: true, "sets the identity of the world");
    }

    public NetworkSubscription SetCredentialsProvider(ModuleContext module, ICredentialsProvider provider) =>
        SetHook(ref _credentialsProvider, module, provider, server: false, "gives the credentials");

    public NetworkSubscription SetServerIdentityVerifier(ModuleContext module, IServerIdentityVerifier verifier) =>
        SetHook(ref _identityVerifier, module, verifier, server: false, "verifies the identity of servers");

    public SessionTableRegistration Register(ModuleContext module, string name, Func<IReadOnlyList<string>> identifiers)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(identifiers);
        if (Encoding.UTF8.GetByteCount(name) > Handshake.MaxNameBytes)
        {
            throw new ArgumentException($"The name of a session table is at most {Handshake.MaxNameBytes} bytes long.", nameof(name));
        }

        if (_connections.Count > 0)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' cannot register the session table '{name}' while connections exist: register it during initialization.");
        }

        foreach (SessionTableRegistration table in _tables)
        {
            if (!table.IsRevoked && table.Name == name)
            {
                throw new InvalidOperationException($"Module '{module.Module.Id}' cannot register the session table '{name}': module '{table.Module.Module.Id}' registered it already.");
            }
        }

        var registration = new SessionTableRegistration(module, name, identifiers, _tables.Count);
        _tables.Add(registration);
        return registration;
    }

    /// <summary>Reads the configuration of the handshake, at initialization.</summary>
    private void ConfigureHandshake()
    {
        _encryption = _context.Settings.GetBool(NetworkSettings.Encryption);
        _handshakeTimeout = _context.Settings.GetInt(NetworkSettings.HandshakeTimeout) / 1000.0;
        if (!_isServer)
        {
            _playerName = _context.Settings.GetString(NetworkSettings.PlayerName);
        }

        if (!_encryption)
        {
            _logger.Warning("Encryption is disabled by the distribution (network.encryption): packets travel in clear text, for development and local networks only.");
        }
    }

    /// <summary>Loads the identity key of the server, or creates it, before the first transport that encrypts listens.</summary>
    private void LoadIdentityKey()
    {
        if (_identityKey is not null)
        {
            return;
        }

        string path = _context.Settings.GetString(NetworkSettings.IdentityKey);
        if (path.Length == 0)
        {
            path = "network-identity.pem";
        }

        // A relative path is relative to the configuration folder, not to the working directory.
        path = Path.Combine(_context.Paths.Config, path);

        _identityKey = ServerIdentityKey.LoadOrCreate(path, message => _logger.Info(message));
        _logger.Info($"Identity key of the server: {_identityKey.Fingerprint}.");
    }

    /// <summary>Releases what the service holds beyond its connections: the identity key.</summary>
    public void Release()
    {
        _identityKey?.Dispose();
        _identityKey = null;
    }

    /// <summary>Closes every connection, handshakes included: the end of the world session of a server.</summary>
    public void CloseAll(DisconnectReason reason)
    {
        foreach (NetworkConnection connection in _connections.ToArray())
        {
            Disconnect(connection, reason);
        }
    }

    [HotPath]
    private static bool IsReceiving(NetworkConnection connection) =>
        connection.State is ConnectionState.Handshaking or ConnectionState.Connected && !connection.CutPending && !connection.Closing;

    private bool Encrypts(NetworkConnection connection) => _encryption && !connection.Binding.Transport.IsSecure;

    private double Deadline => _now + _handshakeTimeout;

    // ---- Start ----

    private void StartClientHandshake(NetworkConnection connection)
    {
        var state = new HandshakeState(HandshakeStep.ServerHello, Deadline);
        connection.Handshake = state;
        bool encrypt = Encrypts(connection);
        byte[] key = [];
        byte[] random = [];
        if (encrypt)
        {
            state.Ephemeral = PacketCipher.CreateEphemeral();
            key = PacketCipher.ExportPublicKey(state.Ephemeral);
            random = RandomNumberGenerator.GetBytes(Handshake.RandomSize);
        }

        state.ClientRandom = random;
        state.ClientHello = Handshake.WriteHello(encrypt, key, random);
        SendRecord(connection, Handshake.Hello, state.ClientHello);
    }

    private void StartServerHandshake(NetworkConnection connection) =>
        connection.Handshake = new HandshakeState(HandshakeStep.Hello, Deadline);

    // ---- Receipt ----

    /// <summary>Handles a record of the handshake, or of a module before the handshake ended.</summary>
    private delegate void HandshakeReceiver(NetworkConnection connection, NetworkChannel channel, uint id, ReadOnlySpan<byte> payload, bool malformed);

    /// <summary>Handles a record while the handshake runs, or a record of the handshake once it ended.</summary>
    private void ReceiveDuringHandshake(NetworkConnection connection, NetworkChannel channel, uint id, ReadOnlySpan<byte> payload, bool malformed)
    {
        if (malformed)
        {
            Refuse(connection, RefusalReason.Malformed, string.Empty, "A packet of the handshake could not be read.");
            return;
        }

        HandshakeState? state = connection.Handshake;
        if (connection.State == ConnectionState.Connected && Handshake.IsAfterHandshake(id))
        {
            ReceiveOpening(connection, channel, id, payload);
            return;
        }

        if (state is null || connection.State == ConnectionState.Connected)
        {
            // After the handshake, its records are not expected; before it ends, messages of modules are not.
            if (_isServer)
            {
                Reject(connection, channel, null, id, Rejection.OutOfHandshake);
            }

            return;
        }

        if (!Handshake.IsReserved(id))
        {
            if (_isServer)
            {
                Reject(connection, channel, null, id, Rejection.OutOfHandshake);
            }

            return;
        }

        if (channel != NetworkChannel.Messages)
        {
            Refuse(connection, RefusalReason.Malformed, string.Empty, $"A record of the handshake came on the channel {channel}.");
            return;
        }

        if (id == Handshake.Refused)
        {
            ReceiveRefusal(connection, payload);
            return;
        }

        bool handled = _isServer ? ReceiveOnServer(connection, state, id, payload) : ReceiveOnClient(connection, state, id, payload);
        if (!handled && IsReceiving(connection))
        {
            Refuse(connection, RefusalReason.Malformed, state.Step.ToString(), $"A record of the handshake was malformed or came at the wrong step ({state.Step}).");
        }
    }

    private bool ReceiveOnServer(NetworkConnection connection, HandshakeState state, uint id, ReadOnlySpan<byte> payload)
    {
        if (id == Handshake.Hello && state.Step == HandshakeStep.Hello)
        {
            if (!Handshake.ReadHello(payload, out byte version, out bool encrypt, out byte[] key, out byte[] random))
            {
                return false;
            }

            state.ClientHello = payload.ToArray();
            state.ClientRandom = random;
            ReceiveHello(connection, state, version, encrypt, key);
            return true;
        }

        if (id == Handshake.Authenticate && state.Step == HandshakeStep.Authenticate && state.Credentials is null)
        {
            if (!Handshake.ReadAuthenticate(payload, out string playerName, out byte[] credentials))
            {
                return false;
            }

            state.PlayerName = playerName;
            state.Credentials = credentials;
            StartAuthentication(connection, state);
            return true;
        }

        if (id == Handshake.Manifest && state.Step == HandshakeStep.Authenticate && state.Modules is null)
        {
            if (!Handshake.ReadManifest(payload, out List<ModuleFingerprint> modules))
            {
                return false;
            }

            state.Modules = modules;
            StartAuthentication(connection, state);
            return true;
        }

        if (id == Handshake.Ready && state.Step == HandshakeStep.Ready)
        {
            if (payload.Length != 0)
            {
                return false;
            }

            state.Enter(HandshakeStep.World, Deadline);
            TryEnterWorld(connection, state);
            return true;
        }

        if (id == Handshake.ContentList && state.Step == HandshakeStep.Content)
        {
            if (!Handshake.ReadContentList(payload, out string module, out bool last, state.ContentList, Compatibility.MaxResources) || module != state.ContentModule)
            {
                return false;
            }

            if (last)
            {
                Refusal refusal = Compatibility.CompareResources(module, Compatibility.ListResources(_context, module), state.ContentList);
                Refuse(connection, refusal);
            }

            return true;
        }

        return false;
    }

    private bool ReceiveOnClient(NetworkConnection connection, HandshakeState state, uint id, ReadOnlySpan<byte> payload)
    {
        if (id == Handshake.ServerHello && state.Step == HandshakeStep.ServerHello)
        {
            if (!Handshake.ReadServerHello(payload, out byte version, out bool encrypt, out byte[] key, out byte[] random, out byte[] identityKey, out byte[] signature))
            {
                return false;
            }

            ReceiveServerHello(connection, state, version, encrypt, key, random, identityKey, signature);
            return true;
        }

        if (id == Handshake.ContentQuery && state.Step == HandshakeStep.Tables)
        {
            if (!Handshake.ReadContentQuery(payload, out string module))
            {
                return false;
            }

            foreach (byte[] record in Handshake.WriteContentList(module, Compatibility.ListResources(_context, module)))
            {
                SendRecord(connection, Handshake.ContentList, record);
            }

            return true;
        }

        if (id == Handshake.TableChunk && state.Step == HandshakeStep.Tables)
        {
            return Handshake.ReadTable(payload, state.Tables, Handshake.MaxTables);
        }

        if (id == Handshake.TablesDone && state.Step == HandshakeStep.Tables)
        {
            if (!Handshake.ReadTablesDone(payload, out int count))
            {
                return false;
            }

            ReceiveTables(connection, state, count);
            return true;
        }

        if (id == Handshake.WorldEntry && state.Step == HandshakeStep.WorldEntry)
        {
            if (!Handshake.ReadWorldEntry(payload, out PlayerIdentity identity, out WorldEntry entry, out Guid worldId))
            {
                return false;
            }

            connection.WorldId = worldId;
            Enter(connection, identity, entry);
            return true;
        }

        return false;
    }

    private void ReceiveRefusal(NetworkConnection connection, ReadOnlySpan<byte> payload)
    {
        if (!Handshake.ReadRefused(payload, out RefusalReason reason, out string subject, out string message))
        {
            reason = RefusalReason.Malformed;
            subject = string.Empty;
            message = "The other side refused the connection with a refusal that could not be read.";
        }

        connection.Refusal = new ConnectionRefusal(reason, subject, message, byPeer: true);
        if (connection.Bot is null)
        {
            _logger.Warning($"{connection} was refused by the other side: {connection.Refusal}.");
        }

        Disconnect(connection, DisconnectReason.Refused);
    }

    // ---- Steps of the server ----

    private void ReceiveHello(NetworkConnection connection, HandshakeState state, byte version, bool encrypt, byte[] clientKey)
    {
        if (version != Handshake.ProtocolVersion)
        {
            Refuse(connection, RefusalReason.ProtocolMismatch, string.Empty, $"The client speaks version {version} of the handshake; the server speaks version {Handshake.ProtocolVersion}.");
            return;
        }

        if (encrypt != Encrypts(connection))
        {
            Refuse(connection, RefusalReason.EncryptionMismatch, string.Empty, encrypt
                ? "The client encrypts, but the distribution of the server disables encryption."
                : "The server encrypts, but the distribution of the client disables encryption.");
            return;
        }

        if (!encrypt)
        {
            SendRecord(connection, Handshake.ServerHello, Handshake.WriteServerHello(false, [], [], [], []));
            state.Enter(HandshakeStep.Authenticate, Deadline);
            return;
        }

        using ECDiffieHellman ephemeral = PacketCipher.CreateEphemeral();
        byte[]? secret = PacketCipher.DeriveSecret(ephemeral, clientKey);
        if (_identityKey is null)
        {
            throw new InvalidOperationException("The identity key of the server is loaded when a transport that encrypts listens.");
        }

        if (secret is null)
        {
            Refuse(connection, RefusalReason.Malformed, string.Empty, "The key of the client is not a valid P-256 key.");
            return;
        }

        byte[] serverKey = PacketCipher.ExportPublicKey(ephemeral);
        byte[] serverRandom = RandomNumberGenerator.GetBytes(Handshake.RandomSize);
        byte[] transcript = Handshake.Transcript(state.ClientHello, serverKey, serverRandom, _identityKey.PublicKey);
        byte[] signature = _identityKey.Sign(transcript);
        SendRecord(connection, Handshake.ServerHello, Handshake.WriteServerHello(true, serverKey, serverRandom, _identityKey.PublicKey, signature));
        connection.Cipher = PacketCipher.Create(secret, state.ClientRandom, serverRandom, isServer: true);
        CryptographicOperations.ZeroMemory(secret);
        state.Enter(HandshakeStep.Authenticate, Deadline);
    }

    private void StartAuthentication(NetworkConnection connection, HandshakeState state)
    {
        if (state.Credentials is not { } credentials || state.Modules is null)
        {
            return;
        }

        state.Enter(HandshakeStep.Authentication, Deadline);
        string playerName = state.PlayerName;
        if (Active(_authenticator) is not { } hook)
        {
            AcceptOffline(connection, state, playerName);
            return;
        }

        RunHook(connection, hook.Module, token => hook.Value.AuthenticateAsync(connection, playerName, credentials, token), result =>
        {
            if (!result.IsAccepted)
            {
                Refuse(connection, RefusalReason.AuthenticationFailed, string.Empty, result.Message.Length > 0 ? result.Message : "The server refused the credentials.");
                return;
            }

            if (!result.Identity.IsValid)
            {
                FailHook(connection, hook.Module, new InvalidOperationException($"The authentication module '{hook.Module.Module.Id}' accepted a player with an invalid identity: the UUID is not empty, and the name has 1 to {PlayerIdentity.MaxNameLength} characters."));
                return;
            }

            Authenticated(connection, state, result.Identity);
        });
    }

    private void AcceptOffline(NetworkConnection connection, HandshakeState state, string playerName)
    {
        if (OfflineIdentity.Validate(playerName) is { } reason)
        {
            Refuse(connection, RefusalReason.AuthenticationFailed, string.Empty, reason);
            return;
        }

        var identity = new PlayerIdentity(OfflineIdentity.DeriveUuid(playerName), playerName);
        _logger.Warning($"{connection} enters offline as {identity}: no module authenticates players, so anyone may take any name, and the data of its player. For development, tests, and local networks only.");
        Authenticated(connection, state, identity);
    }

    private void Authenticated(NetworkConnection connection, HandshakeState state, PlayerIdentity identity)
    {
        state.Identity = identity;
        Refusal? refusal = Compatibility.Compare(Compatibility.Describe(_context), state.Modules!, out string? differentContent);
        if (refusal is { } refused)
        {
            Refuse(connection, refused);
            return;
        }

        if (differentContent is not null)
        {
            state.ContentModule = differentContent;
            state.Enter(HandshakeStep.Content, Deadline);
            SendRecord(connection, Handshake.ContentQuery, Handshake.WriteContentQuery(differentContent));
            return;
        }

        SendTables(connection, state);
    }

    private void SendTables(NetworkConnection connection, HandshakeState state)
    {
        var tables = new SessionTable?[_tables.Count];
        var records = new List<byte[]>();
        int count = 0;
        foreach (SessionTableRegistration registration in _tables)
        {
            if (registration.IsRevoked)
            {
                continue;
            }

            string[] identifiers;
            try
            {
                identifiers = SessionTable.Snapshot(registration);
            }
            catch (Exception exception)
            {
                FailHook(connection, registration.Module, exception);
                return;
            }

            tables[registration.Index] = SessionTable.ForServer(registration.Name, identifiers);
            records.AddRange(Handshake.WriteTable(registration.Name, identifiers));
            count++;
        }

        foreach (byte[] record in records)
        {
            SendRecord(connection, Handshake.TableChunk, record);
        }

        SendRecord(connection, Handshake.TablesDone, Handshake.WriteTablesDone(count));
        connection.Tables = tables;
        state.Enter(HandshakeStep.Ready, Deadline);
    }

    /// <summary>Lets a waiting client enter the world once the world session of the server is active.</summary>
    private void TryEnterWorld(NetworkConnection connection, HandshakeState state)
    {
        if (state.Step != HandshakeStep.World || !IsWorldOpen())
        {
            return;
        }

        state.Enter(HandshakeStep.WorldEntry, Deadline);
        PrepareEntry(connection, state.Identity, 0, null);
    }

    /// <summary>Runs the entry steps from one of them, one after another, then places the player.</summary>
    private void PrepareEntry(NetworkConnection connection, PlayerIdentity identity, int step, WorldEntry? known)
    {
        while (step < _entrySteps.Count && _entrySteps[step].IsRevoked)
        {
            step++;
        }

        if (step < _entrySteps.Count)
        {
            Hook<IPlayerEntryStep> current = _entrySteps[step];
            RunHook(connection, current.Module, token => current.Value.PrepareAsync(connection, identity, token), prepared =>
            {
                if (prepared.Refusal is { } refusal)
                {
                    Refuse(connection, RefusalReason.HookFailed, current.Module.Module.Id, refusal);
                    return;
                }

                PrepareEntry(connection, identity, step + 1, known ?? prepared.Entry);
            });
            return;
        }

        if (known is { } place)
        {
            AdmitPlayer(connection, identity, place);
            return;
        }

        if (Active(_entryProvider) is not { } hook)
        {
            AdmitPlayer(connection, identity, new WorldEntry(default, default));
            return;
        }

        RunHook(connection, hook.Module, token => hook.Value.GetEntryAsync(connection, identity, token), entry => AdmitPlayer(connection, identity, entry));
    }

    private void AdmitPlayer(NetworkConnection connection, PlayerIdentity identity, WorldEntry entry)
    {
        // The same player connected again: the newest connection wins, so a player back from a cut does not wait for the old one to time out.
        if (Find(identity.Uuid) is { } previous)
        {
            _logger.Info($"{previous} connected again from {connection}; the previous connection closes.");
            Disconnect(previous.Connection, DisconnectReason.Replaced);
        }

        // Read now, not when the player started the handshake: the module may have set or removed it meanwhile.
        connection.WorldId = WorldId;
        SendRecord(connection, Handshake.WorldEntry, Handshake.WriteWorldEntry(identity, entry, connection.WorldId));
        Enter(connection, identity, entry);
    }

    // ---- Steps of the client ----

    private void ReceiveServerHello(NetworkConnection connection, HandshakeState state, byte version, bool encrypt, byte[] serverKey, byte[] serverRandom, byte[] identityKey, byte[] signature)
    {
        if (version != Handshake.ProtocolVersion)
        {
            Refuse(connection, RefusalReason.ProtocolMismatch, string.Empty, $"The server speaks version {version} of the handshake; the client speaks version {Handshake.ProtocolVersion}.");
            return;
        }

        if (encrypt != Encrypts(connection))
        {
            Refuse(connection, RefusalReason.EncryptionMismatch, string.Empty, "The client and the server do not agree on encryption: their distributions set network.encryption differently.");
            return;
        }

        if (!encrypt)
        {
            GetCredentials(connection, state);
            return;
        }

        byte[]? secret = PacketCipher.DeriveSecret(state.Ephemeral!, serverKey);
        state.Ephemeral!.Dispose();
        state.Ephemeral = null;
        if (secret is null)
        {
            Refuse(connection, RefusalReason.Malformed, string.Empty, "The key of the server is not a valid P-256 key.");
            return;
        }

        // The server encrypts from now on: a refusal of the client must be encrypted too, or the server drops it as forged.
        connection.Cipher = PacketCipher.Create(secret, state.ClientRandom, serverRandom, isServer: false);
        CryptographicOperations.ZeroMemory(secret);
        byte[] transcript = Handshake.Transcript(state.ClientHello, serverKey, serverRandom, identityKey);
        if (!ServerIdentityKey.Verify(identityKey, transcript, signature))
        {
            Refuse(connection, RefusalReason.ServerIdentityRejected, string.Empty, "The server could not prove that it holds its identity key.");
            return;
        }

        var identity = new ServerIdentity(identityKey, ServerIdentityKey.ComputeFingerprint(identityKey));
        connection.ServerIdentity = identity;
        if (connection.Bot is not null)
        {
            // A bot trusts the server it was started against: it tests the server, not its identity.
            GetCredentials(connection, state);
            return;
        }

        if (Active(_identityVerifier) is not { } hook)
        {
            if (!_warnedUnverified)
            {
                _warnedUnverified = true;
                _logger.Warning("No module verifies the identity of servers: connections are encrypted, but an attacker in the middle could read the credentials sent to a server.");
            }

            _logger.Info($"Server {connection.RemoteAddress} has the identity key {identity.Fingerprint}, not verified.");
            GetCredentials(connection, state);
            return;
        }

        state.Enter(HandshakeStep.ServerIdentity, Deadline);
        RunHook(connection, hook.Module, token => hook.Value.VerifyAsync(connection, identity, token), accepted =>
        {
            if (accepted)
            {
                GetCredentials(connection, state);
            }
            else
            {
                Refuse(connection, RefusalReason.ServerIdentityRejected, identity.Fingerprint, $"The module '{hook.Module.Module.Id}' does not trust the identity key of the server.");
            }
        });
    }

    private void GetCredentials(NetworkConnection connection, HandshakeState state)
    {
        state.Enter(HandshakeStep.Credentials, Deadline);

        // A bot connects in offline mode: its name is its identity.
        if (connection.Bot is not null || Active(_credentialsProvider) is not { } hook)
        {
            SendCredentials(connection, state, []);
            return;
        }

        RunHook(connection, hook.Module, token => hook.Value.GetCredentialsAsync(connection, token), credentials =>
        {
            if (credentials.Length > INetworkPlayers.MaxCredentialsSize)
            {
                FailHook(connection, hook.Module, new InvalidOperationException($"The module '{hook.Module.Module.Id}' gave {credentials.Length} bytes of credentials, more than {INetworkPlayers.MaxCredentialsSize}."));
                return;
            }

            SendCredentials(connection, state, credentials.ToArray());
        });
    }

    private void SendCredentials(NetworkConnection connection, HandshakeState state, byte[] credentials)
    {
        string playerName = connection.Bot?.Name ?? _playerName;
        if (Encoding.UTF8.GetByteCount(playerName) > Handshake.MaxNameBytes)
        {
            Refuse(connection, RefusalReason.AuthenticationFailed, string.Empty, $"The player name is longer than {Handshake.MaxNameBytes} bytes.");
            return;
        }

        SendRecord(connection, Handshake.Authenticate, Handshake.WriteAuthenticate(playerName, credentials));
        SendRecord(connection, Handshake.Manifest, Handshake.WriteManifest(Compatibility.Describe(_context)));
        state.Enter(HandshakeStep.Tables, Deadline);
    }

    private void ReceiveTables(NetworkConnection connection, HandshakeState state, int count)
    {
        if (count != state.Tables.Count || state.Tables.Values.Any(t => !t.IsComplete))
        {
            Refuse(connection, RefusalReason.Malformed, string.Empty, "The session index tables of the server arrived incomplete.");
            return;
        }

        var tables = new SessionTable?[_tables.Count];
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (SessionTableRegistration registration in _tables)
        {
            if (registration.IsRevoked)
            {
                continue;
            }

            if (!state.Tables.TryGetValue(registration.Name, out Handshake.TableReceipt? receipt))
            {
                Refuse(connection, RefusalReason.TableMismatch, registration.Name, $"The server sent no session table '{registration.Name}', which the client has.");
                return;
            }

            IReadOnlyList<string> local;
            try
            {
                local = SessionTable.Snapshot(registration);
            }
            catch (Exception exception)
            {
                FailHook(connection, registration.Module, exception);
                return;
            }

            string[] identifiers = receipt.Identifiers.ToArray();
            if (identifiers.Distinct(StringComparer.Ordinal).Count() != identifiers.Length)
            {
                Refuse(connection, RefusalReason.TableMismatch, registration.Name, $"The session table '{registration.Name}' of the server has an entry twice.");
                return;
            }

            SessionTable table = SessionTable.ForClient(registration.Name, identifiers, local, out string? unknown);
            if (unknown is not null)
            {
                Refuse(connection, RefusalReason.TableMismatch, registration.Name, $"The entry '{unknown}' of the session table '{registration.Name}' of the server is unknown to the client.");
                return;
            }

            tables[registration.Index] = table;
            used.Add(registration.Name);
        }

        foreach (string name in state.Tables.Keys)
        {
            if (!used.Contains(name))
            {
                Refuse(connection, RefusalReason.TableMismatch, name, $"The server sent a session table '{name}', which the client does not have.");
                return;
            }
        }

        connection.Tables = tables;
        state.Tables.Clear();
        state.Enter(HandshakeStep.WorldEntry, Deadline);
        SendRecord(connection, Handshake.Ready, []);
        if (connection.Bot is null)
        {
            ClientTablesReceived?.Invoke(connection);
        }
    }

    // ---- Both sides ----

    /// <summary>Ends the handshake: the player is in the world, and messages of modules flow.</summary>
    private void Enter(NetworkConnection connection, PlayerIdentity identity, WorldEntry entry)
    {
        var player = new NetworkPlayer(identity, connection, entry);
        connection.Handshake?.Dispose();
        connection.Handshake = null;
        connection.Player = player;
        connection.State = ConnectionState.Connected;
        if (connection.Bot is { } bot)
        {
            // The modules of the context never hear of a bot: it has no world to enter.
            BotService.OnEntered(bot);
            return;
        }

        _players.Add(player);
        _logger.Info(_isServer
            ? $"{player} entered the world in {entry.Dimension} at {entry.Position}."
            : $"Entered the world of {connection.RemoteAddress} as {identity}, in {entry.Dimension} at {entry.Position}.");
        if (_isServer)
        {
            // Before the handlers of connections, so that they find the area of the player, its cells entered.
            _areas.Create(player);
        }

        RaiseConnectionChanged(connection);
        if (!_isServer)
        {
            ClientEntered?.Invoke(connection);
        }
    }

    /// <summary>Moves the handshakes on: the work of modules that completed, the server waiting for its world, the deadlines, and the refusals whose grace ended.</summary>
    private void AdvanceHandshakes()
    {
        AdvanceHandshakes(_connections);
        AdvanceHandshakes(_botConnections);
    }

    /// <summary>Moves the handshakes of a list of connections on; a connection that closes leaves the list.</summary>
    private void AdvanceHandshakes(List<NetworkConnection> connections)
    {
        for (int i = connections.Count - 1; i >= 0; i--)
        {
            if (i >= connections.Count)
            {
                continue;
            }

            NetworkConnection connection = connections[i];
            if (connection.Closing)
            {
                if (_now >= connection.CloseTime)
                {
                    Disconnect(connection, DisconnectReason.Refused);
                }

                continue;
            }

            if (connection.Handshake is not { } state)
            {
                continue;
            }

            if (state.Pending is { } pending)
            {
                // Cleared first: the work that completes may start the next one.
                state.Pending = null;
                if (!pending())
                {
                    state.Pending = pending;
                }
            }

            if (connection.Closing || connection.Handshake is null)
            {
                continue;
            }

            if (_isServer && state.Step == HandshakeStep.World)
            {
                TryEnterWorld(connection, state);
                if (connection.Handshake is null || connection.Closing)
                {
                    continue;
                }
            }

            if (_now > state.Deadline)
            {
                Refuse(connection, RefusalReason.Timeout, state.Step.ToString(), $"The step {state.Step} of the handshake took longer than network.handshakeTimeout.");
            }
        }
    }

    private void Refuse(NetworkConnection connection, Refusal refusal) => Refuse(connection, refusal.Reason, refusal.Subject, refusal.Message);

    /// <summary>Refuses a connection: the other side receives the reason, and the connection closes after a grace period.</summary>
    private void Refuse(NetworkConnection connection, RefusalReason reason, string subject, string message)
    {
        if (connection.State == ConnectionState.Disconnected || connection.Closing)
        {
            return;
        }

        connection.Refusal = new ConnectionRefusal(reason, subject, message, byPeer: false);
        if (connection.Bot is null)
        {
            _logger.Warning($"{connection} refused: {connection.Refusal}.");
        }
        connection.Handshake?.Cancel();
        SendRecord(connection, Handshake.Refused, Handshake.WriteRefused(reason, subject, message));
        connection.Closing = true;
        connection.CloseTime = _now + RefusalGrace;
    }

    /// <summary>Sends a record of the handshake at once, in a packet of its own, encrypted once the keys are exchanged.</summary>
    private void SendRecord(NetworkConnection connection, uint id, byte[] payload)
    {
        byte[] packet = new byte[Outbox.RecordSize(payload.Length)];
        var outbox = new Outbox();
        outbox.Append(id, payload, packet.Length);
        if (!SendPacket(connection, NetworkChannel.Messages, outbox.GetPacket(0)))
        {
            _logger.Debug($"A record of the handshake could not be sent to {connection}.");
        }

        connection.Binding.Transport.Flush();
    }

    /// <summary>Calls a module that takes part in the handshake, and continues once its work completes.</summary>
    private void RunHook<T>(NetworkConnection connection, ModuleContext module, Func<CancellationToken, ValueTask<T>> start, Action<T> completed)
    {
        HandshakeState state = connection.Handshake!;
        if (!module.IsModuleActive(module.Module.Id))
        {
            Refuse(connection, RefusalReason.HookFailed, module.Module.Id, $"The module '{module.Module.Id}' that takes part in the handshake is disabled.");
            return;
        }

        ValueTask<T> work;
        SynchronizationContext? previous = SynchronizationContext.Current;
        try
        {
            // An await of the module resumes on the loop thread, and its exceptions are charged to it.
            SynchronizationContext.SetSynchronizationContext(module.SynchronizationContext);
            work = start(state.Cancellation);
        }
        catch (Exception exception)
        {
            FailHook(connection, module, exception);
            return;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        if (work.IsCompleted)
        {
            Finish(work);
            return;
        }

        Task<T> task = work.AsTask();
        state.Pending = () =>
        {
            if (!task.IsCompleted)
            {
                return false;
            }

            Finish(new ValueTask<T>(task));
            return true;
        };

        void Finish(ValueTask<T> done)
        {
            T result;
            try
            {
                result = done.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (state.Cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                FailHook(connection, module, exception);
                return;
            }

            if (connection.Handshake == state && !connection.Closing)
            {
                completed(result);
            }
        }
    }

    /// <summary>Refuses the connection for a failure of a module, then charges the failure to the module, under its error policy.</summary>
    private void FailHook(NetworkConnection connection, ModuleContext module, Exception exception)
    {
        Refuse(connection, RefusalReason.HookFailed, module.Module.Id, $"The module '{module.Module.Id}' failed during the handshake: {exception.Message}");
        module.ReportFault(exception);
    }

    private static Hook<T>? Active<T>(Hook<T>? hook)
        where T : class => hook is { IsRevoked: false } ? hook : null;

    private NetworkSubscription SetHook<T>(ref Hook<T>? slot, ModuleContext module, T value, bool server, string role)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(value);
        if (server != _isServer)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' cannot set the module that {role}: it is set on {(server ? "a server" : "a client")} only.");
        }

        if (slot is { IsRevoked: false } current)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' cannot set the module that {role}: module '{current.Module.Module.Id}' does already.");
        }

        var hook = new Hook<T>(module, value);
        slot = hook;
        return hook;
    }

    /// <summary>A module that takes part in the handshake.</summary>
    private sealed class Hook<T>(ModuleContext module, T value) : NetworkSubscription
        where T : class
    {
        public ModuleContext Module { get; } = module;

        public T Value { get; } = value;

        private protected override void OnRevoke()
        {
        }
    }
}
