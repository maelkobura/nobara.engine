// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Authentication.Tests.Samples;
using Nobara.Core.Logging;
using Nobara.Core.Tests.Support;
using Nobara.Network;
using Nobara.Network.MemoryTransport;
using Nobara.Network.Tests.Support;

namespace Nobara.Authentication.Tests;

/// <summary>
/// The module in engines that load it for real: a server and a client that
/// connect over UDP, and a client that hosts its server and connects in memory.
/// </summary>
public sealed class ConnectionTests : IDisposable
{
    private static readonly PlayerIdentity Ada = new("account:ada", "Ada");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nobara-authentication-tests", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables)
        {
            disposable.Dispose();
        }

        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void A_client_with_a_valid_token_enters_as_the_player_the_token_names()
    {
        TokenSecrets secrets = Secrets(1);
        Pair pair = Start(secrets, new TokenIssuer(secrets).Issue(Ada, TimeSpan.FromHours(1)));

        NetworkConnection client = Connect(pair);

        Assert.Equal(ConnectionState.Connected, client.State);
        Assert.Equal(Ada, client.Player!.Identity);
        Assert.Equal(Ada, pair.ServerConnection.Player!.Identity);
        Assert.Same(pair.ServerConnection.Player, pair.Server.Network.Players.Find("account:ada"));
        Assert.Contains(pair.Server.Log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("Accepted the token of 'account:ada'", StringComparison.Ordinal));
        Assert.DoesNotContain(pair.Server.Log.Entries, e => e.Message.Contains("no module authenticates", StringComparison.Ordinal));
    }

    [Fact]
    public void A_client_reads_its_token_from_the_token_file()
    {
        TokenSecrets secrets = Secrets(1);
        Pair pair = Start(secrets, token: null);
        string token = new TokenIssuer(secrets).Issue(Ada);
        Directory.CreateDirectory(Path.Combine(pair.Client.Root, "config"));
        File.WriteAllText(Path.Combine(pair.Client.Root, "config", AuthenticationSettings.DefaultTokenFile), token + "\n");

        NetworkConnection client = Connect(pair);

        Assert.Equal(ConnectionState.Connected, client.State);
        Assert.Equal(Ada, client.Player!.Identity);
    }

    [Fact]
    public void A_token_signed_by_a_secret_that_was_replaced_is_still_accepted()
    {
        TokenSecrets old = Secrets(1);
        string token = new TokenIssuer(old).Issue(Ada);
        TokenSecrets rotated = old.Rotate();
        Pair pair = Start(rotated, token);

        NetworkConnection client = Connect(pair);

        Assert.Equal(ConnectionState.Connected, client.State);
        Assert.Equal(Ada, client.Player!.Identity);
    }

    [Fact]
    public void A_token_signed_by_a_secret_that_was_dropped_is_refused()
    {
        TokenSecrets old = Secrets(1);
        string token = new TokenIssuer(old).Issue(Ada);
        Pair pair = Start(old.Rotate(previousToKeep: 0), token);

        NetworkConnection client = Connect(pair);

        AssertRefused(client, "signature");
    }

    [Fact]
    public void An_altered_token_is_refused_with_its_reason()
    {
        TokenSecrets secrets = Secrets(1);
        string token = new TokenIssuer(secrets).Issue(Ada);
        Pair pair = Start(secrets, token[..^1] + (token[^1] == 'A' ? 'B' : 'A'));

        NetworkConnection client = Connect(pair);

        AssertRefused(client, "The signature of the token is invalid.");
        Assert.Empty(pair.Server.Network.Players.Players);
    }

    [Fact]
    public void An_expired_token_is_refused_with_its_reason()
    {
        TokenSecrets secrets = Secrets(1);
        DateTimeOffset longAgo = DateTimeOffset.UtcNow.AddDays(-2);
        string token = new TokenIssuer(secrets).Issue(Ada, longAgo, longAgo.AddDays(1));
        Pair pair = Start(secrets, token);

        NetworkConnection client = Connect(pair);

        AssertRefused(client, "The token has expired.");
    }

    [Fact]
    public void A_client_without_a_token_is_refused_and_told_where_to_put_one()
    {
        Pair pair = Start(Secrets(1), token: null);

        NetworkConnection client = Connect(pair);

        AssertRefused(client, "The client sent no token.");
        Assert.Contains(pair.Client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(AuthenticationSettings.Token, StringComparison.Ordinal));
    }

    [Fact]
    public void A_server_without_a_secret_does_not_start_and_says_how_to_create_one()
    {
        var server = new NetworkHarness(Side.Server);
        _disposables.Add(server);
        string path = Path.Combine(_folder, "missing-secrets.txt");
        server.RealModules[AuthenticationModule.ModuleId] = typeof(AuthenticationModule);
        server.Setting(AuthenticationSettings.SecretFile, path);

        Exception error = Assert.ThrowsAny<Exception>(() => server.Start());

        string text = Flatten(error);
        Assert.Contains(path, text, StringComparison.Ordinal);
        Assert.Contains("nobara-auth init", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_server_with_an_unreadable_secret_file_does_not_start_and_does_not_quote_it()
    {
        var server = new NetworkHarness(Side.Server);
        _disposables.Add(server);
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "broken.txt");
        File.WriteAllText(path, "this-is-not-hexadecimal");
        server.RealModules[AuthenticationModule.ModuleId] = typeof(AuthenticationModule);
        server.Setting(AuthenticationSettings.SecretFile, path);

        Exception error = Assert.ThrowsAny<Exception>(() => server.Start());

        Assert.Contains("Line 1", Flatten(error), StringComparison.Ordinal);
        Assert.DoesNotContain("this-is-not-hexadecimal", Flatten(error), StringComparison.Ordinal);
    }

    [Fact]
    public void The_logs_hold_neither_a_secret_nor_a_token()
    {
        TokenSecrets secrets = Secrets(1);
        string good = new TokenIssuer(secrets).Issue(Ada);
        string altered = good[..^1] + (good[^1] == 'A' ? 'B' : 'A');
        string signature = good[(good.LastIndexOf('.') + 1)..];
        var forbidden = new List<string> { good, altered, signature, good[..good.LastIndexOf('.')] };
        forbidden.AddRange(secrets.All.Select(Convert.ToHexStringLower));
        forbidden.AddRange(secrets.All.Select(Convert.ToBase64String));

        // One connection that is accepted, then one that is refused, then the engines stop.
        Pair accepted = Start(secrets, good);
        Connect(accepted);
        accepted.Dispose();
        _disposables.Remove(accepted);
        Pair refused = Start(secrets, altered);
        Connect(refused);
        refused.Dispose();
        _disposables.Remove(refused);

        foreach (Pair pair in new[] { accepted, refused })
        {
            foreach (LogEntry entry in pair.Server.Log.Entries.Concat(pair.Client.Log.Entries))
            {
                string line = entry.ToString();
                foreach (string secret in forbidden)
                {
                    Assert.DoesNotContain(secret, line, StringComparison.Ordinal);
                }
            }
        }

        Assert.Contains(accepted.Server.Log.Entries, e => e.Source == AuthenticationModule.ModuleId);
        Assert.Contains(refused.Server.Log.Entries, e => e.Source == AuthenticationModule.ModuleId && e.Level == LogLevel.Warning);
    }

    [Fact]
    public void A_client_and_the_server_it_hosts_authenticate_in_memory()
    {
        TokenSecrets secrets = Secrets(1);
        string path = SaveSecrets(secrets);
        using NetworkHarness host = Host(path, new TokenIssuer(secrets).Issue(Ada));
        var driver = new IntegratedServerDriver(host.Engine, () => host.ContextControl);
        Assert.Equal(IntegratedServerNoticeKind.Started, driver.Create().Kind);

        NetworkConnection connection = host.Network.Connect(MemoryTransportModule.DefaultAddress, MemoryTransportModule.TransportName);
        driver.RunUntil(() => connection.State is ConnectionState.Connected or ConnectionState.Disconnected, "the handshake");

        Assert.Equal(ConnectionState.Connected, connection.State);
        Assert.Equal(Ada, connection.Player!.Identity);
        driver.Destroy();
    }

    [Fact]
    public void An_integrated_server_without_a_secret_fails_to_start_with_the_reason()
    {
        using NetworkHarness host = Host(Path.Combine(_folder, "none.txt"), token: null);
        var driver = new IntegratedServerDriver(host.Engine, () => host.ContextControl);

        IntegratedServerNotice notice = driver.Create();

        Assert.Equal(IntegratedServerNoticeKind.StartFailed, notice.Kind);
        Assert.Contains("nobara-auth init", notice.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_orchard_of_the_guide_issues_tokens_and_explains_refusals()
    {
        TokenSecrets secrets = Secrets(1);
        string picker = Orchard.IssuePickerToken(secrets, "7", "Rosa");
        string bot = Orchard.IssueBotToken(secrets, 3);
        var verifier = new TokenVerifier(secrets);
        Assert.Equal(new PlayerIdentity("picker:7", "Rosa"), verifier.Verify(picker).Identity);
        Assert.Equal(TimeSpan.FromHours(1), verifier.Verify(bot).ExpiresAt - verifier.Verify(bot).IssuedAt);
        Assert.StartsWith("Rosa until ", Orchard.WhoIs(secrets, picker), StringComparison.Ordinal);
        Assert.Equal("The token is malformed.", Orchard.WhoIs(secrets, "nbt1.oops"));

        // The player pastes a token that the server refuses; the guide shows how the game words it.
        Pair pair = Start(secrets, token: null);
        Orchard.UseToken(pair.Client.Probe.Context, picker[..^1] + (picker[^1] == 'A' ? 'B' : 'A'));
        NetworkConnection client = Connect(pair);

        Assert.Equal("The gate stays shut: The signature of the token is invalid.", Orchard.Explain(client));
    }

    private static void AssertRefused(NetworkConnection client, string text)
    {
        Assert.Equal(ConnectionState.Disconnected, client.State);
        Assert.Equal(DisconnectReason.Refused, client.DisconnectReason);
        Assert.Equal(RefusalReason.AuthenticationFailed, client.Refusal!.Reason);
        Assert.Contains(text, client.Refusal.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string Flatten(Exception error)
    {
        var text = new System.Text.StringBuilder();
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            text.AppendLine(e.Message);
        }

        return text.ToString();
    }

    private TokenSecrets Secrets(byte seed) => new([Enumerable.Repeat(seed, TokenSecrets.MinimumSize).ToArray()]);

    private string SaveSecrets(TokenSecrets secrets)
    {
        string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".txt");
        secrets.Save(path, overwrite: false);
        return path;
    }

    /// <summary>Starts a server that holds the secrets and a client that holds the token, without connecting them.</summary>
    private Pair Start(TokenSecrets secrets, string? token)
    {
        string path = SaveSecrets(secrets);
        var server = new NetworkHarness(Side.Server);
        var client = new NetworkHarness(Side.Client);
        server.RealModules[AuthenticationModule.ModuleId] = typeof(AuthenticationModule);
        client.RealModules[AuthenticationModule.ModuleId] = typeof(AuthenticationModule);
        server.Setting(AuthenticationSettings.SecretFile, path);
        if (token is not null)
        {
            client.Setting(AuthenticationSettings.Token, token);
        }

        var pair = new Pair(server, client);
        _disposables.Add(pair);
        server.Start();
        client.Start();
        return pair;
    }

    /// <summary>Connects the client of a pair over UDP and runs both until the handshake ends, one way or the other.</summary>
    private static NetworkConnection Connect(Pair pair)
    {
        string address = pair.Server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
        NetworkConnection connection = pair.Client.Network.Connect(address);
        pair.PumpUntil(() => connection.State is ConnectionState.Connected or ConnectionState.Disconnected);
        return connection;
    }

    /// <summary>A client that hosts an integrated server: both contexts load the module, and the token and the secret file are keys of the process.</summary>
    private NetworkHarness Host(string secretFile, string? token)
    {
        var harness = new NetworkHarness(Side.Client)
        {
            WithMemoryTransport = true,
            RealTime = true,
            Setup = p =>
            {
                if (p.Context.Side == Side.Server)
                {
                    p.Network.Listen(MemoryTransportModule.TransportName, MemoryTransportModule.DefaultAddress);
                }
            },
        };
        harness.RealModules[AuthenticationModule.ModuleId] = typeof(AuthenticationModule);
        harness.Setting(AuthenticationSettings.SecretFile, secretFile);
        if (token is not null)
        {
            harness.Setting(AuthenticationSettings.Token, token);
        }

        _disposables.Add(harness);
        return harness.Start();
    }
}
