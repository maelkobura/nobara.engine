// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Nobara.Network;

namespace Nobara.Authentication;

/// <summary>
/// The text format of a token: <c>nbt1.</c>, the payload, a dot, and the
/// HMAC-SHA256 of the payload, both in base64url without padding. The payload
/// is one version byte, the issue and expiry dates as big-endian seconds since
/// 1970 (0 for no expiry), then the identifier and the name, each preceded by
/// its length in bytes on two bytes.
/// </summary>
internal static class TokenFormat
{
    /// <summary>The text every token starts with; it names the version of the format.</summary>
    public const string Prefix = "nbt1.";

    /// <summary>The longest token, in bytes: what credentials may hold.</summary>
    public const int MaxTokenSize = INetworkPlayers.MaxCredentialsSize;

    private const byte Version = 1;
    private const int HeaderSize = 1 + 8 + 8;

    /// <summary>Mixed into every signature, so that a signature made for another purpose with the same secret never matches.</summary>
    private static ReadOnlySpan<byte> Domain => "nobara.authentication.token/1\0"u8;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Tells whether an identity can be put in a token: valid lengths and no control character.</summary>
    public static bool IsAcceptable(PlayerIdentity identity) => identity.IsValid && !HasControl(identity.Id) && !HasControl(identity.Name);

    public static string Write(PlayerIdentity identity, DateTimeOffset issuedAt, DateTimeOffset? expiresAt, ReadOnlySpan<byte> secret)
    {
        byte[] id = StrictUtf8.GetBytes(identity.Id);
        byte[] name = StrictUtf8.GetBytes(identity.Name);
        byte[] payload = new byte[HeaderSize + 2 + id.Length + 2 + name.Length];
        payload[0] = Version;
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(1), issuedAt.ToUnixTimeSeconds());
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(9), expiresAt?.ToUnixTimeSeconds() ?? 0);
        int offset = HeaderSize;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(offset), (ushort)id.Length);
        id.CopyTo(payload, offset + 2);
        offset += 2 + id.Length;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(offset), (ushort)name.Length);
        name.CopyTo(payload, offset + 2);

        byte[] mac = Sign(secret, payload);
        return Prefix + Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(mac);
    }

    /// <summary>Splits a token into its payload and its signature, without trusting either.</summary>
    public static bool TrySplit(ReadOnlySpan<byte> token, out byte[] payload, out byte[] mac)
    {
        payload = [];
        mac = [];
        if (token.Length is 0 or > MaxTokenSize || !token.StartsWith("nbt1."u8))
        {
            return false;
        }

        ReadOnlySpan<byte> rest = token[Prefix.Length..];
        int dot = rest.IndexOf((byte)'.');
        if (dot <= 0 || rest[(dot + 1)..].IndexOf((byte)'.') >= 0)
        {
            return false;
        }

        byte[] decoded = new byte[Base64Url.GetMaxDecodedLength(dot)];
        if (Base64Url.DecodeFromUtf8(rest[..dot], decoded, out _, out int payloadSize) != System.Buffers.OperationStatus.Done)
        {
            return false;
        }

        payload = decoded[..payloadSize];

        ReadOnlySpan<byte> signature = rest[(dot + 1)..];
        byte[] macBytes = new byte[Base64Url.GetMaxDecodedLength(signature.Length)];
        if (Base64Url.DecodeFromUtf8(signature, macBytes, out _, out int macSize) != System.Buffers.OperationStatus.Done || macSize != HMACSHA256.HashSizeInBytes)
        {
            return false;
        }

        mac = macBytes[..macSize];
        return true;
    }

    /// <summary>Checks a signature against one secret, in constant time.</summary>
    public static bool IsSignedBy(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> mac) =>
        CryptographicOperations.FixedTimeEquals(Sign(secret, payload), mac);

    /// <summary>Reads the payload of a token whose signature was checked.</summary>
    public static bool TryRead(ReadOnlySpan<byte> payload, out PlayerIdentity identity, out DateTimeOffset issuedAt, out DateTimeOffset? expiresAt)
    {
        identity = default;
        issuedAt = default;
        expiresAt = null;
        if (payload.Length < HeaderSize + 4 || payload[0] != Version)
        {
            return false;
        }

        long issued = BinaryPrimitives.ReadInt64BigEndian(payload[1..]);
        long expires = BinaryPrimitives.ReadInt64BigEndian(payload[9..]);
        if (!InRange(issued) || (expires != 0 && !InRange(expires)))
        {
            return false;
        }

        ReadOnlySpan<byte> rest = payload[HeaderSize..];
        if (!TryReadText(ref rest, out string id) || !TryReadText(ref rest, out string name) || rest.Length != 0)
        {
            return false;
        }

        issuedAt = DateTimeOffset.FromUnixTimeSeconds(issued);
        expiresAt = expires == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(expires);
        identity = new PlayerIdentity(id, name);
        return true;
    }

    private static bool TryReadText(ref ReadOnlySpan<byte> rest, out string text)
    {
        text = string.Empty;
        if (rest.Length < 2)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadUInt16BigEndian(rest);
        if (rest.Length < 2 + length)
        {
            return false;
        }

        try
        {
            text = StrictUtf8.GetString(rest.Slice(2, length));
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        rest = rest[(2 + length)..];
        return true;
    }

    private static bool InRange(long seconds) => seconds is >= 0 and <= 253402300799;

    private static bool HasControl(string text)
    {
        foreach (char c in text)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] Sign(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> payload)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, secret);
        hmac.AppendData(Domain);
        hmac.AppendData(payload);
        return hmac.GetHashAndReset();
    }
}
