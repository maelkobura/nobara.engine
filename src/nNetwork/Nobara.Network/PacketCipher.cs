// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Security.Cryptography;
using Nobara.Core;

namespace Nobara.Network;

/// <summary>The outcome of <see cref="PacketCipher.Open"/>.</summary>
internal enum OpenResult
{
    /// <summary>The packet is authentic and new; its plaintext was written.</summary>
    Opened,

    /// <summary>The packet is too short to hold a counter and a tag, or its channel does not exist.</summary>
    Malformed,

    /// <summary>The packet does not authenticate: altered, moved to another channel, or not sealed with this key.</summary>
    Forged,

    /// <summary>The counter of the packet was already accepted, or is older than the replay window.</summary>
    Replayed,
}

/// <summary>
/// Encrypts and authenticates the packets of one connection with AES-256-GCM,
/// with one key per direction derived from an ECDH shared secret.
/// </summary>
/// <remarks>
/// <para>
/// A sealed packet is <c>[counter, u64 little-endian][ciphertext][tag, 16 bytes]</c>.
/// Each channel has its own send counter, so the loss or reordering of one
/// channel never affects another. The nonce is built from the channel, the
/// direction and the counter, so a nonce never repeats under one key; the
/// channel is also authenticated as associated data, so a packet moved to
/// another channel does not open.
/// </para>
/// <para>
/// On reception, a sliding window of <see cref="ReplayWindow"/> counters per
/// channel rejects replays while it accepts reordering inside the window. The
/// window moves only after a packet authenticates, so forged packets cannot
/// push it forward.
/// </para>
/// <para>
/// <see cref="Seal"/> and <see cref="Open"/> do not allocate on their nominal
/// path. An instance is not thread-safe: it belongs to the loop thread that
/// owns the connection.
/// </para>
/// </remarks>
internal sealed class PacketCipher : IDisposable
{
    /// <summary>The bytes a sealed packet adds to its plaintext: an 8-byte counter and a 16-byte tag.</summary>
    public const int Overhead = CounterSize + TagSize;

    /// <summary>The number of counters per channel that the replay window remembers.</summary>
    public const int ReplayWindow = WindowWords * 64;

    /// <summary>The length of each random of the handshake, in bytes.</summary>
    public const int RandomSize = 32;

    /// <summary>The length of an uncompressed P-256 public key: <c>0x04 || X || Y</c>.</summary>
    public const int PublicKeySize = 1 + (2 * CoordinateSize);

    private const int ChannelCount = 6;
    private const int CounterSize = 8;
    private const int TagSize = 16;
    private const int NonceSize = 12;
    private const int KeySize = 32;
    private const int WindowWords = 16;
    private const int CoordinateSize = 32;
    private const byte ClientToServer = 0;
    private const byte ServerToClient = 1;

    private readonly AesGcm _send;
    private readonly AesGcm _receive;
    private readonly byte _sendDirection;
    private readonly byte _receiveDirection;
    private readonly ulong[] _sendCounters = new ulong[ChannelCount];

    // Per channel: the next counter after the highest one accepted, 0 while none was.
    private readonly ulong[] _receiveNext = new ulong[ChannelCount];

    // Per channel, 16 words: bit i says whether counter (highest - i) was accepted.
    private readonly ulong[] _windows = new ulong[ChannelCount * WindowWords];

    private PacketCipher(AesGcm send, AesGcm receive, bool isServer)
    {
        _send = send;
        _receive = receive;
        _sendDirection = isServer ? ServerToClient : ClientToServer;
        _receiveDirection = isServer ? ClientToServer : ServerToClient;
    }

    /// <summary>Derives the two directional keys of a connection from its ECDH shared secret.</summary>
    /// <param name="sharedSecret">The raw ECDH shared secret, as <see cref="DeriveSecret"/> returns it.</param>
    /// <param name="clientRandom">The 32 random bytes the client sent in the handshake.</param>
    /// <param name="serverRandom">The 32 random bytes the server sent in the handshake.</param>
    /// <param name="isServer"><see langword="true"/> on the server side, which sends with the server-to-client key.</param>
    /// <returns>The cipher of this side; both sides derive matching instances from the same inputs.</returns>
    /// <exception cref="ArgumentException">The secret is empty, or a random is not 32 bytes long.</exception>
    public static PacketCipher Create(ReadOnlySpan<byte> sharedSecret, ReadOnlySpan<byte> clientRandom, ReadOnlySpan<byte> serverRandom, bool isServer)
    {
        if (sharedSecret.IsEmpty)
        {
            throw new ArgumentException("The shared secret is empty.", nameof(sharedSecret));
        }

        if (clientRandom.Length != RandomSize)
        {
            throw new ArgumentException($"The client random must be {RandomSize} bytes long.", nameof(clientRandom));
        }

        if (serverRandom.Length != RandomSize)
        {
            throw new ArgumentException($"The server random must be {RandomSize} bytes long.", nameof(serverRandom));
        }

        Span<byte> salt = stackalloc byte[2 * RandomSize];
        clientRandom.CopyTo(salt);
        serverRandom.CopyTo(salt[RandomSize..]);
        Span<byte> clientKey = stackalloc byte[KeySize];
        Span<byte> serverKey = stackalloc byte[KeySize];
        try
        {
            HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, clientKey, salt, "nobara.network/1 c2s"u8);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, serverKey, salt, "nobara.network/1 s2c"u8);
            var clientToServer = new AesGcm(clientKey, TagSize);
            var serverToClient = new AesGcm(serverKey, TagSize);
            return isServer
                ? new PacketCipher(serverToClient, clientToServer, isServer: true)
                : new PacketCipher(clientToServer, serverToClient, isServer: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clientKey);
            CryptographicOperations.ZeroMemory(serverKey);
        }
    }

    /// <summary>Creates an ephemeral P-256 key pair for one handshake.</summary>
    /// <returns>A new key pair, which the caller disposes once the secret is derived.</returns>
    public static ECDiffieHellman CreateEphemeral() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>Exports the public half of a P-256 key as an uncompressed point.</summary>
    /// <param name="key">A P-256 key, such as one from <see cref="CreateEphemeral"/>.</param>
    /// <returns>The 65 bytes <c>0x04 || X || Y</c>.</returns>
    public static byte[] ExportPublicKey(ECDiffieHellman key)
    {
        ArgumentNullException.ThrowIfNull(key);
        ECParameters parameters = key.ExportParameters(includePrivateParameters: false);
        var result = new byte[PublicKeySize];
        result[0] = 0x04;
        parameters.Q.X.AsSpan().CopyTo(result.AsSpan(1, CoordinateSize));
        parameters.Q.Y.AsSpan().CopyTo(result.AsSpan(1 + CoordinateSize, CoordinateSize));
        return result;
    }

    /// <summary>Derives the raw ECDH shared secret between a local key and the public key of the peer.</summary>
    /// <param name="local">The local P-256 key pair.</param>
    /// <param name="remotePublic">The uncompressed public point of the peer, as <see cref="ExportPublicKey"/> writes it.</param>
    /// <returns>The shared secret, or <see langword="null"/> when the remote key is malformed or not a point of the curve.</returns>
    public static byte[]? DeriveSecret(ECDiffieHellman local, ReadOnlySpan<byte> remotePublic)
    {
        ArgumentNullException.ThrowIfNull(local);
        if (remotePublic.Length != PublicKeySize || remotePublic[0] != 0x04)
        {
            return null;
        }

        var parameters = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = remotePublic.Slice(1, CoordinateSize).ToArray(),
                Y = remotePublic.Slice(1 + CoordinateSize, CoordinateSize).ToArray(),
            },
        };

        try
        {
            using ECDiffieHellman remote = ECDiffieHellman.Create(parameters);
            return local.DeriveRawSecretAgreement(remote.PublicKey);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (PlatformNotSupportedException e) when (e.InnerException is CryptographicException)
        {
            // Windows reports a point off the curve as an unsupported curve, with the real cause inside.
            return null;
        }
    }

    /// <summary>Encrypts and authenticates one packet of a channel with the next counter of that channel.</summary>
    /// <param name="channel">The channel the packet travels on, from 0 to 5.</param>
    /// <param name="plaintext">The bytes to protect.</param>
    /// <param name="destination">Receives the sealed packet; at least <c>plaintext.Length + Overhead</c> bytes, not overlapping the plaintext.</param>
    /// <returns>The number of bytes written: <c>plaintext.Length + Overhead</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The channel does not exist.</exception>
    /// <exception cref="ArgumentException">The destination is too short.</exception>
    /// <exception cref="InvalidOperationException">The counter of the channel is exhausted; the connection must make a new handshake.</exception>
    [HotPath]
    public int Seal(byte channel, ReadOnlySpan<byte> plaintext, Span<byte> destination)
    {
        if (channel >= ChannelCount)
        {
            throw new ArgumentOutOfRangeException(nameof(channel), channel, $"The channel must be lower than {ChannelCount}.");
        }

        int length = plaintext.Length + Overhead;
        if (destination.Length < length)
        {
            throw new ArgumentException($"The destination holds {destination.Length} bytes, {length} are needed.", nameof(destination));
        }

        ulong counter = _sendCounters[channel];
        if (counter == ulong.MaxValue)
        {
            throw new InvalidOperationException("The packet counter of the channel is exhausted.");
        }

        _sendCounters[channel] = counter + 1;

        Span<byte> nonce = stackalloc byte[NonceSize];
        WriteNonce(nonce, channel, _sendDirection, counter);
        Span<byte> associated = stackalloc byte[1];
        associated[0] = channel;

        BinaryPrimitives.WriteUInt64LittleEndian(destination, counter);
        Span<byte> ciphertext = destination.Slice(CounterSize, plaintext.Length);
        Span<byte> tag = destination.Slice(CounterSize + plaintext.Length, TagSize);
        _send.Encrypt(nonce, plaintext, ciphertext, tag, associated);
        return length;
    }

    /// <summary>Authenticates and decrypts one packet received on a channel, and rejects replays.</summary>
    /// <param name="channel">The channel the packet arrived on.</param>
    /// <param name="packet">The sealed packet.</param>
    /// <param name="destination">Receives the plaintext; at least <c>packet.Length - Overhead</c> bytes, not overlapping the packet.</param>
    /// <param name="length">The length of the plaintext when the packet opens, otherwise 0.</param>
    /// <returns>Whether the packet opened, and why not otherwise.</returns>
    /// <exception cref="ArgumentException">The destination is too short for a well-formed packet.</exception>
    [HotPath]
    public OpenResult Open(byte channel, ReadOnlySpan<byte> packet, Span<byte> destination, out int length)
    {
        length = 0;
        if (packet.Length < Overhead || channel >= ChannelCount)
        {
            return OpenResult.Malformed;
        }

        int plaintextLength = packet.Length - Overhead;
        if (destination.Length < plaintextLength)
        {
            throw new ArgumentException($"The destination holds {destination.Length} bytes, {plaintextLength} are needed.", nameof(destination));
        }

        ulong counter = BinaryPrimitives.ReadUInt64LittleEndian(packet);
        if (IsReplayed(channel, counter))
        {
            return OpenResult.Replayed;
        }

        Span<byte> nonce = stackalloc byte[NonceSize];
        WriteNonce(nonce, channel, _receiveDirection, counter);
        Span<byte> associated = stackalloc byte[1];
        associated[0] = channel;

        Span<byte> plaintext = destination[..plaintextLength];
        try
        {
            _receive.Decrypt(nonce, packet.Slice(CounterSize, plaintextLength), packet.Slice(CounterSize + plaintextLength, TagSize), plaintext, associated);
        }
        catch (CryptographicException)
        {
            // AuthenticationTagMismatchException derives from it; this path allocates, the nominal one does not.
            return OpenResult.Forged;
        }

        Accept(channel, counter);
        length = plaintextLength;
        return OpenResult.Opened;
    }

    /// <summary>Releases the keys of both directions.</summary>
    public void Dispose()
    {
        _send.Dispose();
        _receive.Dispose();
    }

    [HotPath]
    private static void WriteNonce(Span<byte> nonce, byte channel, byte direction, ulong counter)
    {
        nonce[0] = channel;
        nonce[1] = direction;
        nonce[2] = 0;
        nonce[3] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], counter);
    }

    [HotPath]
    private bool IsReplayed(byte channel, ulong counter)
    {
        ulong next = _receiveNext[channel];
        if (next == 0 || counter >= next)
        {
            return false;
        }

        ulong age = next - 1 - counter;
        if (age >= ReplayWindow)
        {
            return true;
        }

        int bit = (int)age;
        return (_windows[(channel * WindowWords) + (bit >> 6)] & (1UL << (bit & 63))) != 0;
    }

    [HotPath]
    private void Accept(byte channel, ulong counter)
    {
        Span<ulong> window = _windows.AsSpan(channel * WindowWords, WindowWords);
        ulong next = _receiveNext[channel];
        if (next == 0 || counter >= next)
        {
            // A new highest counter: slide the window so that bit 0 is this counter.
            ulong shift = next == 0 ? ReplayWindow : counter - (next - 1);
            Shift(window, shift);
            window[0] |= 1UL;
            _receiveNext[channel] = counter + 1;
            return;
        }

        int bit = (int)(next - 1 - counter);
        window[bit >> 6] |= 1UL << (bit & 63);
    }

    [HotPath]
    private static void Shift(Span<ulong> window, ulong shift)
    {
        if (shift >= ReplayWindow)
        {
            window.Clear();
            return;
        }

        int words = (int)(shift >> 6);
        int bits = (int)(shift & 63);
        for (int w = WindowWords - 1; w >= 0; w--)
        {
            int source = w - words;
            ulong value = 0;
            if (source >= 0)
            {
                value = window[source] << bits;
                if (bits != 0 && source > 0)
                {
                    value |= window[source - 1] >> (64 - bits);
                }
            }

            window[w] = value;
        }
    }
}
