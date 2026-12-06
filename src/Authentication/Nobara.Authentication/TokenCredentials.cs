// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Core;
using Nobara.Network;

namespace Nobara.Authentication;

/// <summary>Gives the token a client sends: the key <c>authentication.token</c>, or else the content of the token file.</summary>
internal sealed class TokenCredentials(ModuleContext context) : ICredentialsProvider
{
    public ValueTask<ReadOnlyMemory<byte>> GetCredentialsAsync(NetworkConnection connection, CancellationToken cancellation)
    {
        string token = ReadToken();
        if (token.Length == 0)
        {
            context.Logger.Warning($"No token to send to {connection.RemoteAddress}: set '{AuthenticationSettings.Token}' or put a token in the file '{TokenFilePath()}'. The server will refuse the connection.");
            return ValueTask.FromResult(ReadOnlyMemory<byte>.Empty);
        }

        byte[] bytes = Encoding.UTF8.GetBytes(token);
        if (bytes.Length > TokenFormat.MaxTokenSize)
        {
            context.Logger.Warning($"The token is longer than {TokenFormat.MaxTokenSize} bytes: it is not a token of this module. The server will refuse the connection.");
            return ValueTask.FromResult(ReadOnlyMemory<byte>.Empty);
        }

        return ValueTask.FromResult<ReadOnlyMemory<byte>>(bytes);
    }

    private string ReadToken()
    {
        string token = context.Settings.GetString(AuthenticationSettings.Token).Trim();
        if (token.Length > 0)
        {
            return token;
        }

        string path = TokenFilePath();
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            context.Logger.Warning($"The token file '{path}' cannot be read: {e.Message}");
            return string.Empty;
        }
    }

    private string TokenFilePath()
    {
        string path = context.Settings.GetString(AuthenticationSettings.TokenFile);
        return Path.Combine(context.Paths.Config, path.Length > 0 ? path : AuthenticationSettings.DefaultTokenFile);
    }
}
