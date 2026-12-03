// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Nobara.Network.Tests;

/// <summary>Encryption of the packets of a connection after its key exchange.</summary>
public sealed class PacketCipherTests
{
    [Fact]
    public void Opens_what_the_client_seals_on_the_server()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] packet = Seal(client, 2, [1, 2, 3, 4, 5]);

            Assert.Equal(5 + PacketCipher.Overhead, packet.Length);
            Assert.Equal(OpenResult.Opened, Open(server, 2, packet, out byte[] plaintext));
            Assert.Equal([1, 2, 3, 4, 5], plaintext);
        }
    }

    [Fact]
    public void Opens_what_the_server_seals_on_the_client()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] packet = Seal(server, 0, [9, 8, 7]);

            Assert.Equal(OpenResult.Opened, Open(client, 0, packet, out byte[] plaintext));
            Assert.Equal([9, 8, 7], plaintext);
        }
    }

    [Fact]
    public void Opens_an_empty_payload()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] packet = Seal(client, 1, []);

            Assert.Equal(PacketCipher.Overhead, packet.Length);
            Assert.Equal(OpenResult.Opened, Open(server, 1, packet, out byte[] plaintext));
            Assert.Empty(plaintext);
        }
    }

    [Fact]
    public void Does_not_open_a_packet_with_the_key_of_its_own_direction()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] packet = Seal(client, 0, [1]);

            Assert.Equal(OpenResult.Forged, Open(client, 0, packet, out _));
        }
    }

    [Fact]
    public void Counts_each_channel_separately_from_zero()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            Assert.Equal(0UL, Counter(Seal(client, 0, [1])));
            Assert.Equal(1UL, Counter(Seal(client, 0, [1])));
            Assert.Equal(0UL, Counter(Seal(client, 3, [1])));
            Assert.Equal(2UL, Counter(Seal(client, 0, [1])));
        }
    }

    [Fact]
    public void Rejects_a_replayed_packet()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] packet = Seal(client, 4, [1, 2]);

            Assert.Equal(OpenResult.Opened, Open(server, 4, packet, out _));
            Assert.Equal(OpenResult.Replayed, Open(server, 4, packet, out byte[] plaintext));
            Assert.Empty(plaintext);
        }
    }

    [Theory]
    [InlineData("counter")]
    [InlineData("ciphertext")]
    [InlineData("tag")]
    public void Rejects_an_altered_packet_as_forged(string part)
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] packet = Seal(client, 1, [10, 20, 30, 40]);
            int index = part switch
            {
                "counter" => 0,
                "ciphertext" => 8 + 2,
                _ => packet.Length - 1,
            };
            packet[index] ^= 0x01;

            Assert.Equal(OpenResult.Forged, Open(server, 1, packet, out byte[] plaintext));
            Assert.Empty(plaintext);
        }
    }

    [Fact]
    public void Rejects_a_packet_moved_to_another_channel_as_forged()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] packet = Seal(client, 1, [1, 2, 3]);

            Assert.Equal(OpenResult.Forged, Open(server, 2, packet, out _));
        }
    }

    [Fact]
    public void Does_not_let_a_forged_packet_move_the_window()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] first = Seal(client, 0, [1]);
            byte[] forged = (byte[])first.Clone();
            BinaryPrimitives.WriteUInt64LittleEndian(forged, 5000);

            Assert.Equal(OpenResult.Forged, Open(server, 0, forged, out _));
            Assert.Equal(OpenResult.Opened, Open(server, 0, first, out _));
        }
    }

    [Fact]
    public void Accepts_packets_out_of_order_inside_the_window()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            var packets = new byte[200][];
            for (int i = 0; i < packets.Length; i++)
            {
                packets[i] = Seal(client, 5, [(byte)i]);
            }

            int[] order = [199, 3, 0, 150, 64, 63, 65, 128, 1, 2, 198, 127, 129];
            foreach (int i in order)
            {
                Assert.Equal(OpenResult.Opened, Open(server, 5, packets[i], out byte[] plaintext));
                Assert.Equal((byte)i, plaintext[0]);
            }

            foreach (int i in order)
            {
                Assert.Equal(OpenResult.Replayed, Open(server, 5, packets[i], out _));
            }

            Assert.Equal(OpenResult.Opened, Open(server, 5, packets[100], out _));
        }
    }

    [Fact]
    public void Rejects_a_counter_older_than_the_window()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            var packets = new byte[PacketCipher.ReplayWindow + 1][];
            for (int i = 0; i < packets.Length; i++)
            {
                packets[i] = Seal(client, 3, [(byte)i]);
            }

            Assert.Equal(OpenResult.Opened, Open(server, 3, packets[^1], out _));

            // The newest counter is 1024: 1 is the oldest one the window holds, 0 is out of it.
            Assert.Equal(OpenResult.Opened, Open(server, 3, packets[1], out _));
            Assert.Equal(OpenResult.Replayed, Open(server, 3, packets[0], out _));
        }
    }

    [Fact]
    public void Forgets_old_counters_after_a_large_jump()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] early = Seal(client, 0, [1]);
            byte[]? late = null;
            for (int i = 0; i < 3000; i++)
            {
                late = Seal(client, 0, [2]);
            }

            Assert.Equal(OpenResult.Opened, Open(server, 0, late!, out _));
            Assert.Equal(OpenResult.Replayed, Open(server, 0, early, out _));
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(PacketCipher.Overhead - 1, 0)]
    [InlineData(PacketCipher.Overhead, 6)]
    public void Rejects_a_short_packet_or_an_unknown_channel_as_malformed(int size, byte channel)
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            Assert.Equal(OpenResult.Malformed, server.Open(channel, new byte[size], new byte[64], out int length));
            Assert.Equal(0, length);
        }
    }

    [Fact]
    public void Refuses_a_short_destination_and_an_unknown_channel_when_sealing()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            Assert.Throws<ArgumentException>(() => client.Seal(0, new byte[10], new byte[10 + PacketCipher.Overhead - 1]));
            Assert.Throws<ArgumentOutOfRangeException>(() => client.Seal(6, new byte[1], new byte[64]));
        }
    }

    [Fact]
    public void Refuses_randoms_of_the_wrong_length()
    {
        byte[] secret = RandomNumberGenerator.GetBytes(32);

        Assert.Throws<ArgumentException>(() => PacketCipher.Create(secret, new byte[31], new byte[32], isServer: true));
        Assert.Throws<ArgumentException>(() => PacketCipher.Create(secret, new byte[32], new byte[33], isServer: true));
        Assert.Throws<ArgumentException>(() => PacketCipher.Create([], new byte[32], new byte[32], isServer: true));
    }

    [Fact]
    public void Derives_the_same_secret_on_both_sides_of_the_exchange()
    {
        using ECDiffieHellman a = PacketCipher.CreateEphemeral();
        using ECDiffieHellman b = PacketCipher.CreateEphemeral();
        byte[] publicA = PacketCipher.ExportPublicKey(a);
        byte[] publicB = PacketCipher.ExportPublicKey(b);

        Assert.Equal(PacketCipher.PublicKeySize, publicA.Length);
        Assert.Equal(0x04, publicA[0]);
        byte[]? secretA = PacketCipher.DeriveSecret(a, publicB);
        byte[]? secretB = PacketCipher.DeriveSecret(b, publicA);
        Assert.NotNull(secretA);
        Assert.Equal(secretA, secretB);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("prefix")]
    [InlineData("off the curve")]
    public void Does_not_derive_a_secret_from_an_invalid_remote_key(string fault)
    {
        using ECDiffieHellman local = PacketCipher.CreateEphemeral();
        using ECDiffieHellman remote = PacketCipher.CreateEphemeral();
        byte[] key = PacketCipher.ExportPublicKey(remote);
        switch (fault)
        {
            case "short":
                key = key[..64];
                break;
            case "prefix":
                key[0] = 0x02;
                break;
            default:
                key[^1] ^= 0x01;
                break;
        }

        Assert.Null(PacketCipher.DeriveSecret(local, key));
    }

    [Fact]
    public void Seals_and_opens_without_allocation()
    {
        (PacketCipher client, PacketCipher server) = Pair();
        using (client)
        using (server)
        {
            byte[] plaintext = new byte[300];
            byte[] packet = new byte[plaintext.Length + PacketCipher.Overhead];
            byte[] opened = new byte[plaintext.Length];
            bool ok = true;

            void Exchange()
            {
                for (byte channel = 0; channel < 6; channel++)
                {
                    int written = client.Seal(channel, plaintext, packet);
                    ok &= server.Open(channel, packet.AsSpan(0, written), opened, out _) == OpenResult.Opened;
                    written = server.Seal(channel, plaintext, packet);
                    ok &= client.Open(channel, packet.AsSpan(0, written), opened, out _) == OpenResult.Opened;
                }
            }

            // The first round compiles the code paths.
            Exchange();

            // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
            long allocated = -1;
            for (int round = 0; round < 10 && allocated != 0; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Exchange();
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }

            Assert.Equal(0, allocated);
            Assert.True(ok);
        }
    }

    private static (PacketCipher Client, PacketCipher Server) Pair()
    {
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        byte[] clientRandom = RandomNumberGenerator.GetBytes(PacketCipher.RandomSize);
        byte[] serverRandom = RandomNumberGenerator.GetBytes(PacketCipher.RandomSize);
        return (
            PacketCipher.Create(secret, clientRandom, serverRandom, isServer: false),
            PacketCipher.Create(secret, clientRandom, serverRandom, isServer: true));
    }

    private static byte[] Seal(PacketCipher cipher, byte channel, byte[] plaintext)
    {
        var packet = new byte[plaintext.Length + PacketCipher.Overhead];
        Assert.Equal(packet.Length, cipher.Seal(channel, plaintext, packet));
        return packet;
    }

    private static OpenResult Open(PacketCipher cipher, byte channel, byte[] packet, out byte[] plaintext)
    {
        var destination = new byte[Math.Max(0, packet.Length - PacketCipher.Overhead)];
        OpenResult result = cipher.Open(channel, packet, destination, out int length);
        plaintext = destination[..length];
        return result;
    }

    private static ulong Counter(byte[] packet) => BinaryPrimitives.ReadUInt64LittleEndian(packet);
}
