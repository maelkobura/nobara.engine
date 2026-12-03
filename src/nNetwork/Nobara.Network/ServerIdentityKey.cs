// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;

namespace Nobara.Network;

/// <summary>
/// The persistent ECDSA P-256 key pair that identifies a server, so that
/// clients can recognize it from one connection to the next.
/// </summary>
/// <remarks>
/// The private key is stored as a PKCS#8 PEM file. It is created on first
/// use, written atomically, and readable only by its owner on Unix. Its
/// fingerprint, the SHA-256 of the public key, is what a player compares or
/// pins.
/// </remarks>
internal sealed class ServerIdentityKey : IDisposable
{
    /// <summary>The length of a signature: the two 32-byte halves of an IEEE P1363 ECDSA signature.</summary>
    public const int SignatureSize = 64;

    private const string P256Oid = "1.2.840.10045.3.1.7";

    private readonly ECDsa _key;

    private ServerIdentityKey(ECDsa key)
    {
        _key = key;
        PublicKey = key.ExportSubjectPublicKeyInfo();
        Fingerprint = ComputeFingerprint(PublicKey);
    }

    /// <summary>Gets the public key, as a DER-encoded SubjectPublicKeyInfo.</summary>
    public byte[] PublicKey { get; }

    /// <summary>Gets the SHA-256 of <see cref="PublicKey"/>, in lowercase hexadecimal.</summary>
    public string Fingerprint { get; }

    /// <summary>Loads the key stored at a path, or creates and stores a new one when the file does not exist.</summary>
    /// <param name="path">The PEM file of the key.</param>
    /// <param name="log">Receives a line when a key is created, with its path and fingerprint.</param>
    /// <returns>The identity key of the server.</returns>
    /// <exception cref="InvalidDataException">The file exists but cannot be read, or does not hold a P-256 private key.</exception>
    public static ServerIdentityKey LoadOrCreate(string path, Action<string> log)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(log);
        string fullPath = Path.GetFullPath(path);
        if (File.Exists(fullPath))
        {
            return new ServerIdentityKey(Load(fullPath));
        }

        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            Store(key, fullPath);
            var identity = new ServerIdentityKey(key);
            log($"Created the server identity key at {fullPath}, fingerprint {identity.Fingerprint}.");
            return identity;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Computes the fingerprint of a public key, as a client does to recognize a server.</summary>
    /// <param name="publicKey">A DER-encoded SubjectPublicKeyInfo.</param>
    /// <returns>The SHA-256 of the key, in lowercase hexadecimal.</returns>
    public static string ComputeFingerprint(ReadOnlySpan<byte> publicKey) => Convert.ToHexStringLower(SHA256.HashData(publicKey));

    /// <summary>Verifies a signature made by <see cref="Sign"/>.</summary>
    /// <param name="publicKey">The DER-encoded SubjectPublicKeyInfo of the server.</param>
    /// <param name="data">The signed bytes.</param>
    /// <param name="signature">The 64-byte IEEE P1363 signature.</param>
    /// <returns><see langword="true"/> when the signature is valid; <see langword="false"/> otherwise, including when the key or the signature is malformed.</returns>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != SignatureSize)
        {
            return false;
        }

        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out int read);
            if (read != publicKey.Length || !IsP256(key))
            {
                return false;
            }

            return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Signs bytes with the private key of the server.</summary>
    /// <param name="data">The bytes to sign.</param>
    /// <returns>An ECDSA SHA-256 signature in the IEEE P1363 format, 64 bytes long.</returns>
    public byte[] Sign(ReadOnlySpan<byte> data) => _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <summary>Releases the private key.</summary>
    public void Dispose() => _key.Dispose();

    private static ECDsa Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"The server identity key '{path}' cannot be read.", e);
        }

        if (!PemEncoding.TryFind(text, out PemFields fields) || !text.AsSpan()[fields.Label].SequenceEqual("PRIVATE KEY"))
        {
            throw new InvalidDataException($"The server identity key '{path}' does not hold a PKCS#8 private key in PEM.");
        }

        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(text);
            if (!IsP256(key))
            {
                throw new InvalidDataException($"The server identity key '{path}' is not a P-256 key.");
            }

            return key;
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            key.Dispose();
            throw new InvalidDataException($"The server identity key '{path}' is not a valid P-256 private key.", e);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static void Store(ECDsa key, string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Written beside its final place, then renamed, so that a crash never leaves a half-written key.
        string temporary = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            // Owner-only from creation, so the private key is never readable by others, even briefly.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using (var writer = new StreamWriter(temporary, options))
            {
                writer.Write(key.ExportPkcs8PrivateKeyPem());
            }

            if (!OperatingSystem.IsWindows())
            {
                // FileMode.Create keeps the mode of a leftover temporary file: set it in every case.
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporary, path, overwrite: false);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static bool IsP256(ECDsa key)
    {
        ECCurve curve = key.ExportParameters(includePrivateParameters: false).Curve;
        return curve.IsNamed
            && (curve.Oid.Value == P256Oid || curve.Oid.FriendlyName is "nistP256" or "ECDSA_P256" or "secp256r1");
    }
}
