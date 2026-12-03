// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;

namespace Nobara.Network.Tests;

/// <summary>The persistent key pair that identifies a server.</summary>
public sealed class ServerIdentityKeyTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "nobara-identity-" + Guid.NewGuid().ToString("N"));

    private string KeyPath => Path.Combine(_directory, "keys", "server.pem");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Creates_the_key_then_loads_the_same_one()
    {
        var lines = new List<string>();
        string first;
        using (ServerIdentityKey created = ServerIdentityKey.LoadOrCreate(KeyPath, lines.Add))
        {
            first = created.Fingerprint;
        }

        using ServerIdentityKey loaded = ServerIdentityKey.LoadOrCreate(KeyPath, lines.Add);

        Assert.Equal(first, loaded.Fingerprint);
        Assert.Equal(ServerIdentityKey.ComputeFingerprint(loaded.PublicKey), loaded.Fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", loaded.Fingerprint);
        string line = Assert.Single(lines);
        Assert.Contains(Path.GetFullPath(KeyPath), line, StringComparison.Ordinal);
        Assert.Contains(first, line, StringComparison.Ordinal);
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", File.ReadAllText(KeyPath), StringComparison.Ordinal);
        Assert.False(File.Exists(KeyPath + ".tmp"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(KeyPath));
        }
    }

    [Fact]
    public void Signs_what_the_public_key_verifies()
    {
        using ServerIdentityKey key = ServerIdentityKey.LoadOrCreate(KeyPath, _ => { });
        byte[] data = [1, 2, 3, 4];

        byte[] signature = key.Sign(data);

        Assert.Equal(ServerIdentityKey.SignatureSize, signature.Length);
        Assert.True(ServerIdentityKey.Verify(key.PublicKey, data, signature));
        Assert.False(ServerIdentityKey.Verify(key.PublicKey, [1, 2, 3, 5], signature));
    }

    [Fact]
    public void Refuses_the_signature_of_another_key()
    {
        using ServerIdentityKey key = ServerIdentityKey.LoadOrCreate(KeyPath, _ => { });
        using ServerIdentityKey other = ServerIdentityKey.LoadOrCreate(Path.Combine(_directory, "other.pem"), _ => { });
        byte[] data = [7, 7, 7];

        Assert.NotEqual(key.Fingerprint, other.Fingerprint);
        Assert.False(ServerIdentityKey.Verify(key.PublicKey, data, other.Sign(data)));
    }

    [Theory]
    [InlineData("not a key")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n")]
    [InlineData("rsa")]
    [InlineData("public")]
    public void Refuses_a_file_that_is_not_a_P256_private_key(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        if (content == "rsa")
        {
            using var rsa = RSA.Create(2048);
            content = rsa.ExportPkcs8PrivateKeyPem();
        }
        else if (content == "public")
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            content = ecdsa.ExportSubjectPublicKeyInfoPem();
        }

        File.WriteAllText(KeyPath, content);

        InvalidDataException e = Assert.Throws<InvalidDataException>(() => ServerIdentityKey.LoadOrCreate(KeyPath, _ => { }));
        Assert.Contains(Path.GetFullPath(KeyPath), e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_a_key_of_another_curve()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        using (var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384))
        {
            File.WriteAllText(KeyPath, p384.ExportPkcs8PrivateKeyPem());
        }

        Assert.Throws<InvalidDataException>(() => ServerIdentityKey.LoadOrCreate(KeyPath, _ => { }));
    }

    [Fact]
    public void Verifies_nothing_with_a_malformed_key_or_signature()
    {
        using ServerIdentityKey key = ServerIdentityKey.LoadOrCreate(KeyPath, _ => { });
        byte[] data = [1];
        byte[] signature = key.Sign(data);
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        Assert.False(ServerIdentityKey.Verify([1, 2, 3], data, signature));
        Assert.False(ServerIdentityKey.Verify([], data, signature));
        Assert.False(ServerIdentityKey.Verify([.. key.PublicKey, 0], data, signature));
        Assert.False(ServerIdentityKey.Verify(p384.ExportSubjectPublicKeyInfo(), data, signature));
        Assert.False(ServerIdentityKey.Verify(key.PublicKey, data, signature[..63]));
        Assert.False(ServerIdentityKey.Verify(key.PublicKey, data, new byte[64]));
    }
}
