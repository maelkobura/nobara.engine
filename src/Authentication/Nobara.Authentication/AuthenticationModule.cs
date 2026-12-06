// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;

[assembly: ModuleEntry(typeof(Nobara.Authentication.AuthenticationModule))]

namespace Nobara.Authentication;

/// <summary>
/// The entry of the authentication module. On a server, it lets in the
/// clients that present a token signed with a secret of the server, and gives
/// the identity the token carries to nNetwork. On a client, it sends the
/// token of the player.
/// </summary>
/// <remarks>
/// A server that cannot read its secret file does not start. A token sent to
/// a server whose identity is not verified can be read by an attacker in the
/// middle: see the guide "Authenticate your players".
/// </remarks>
public sealed class AuthenticationModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.authentication";

    private TokenSecrets? _secrets;
    private NetworkSubscription? _hook;

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">On a server, the secret file does not exist or is not valid; the message says how to create it.</exception>
    public void Initialize(ModuleContext context)
    {
        INetworkPlayers players = context.Resolve<INetwork>().Players;
        if (context.Side == Side.Server)
        {
            _secrets = LoadSecrets(context);
            _hook = players.SetAuthenticator(context, new TokenAuthenticator(new TokenVerifier(_secrets), context.Logger));
            context.Logger.Info($"Players are authenticated by signed tokens; the server holds {_secrets.Count} secret(s).");
        }
        else
        {
            _hook = players.SetCredentialsProvider(context, new TokenCredentials(context));
        }
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _hook?.Dispose();
        _secrets?.Dispose();
    }

    private static TokenSecrets LoadSecrets(ModuleContext context)
    {
        string setting = context.Settings.GetString(AuthenticationSettings.SecretFile);
        string path = Path.Combine(context.Paths.Config, setting.Length > 0 ? setting : AuthenticationSettings.DefaultSecretFile);
        try
        {
            return TokenSecrets.Load(path);
        }
        catch (FileNotFoundException)
        {
            throw new InvalidOperationException(
                $"The server has no secret to check tokens with: the file '{path}' does not exist. "
                + $"Create it with 'nobara-auth init --file \"{path}\"', or set '{AuthenticationSettings.SecretFile}' to the file that holds the secrets.");
        }
        catch (InvalidDataException e)
        {
            throw new InvalidOperationException($"The server cannot use its secret file: {e.Message}", e);
        }
    }
}

/// <summary>The names of the configuration keys of the authentication module.</summary>
public static class AuthenticationSettings
{
    /// <summary>
    /// The file that holds the secrets of a server, relative to its
    /// configuration folder or absolute; <see cref="DefaultSecretFile"/> when
    /// empty. Scope <c>user</c>, server only. Keep it out of the installed game
    /// and out of version control.
    /// </summary>
    public const string SecretFile = "authentication.secretFile";

    /// <summary>
    /// The token a client sends, in the text <c>nbt1.</c>…; the content of
    /// <see cref="TokenFile"/> when empty. Scope <c>user</c>, client only. It
    /// is read at each connection: a menu may set it before connecting.
    /// </summary>
    public const string Token = "authentication.token";

    /// <summary>
    /// The file that holds the token of a client, relative to its
    /// configuration folder or absolute; <see cref="DefaultTokenFile"/> when
    /// empty. Scope <c>user</c>, client only.
    /// </summary>
    public const string TokenFile = "authentication.tokenFile";

    /// <summary>The name of the secret file when <see cref="SecretFile"/> is empty: <c>authentication-secrets.txt</c>.</summary>
    public const string DefaultSecretFile = "authentication-secrets.txt";

    /// <summary>The name of the token file when <see cref="TokenFile"/> is empty: <c>authentication-token.txt</c>.</summary>
    public const string DefaultTokenFile = "authentication-token.txt";
}
