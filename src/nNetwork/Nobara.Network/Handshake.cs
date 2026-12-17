// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Network;

/// <summary>
/// The records of the handshake: reserved types of the channel
/// <see cref="NetworkChannel.Messages"/>, written by hand with strings and
/// bounded lists, outside the types that modules declare.
/// </summary>
internal static class Handshake
{
    /// <summary>The version of the handshake; both sides must speak the same.</summary>
    public const byte ProtocolVersion = 2;

    /// <summary>The length of an uncompressed P-256 public key.</summary>
    public const int EphemeralKeySize = 65;

    /// <summary>The length of the random value of each side.</summary>
    public const int RandomSize = 32;

    /// <summary>The length of an ECDSA P-256 signature in the IEEE P1363 format.</summary>
    public const int SignatureSize = 64;

    /// <summary>The largest identity key in the SubjectPublicKeyInfo format.</summary>
    public const int MaxIdentityKeySize = 512;

    /// <summary>The largest record that splits lists: tables and lists of resources.</summary>
    public const int MaxChunkSize = 60 * 1024;

    /// <summary>The most session index tables a client receives.</summary>
    public const int MaxTables = 256;

    public const int MaxNameBytes = 256;

    public const int MaxVersionBytes = 64;

    public const int MaxSubjectBytes = 512;

    public const int MaxMessageBytes = 1024;

    public static readonly uint Hello = MessageType.Hash("network.hello");
    public static readonly uint ServerHello = MessageType.Hash("network.serverHello");
    public static readonly uint Authenticate = MessageType.Hash("network.authenticate");
    public static readonly uint Manifest = MessageType.Hash("network.manifest");
    public static readonly uint ContentQuery = MessageType.Hash("network.contentQuery");
    public static readonly uint ContentList = MessageType.Hash("network.contentList");
    public static readonly uint TableChunk = MessageType.Hash("network.tableChunk");
    public static readonly uint TablesDone = MessageType.Hash("network.tablesDone");
    public static readonly uint Ready = MessageType.Hash("network.ready");
    public static readonly uint WorldEntry = MessageType.Hash("network.worldEntry");
    public static readonly uint Refused = MessageType.Hash("network.refused");

    // Records of the protocol after the handshake: the host asks its integrated server to open to the network.
    public static readonly uint Open = MessageType.Hash("network.open");
    public static readonly uint Opened = MessageType.Hash("network.opened");

    private static ReadOnlySpan<byte> TranscriptLabel => "nobara.network/1 handshake"u8;

    /// <summary>Gets whether a type identifier belongs to the protocol: the handshake, or the opening to the network.</summary>
    [HotPath]
    public static bool IsReserved(uint id) =>
        id == Hello || id == ServerHello || id == Authenticate || id == Manifest || id == ContentQuery
        || id == ContentList || id == TableChunk || id == TablesDone || id == Ready || id == WorldEntry || id == Refused
        || id == Open || id == Opened;

    /// <summary>Gets whether a type identifier belongs to the records exchanged after the handshake.</summary>
    public static bool IsAfterHandshake(uint id) => id == Open || id == Opened;

    /// <summary>Computes what the server signs: the hello of the client, and the key exchange of the server.</summary>
    public static byte[] Transcript(ReadOnlySpan<byte> clientHello, ReadOnlySpan<byte> serverKey, ReadOnlySpan<byte> serverRandom, ReadOnlySpan<byte> identityKey)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(TranscriptLabel);
        hash.AppendData(clientHello);
        hash.AppendData(serverKey);
        hash.AppendData(serverRandom);
        hash.AppendData(identityKey);
        return hash.GetHashAndReset();
    }

    // ---- Writing ----

    public static byte[] WriteHello(bool encrypt, ReadOnlySpan<byte> key, ReadOnlySpan<byte> random)
    {
        var writer = new RecordWriter(128);
        writer.Bits.WriteByte(ProtocolVersion);
        writer.Bits.WriteBool(encrypt);
        if (encrypt)
        {
            writer.Bits.WriteBytes(key);
            writer.Bits.WriteBytes(random);
        }

        return writer.ToArray();
    }

    public static byte[] WriteServerHello(bool encrypt, ReadOnlySpan<byte> key, ReadOnlySpan<byte> random, ReadOnlySpan<byte> identityKey, ReadOnlySpan<byte> signature)
    {
        var writer = new RecordWriter(256 + identityKey.Length);
        writer.Bits.WriteByte(ProtocolVersion);
        writer.Bits.WriteBool(encrypt);
        if (encrypt)
        {
            writer.Bits.WriteBytes(key);
            writer.Bits.WriteBytes(random);
            writer.Bits.WriteVarUInt32((uint)identityKey.Length);
            writer.Bits.WriteBytes(identityKey);
            writer.Bits.WriteBytes(signature);
        }

        return writer.ToArray();
    }

    public static byte[] WriteAuthenticate(string playerName, ReadOnlySpan<byte> credentials)
    {
        var writer = new RecordWriter(16 + MaxNameBytes + credentials.Length);
        writer.Bits.WriteString(playerName, MaxNameBytes);
        writer.Bits.WriteVarUInt32((uint)credentials.Length);
        writer.Bits.WriteBytes(credentials);
        return writer.ToArray();
    }

    public static byte[] WriteManifest(IReadOnlyList<ModuleFingerprint> modules)
    {
        int size = 16;
        foreach (ModuleFingerprint module in modules)
        {
            size += 16 + Encoding.UTF8.GetByteCount(module.Id) + Encoding.UTF8.GetByteCount(module.Version) + module.Content.Length;
        }

        var writer = new RecordWriter(size);
        writer.Bits.WriteVarUInt32((uint)modules.Count);
        foreach (ModuleFingerprint module in modules)
        {
            writer.Bits.WriteString(module.Id, MaxNameBytes);
            writer.Bits.WriteString(module.Version, MaxVersionBytes);
            writer.Bits.WriteByte((byte)module.Side);
            writer.Bits.WriteBytes(module.Content);
        }

        return writer.ToArray();
    }

    public static byte[] WriteContentQuery(string moduleId)
    {
        var writer = new RecordWriter(16 + MaxNameBytes);
        writer.Bits.WriteString(moduleId, MaxNameBytes);
        return writer.ToArray();
    }

    /// <summary>Writes the resources of a module in records of at most <see cref="MaxChunkSize"/> bytes; the last one says so.</summary>
    public static List<byte[]> WriteContentList(string moduleId, IReadOnlyList<ResourceFingerprint> resources)
    {
        var records = new List<byte[]>();
        int start = 0;
        do
        {
            int end = start;
            int size = 32 + MaxNameBytes;
            while (end < resources.Count && size + Encoding.UTF8.GetByteCount(resources[end].ObjectId) + 16 <= MaxChunkSize)
            {
                size += Encoding.UTF8.GetByteCount(resources[end].ObjectId) + 16;
                end++;
            }

            var writer = new RecordWriter(size);
            writer.Bits.WriteString(moduleId, MaxNameBytes);
            writer.Bits.WriteBool(end >= resources.Count);
            writer.Bits.WriteVarUInt32((uint)(end - start));
            for (int i = start; i < end; i++)
            {
                writer.Bits.WriteString(resources[i].ObjectId, MaxNameBytes);
                writer.Bits.WriteUInt64(resources[i].Hash);
            }

            records.Add(writer.ToArray());
            start = end;
        }
        while (start < resources.Count);
        return records;
    }

    /// <summary>
    /// Writes a table in records of at most <see cref="MaxChunkSize"/> bytes.
    /// Each identifier is written as the length of the prefix it shares with
    /// the previous one in the record, then the rest.
    /// </summary>
    public static List<byte[]> WriteTable(string name, string[] identifiers)
    {
        var records = new List<byte[]>();
        int start = 0;
        do
        {
            int end = start;
            int size = 48 + MaxNameBytes;
            while (end < identifiers.Length && size + Encoding.UTF8.GetByteCount(identifiers[end]) + 8 <= MaxChunkSize)
            {
                size += Encoding.UTF8.GetByteCount(identifiers[end]) + 8;
                end++;
            }

            var writer = new RecordWriter(size);
            writer.Bits.WriteString(name, MaxNameBytes);
            writer.Bits.WriteVarUInt32((uint)identifiers.Length);
            writer.Bits.WriteVarUInt32((uint)start);
            writer.Bits.WriteVarUInt32((uint)(end - start));
            string previous = string.Empty;
            for (int i = start; i < end; i++)
            {
                string identifier = identifiers[i];
                int shared = SharedPrefix(previous, identifier);
                writer.Bits.WriteVarUInt32((uint)shared);
                writer.Bits.WriteString(identifier.AsSpan(shared), ISessionTables.MaxIdentifierBytes);
                previous = identifier;
            }

            records.Add(writer.ToArray());
            start = end;
        }
        while (start < identifiers.Length);
        return records;
    }

    public static byte[] WriteTablesDone(int count)
    {
        var writer = new RecordWriter(8);
        writer.Bits.WriteVarUInt32((uint)count);
        return writer.ToArray();
    }

    public static byte[] WriteWorldEntry(PlayerIdentity identity, WorldEntry entry, Guid worldId)
    {
        var writer = new RecordWriter(80 + MaxNameBytes);
        Span<byte> uuid = stackalloc byte[16];
        identity.Uuid.TryWriteBytes(uuid, bigEndian: true, out _);
        writer.Bits.WriteBytes(uuid);
        writer.Bits.WriteString(identity.Name, MaxNameBytes);
        writer.Bits.WriteUInt32(entry.Dimension.Value);
        writer.Bits.WriteWorldPosition(entry.Position);
        worldId.TryWriteBytes(uuid, bigEndian: true, out _);
        writer.Bits.WriteBytes(uuid);
        return writer.ToArray();
    }

    public static byte[] WriteRefused(RefusalReason reason, string subject, string message)
    {
        var writer = new RecordWriter(32 + MaxSubjectBytes + MaxMessageBytes);
        writer.Bits.WriteByte((byte)reason);
        writer.Bits.WriteString(Truncate(subject, MaxSubjectBytes), MaxSubjectBytes);
        writer.Bits.WriteString(Truncate(message, MaxMessageBytes), MaxMessageBytes);
        return writer.ToArray();
    }

    public static byte[] WriteOpened(bool opened, string text)
    {
        var writer = new RecordWriter(8 + MaxMessageBytes);
        writer.Bits.WriteBool(opened);
        writer.Bits.WriteString(Truncate(text, MaxMessageBytes), MaxMessageBytes);
        return writer.ToArray();
    }

    // ---- Reading: each returns false for bytes that are not a record of its kind ----

    /// <summary>Reads the request of the host to open to the network, which carries nothing.</summary>
    public static bool ReadOpen(ReadOnlySpan<byte> payload) => payload.IsEmpty;

    public static bool ReadOpened(ReadOnlySpan<byte> payload, out bool opened, out string text)
    {
        var reader = new BitReader(payload);
        opened = reader.ReadBool();
        text = reader.ReadString(MaxMessageBytes);
        return End(ref reader);
    }

    public static bool ReadHello(ReadOnlySpan<byte> payload, out byte version, out bool encrypt, out byte[] key, out byte[] random)
    {
        var reader = new BitReader(payload);
        version = reader.ReadByte();
        encrypt = reader.ReadBool();
        key = [];
        random = [];
        if (encrypt)
        {
            key = new byte[EphemeralKeySize];
            random = new byte[RandomSize];
            reader.ReadBytes(key);
            reader.ReadBytes(random);
        }

        return End(ref reader);
    }

    public static bool ReadServerHello(ReadOnlySpan<byte> payload, out byte version, out bool encrypt, out byte[] key, out byte[] random, out byte[] identityKey, out byte[] signature)
    {
        var reader = new BitReader(payload);
        version = reader.ReadByte();
        encrypt = reader.ReadBool();
        key = [];
        random = [];
        identityKey = [];
        signature = [];
        if (encrypt)
        {
            key = new byte[EphemeralKeySize];
            random = new byte[RandomSize];
            reader.ReadBytes(key);
            reader.ReadBytes(random);
            uint length = reader.ReadVarUInt32();
            if (length > MaxIdentityKeySize)
            {
                return false;
            }

            identityKey = new byte[length];
            reader.ReadBytes(identityKey);
            signature = new byte[SignatureSize];
            reader.ReadBytes(signature);
        }

        return End(ref reader);
    }

    public static bool ReadAuthenticate(ReadOnlySpan<byte> payload, out string playerName, out byte[] credentials)
    {
        var reader = new BitReader(payload);
        playerName = reader.ReadString(MaxNameBytes);
        uint length = reader.ReadVarUInt32();
        credentials = [];
        if (length > INetworkPlayers.MaxCredentialsSize)
        {
            return false;
        }

        credentials = new byte[length];
        reader.ReadBytes(credentials);
        return End(ref reader);
    }

    public static bool ReadManifest(ReadOnlySpan<byte> payload, out List<ModuleFingerprint> modules)
    {
        var reader = new BitReader(payload);
        uint count = reader.ReadVarUInt32();
        modules = [];
        if (count > Compatibility.MaxModules)
        {
            return false;
        }

        for (int i = 0; i < count && !reader.HasError; i++)
        {
            string id = reader.ReadString(MaxNameBytes);
            string version = reader.ReadString(MaxVersionBytes);
            var side = (Side)reader.ReadByte();
            byte[] content = new byte[SHA256.HashSizeInBytes];
            reader.ReadBytes(content);
            if (id.Length == 0 || side is not (Side.Client or Side.Server or Side.Both))
            {
                return false;
            }

            modules.Add(new ModuleFingerprint(id, version, side, content));
        }

        return End(ref reader);
    }

    public static bool ReadContentQuery(ReadOnlySpan<byte> payload, out string moduleId)
    {
        var reader = new BitReader(payload);
        moduleId = reader.ReadString(MaxNameBytes);
        return End(ref reader) && moduleId.Length > 0;
    }

    public static bool ReadContentList(ReadOnlySpan<byte> payload, out string moduleId, out bool last, List<ResourceFingerprint> into, int limit)
    {
        var reader = new BitReader(payload);
        moduleId = reader.ReadString(MaxNameBytes);
        last = reader.ReadBool();
        uint count = reader.ReadVarUInt32();
        if (count > limit - into.Count)
        {
            return false;
        }

        for (int i = 0; i < count && !reader.HasError; i++)
        {
            string objectId = reader.ReadString(MaxNameBytes);
            ulong hash = reader.ReadUInt64();
            into.Add(new ResourceFingerprint(objectId, hash));
        }

        return End(ref reader);
    }

    /// <summary>Reads a record of a table into the identifiers received so far.</summary>
    /// <param name="payload">The record.</param>
    /// <param name="tables">The tables being received, by name; a new name adds one, at most <paramref name="maxTables"/>.</param>
    /// <param name="maxTables">The most tables the client expects.</param>
    public static bool ReadTable(ReadOnlySpan<byte> payload, Dictionary<string, TableReceipt> tables, int maxTables)
    {
        var reader = new BitReader(payload);
        string name = reader.ReadString(MaxNameBytes);
        uint total = reader.ReadVarUInt32();
        uint start = reader.ReadVarUInt32();
        uint count = reader.ReadVarUInt32();
        if (reader.HasError || name.Length == 0 || total > ISessionTables.MaxEntries || start > total || count > total - start)
        {
            return false;
        }

        if (!tables.TryGetValue(name, out TableReceipt? receipt))
        {
            if (tables.Count >= maxTables)
            {
                return false;
            }

            // The list grows with what arrives: a server cannot make the client allocate a table it never sends.
            receipt = new TableReceipt((int)total);
            tables.Add(name, receipt);
        }

        if (receipt.Total != total || start != receipt.Received)
        {
            return false;
        }

        string previous = string.Empty;
        for (uint i = 0; i < count; i++)
        {
            uint shared = reader.ReadVarUInt32();
            string rest = reader.ReadString(ISessionTables.MaxIdentifierBytes);
            if (reader.HasError || shared > previous.Length)
            {
                return false;
            }

            string identifier = string.Concat(previous.AsSpan(0, (int)shared), rest);
            if (identifier.Length == 0 || Encoding.UTF8.GetByteCount(identifier) > ISessionTables.MaxIdentifierBytes)
            {
                return false;
            }

            receipt.Identifiers.Add(identifier);
            previous = identifier;
        }

        return End(ref reader);
    }

    public static bool ReadTablesDone(ReadOnlySpan<byte> payload, out int count)
    {
        var reader = new BitReader(payload);
        uint value = reader.ReadVarUInt32();
        count = (int)Math.Min(value, int.MaxValue);
        return End(ref reader);
    }

    public static bool ReadWorldEntry(ReadOnlySpan<byte> payload, out PlayerIdentity identity, out WorldEntry entry, out Guid worldId)
    {
        var reader = new BitReader(payload);
        Span<byte> uuid = stackalloc byte[16];
        reader.ReadBytes(uuid);
        identity = new PlayerIdentity(new Guid(uuid, bigEndian: true), reader.ReadString(MaxNameBytes));
        uint dimension = reader.ReadUInt32();
        WorldPosition position = reader.ReadWorldPosition();
        entry = new WorldEntry(new DimensionId(dimension), position);
        reader.ReadBytes(uuid);
        worldId = new Guid(uuid, bigEndian: true);
        return End(ref reader) && identity.IsValid;
    }

    public static bool ReadRefused(ReadOnlySpan<byte> payload, out RefusalReason reason, out string subject, out string message)
    {
        var reader = new BitReader(payload);
        byte value = reader.ReadByte();
        subject = reader.ReadString(MaxSubjectBytes);
        message = reader.ReadString(MaxMessageBytes);
        reason = Enum.IsDefined((RefusalReason)value) ? (RefusalReason)value : RefusalReason.Malformed;
        return End(ref reader);
    }

    private static bool End(ref BitReader reader) => !reader.HasError && reader.RemainingBits < 8;

    private static int SharedPrefix(string a, string b)
    {
        int length = Math.Min(Math.Min(a.Length, b.Length), 255);
        int i = 0;
        while (i < length && a[i] == b[i])
        {
            i++;
        }

        // Never split a surrogate pair: the rest must be valid UTF-16 on its own.
        if (i > 0 && i < b.Length && char.IsLowSurrogate(b[i]))
        {
            i--;
        }

        return i;
    }

    private static string Truncate(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        int length = Math.Min(text.Length, maxBytes / 4);
        if (length > 0 && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        return text[..length];
    }

    /// <summary>A table that the client is receiving.</summary>
    internal sealed class TableReceipt(int total)
    {
        /// <summary>Gets the number of entries the server announced.</summary>
        public int Total { get; } = total;

        /// <summary>Gets the entries received so far, in order.</summary>
        public List<string> Identifiers { get; } = [];

        public int Received => Identifiers.Count;

        public bool IsComplete => Received == Total;
    }

    /// <summary>A buffer and a writer on it, for one record.</summary>
    private ref struct RecordWriter
    {
        private readonly byte[] _buffer;

        public RecordWriter(int capacity)
        {
            _buffer = new byte[capacity];
            Bits = new BitWriter(_buffer);
        }

        public BitWriter Bits;

        public readonly byte[] ToArray()
        {
            if (Bits.HasError)
            {
                throw new InvalidOperationException("A record of the handshake did not fit its buffer or held a value it cannot carry.");
            }

            return _buffer.AsSpan(0, Bits.BytesWritten).ToArray();
        }
    }
}
