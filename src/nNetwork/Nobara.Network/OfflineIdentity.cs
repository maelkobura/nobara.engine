// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;

namespace Nobara.Network;

/// <summary>
/// The identity of a player on a server without an authentication module:
/// the name the client declares, and a UUID derived from it.
/// </summary>
internal static class OfflineIdentity
{
    /// <summary>The text hashed before the name.</summary>
    public const string Prefix = "nobara:offline:";

    /// <summary>Tells why a declared name cannot be a player name, or returns <see langword="null"/> when it can.</summary>
    /// <param name="name">The name the client declared.</param>
    /// <returns>The reason, in English, or <see langword="null"/>.</returns>
    public static string? Validate(string name)
    {
        if (name.Length is 0 or > PlayerIdentity.MaxNameLength)
        {
            return $"The player name has {name.Length} characters; it must have 1 to {PlayerIdentity.MaxNameLength}.";
        }

        if (name.Any(char.IsControl))
        {
            return "The player name contains a control character.";
        }

        if (char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1]))
        {
            return "The player name starts or ends with a space.";
        }

        return null;
    }

    /// <summary>
    /// Derives the UUID of a name: a version 3 UUID, the MD5 of
    /// <c>nobara:offline:</c> followed by the name in UTF-8, with the version
    /// and variant bits set. The name is taken as it is: two names that differ
    /// by case give two UUIDs.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The UUID.</returns>
    public static Guid DeriveUuid(string name) => NameUuid(Encoding.UTF8.GetBytes(Prefix + name));

    /// <summary>Makes the version 3 UUID of bytes, hashed alone, as <c>UUID.nameUUIDFromBytes</c> does in Java.</summary>
    /// <param name="text">The bytes.</param>
    /// <returns>The UUID.</returns>
    public static Guid NameUuid(ReadOnlySpan<byte> text)
    {
        Span<byte> hash = stackalloc byte[MD5.HashSizeInBytes];
        MD5.HashData(text, hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash, bigEndian: true);
    }
}
