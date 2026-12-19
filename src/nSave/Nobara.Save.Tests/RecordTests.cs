// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Save.Records;

namespace Nobara.Save.Tests;

/// <summary>The records of the save format: each envelope, the version of the format, and the evolution of a message.</summary>
public sealed class RecordTests
{
    private static readonly Guid World = new("2f6c1d8e-4b3a-4c9d-8e7f-1a2b3c4d5e6f");

    [Fact]
    public void EachEnvelopeRoundTrips()
    {
        var component = new ComponentRecord { Type = "example.save.health", Version = 2, Data = ByteString.CopyFrom(1, 2, 3) };
        var entity = new EntityRecord { PersistentId = 42, Definition = "entity:example.save.pig", Components = { component } };
        var section = new Section { Module = "example.weather", Name = "clouds", Version = 3, Data = ByteString.CopyFrom(9, 8), FormatVersion = SaveFormat.Version };
        var world = new WorldRecord
        {
            FormatVersion = SaveFormat.Version,
            Uuid = ByteString.CopyFrom(World.ToByteArray(bigEndian: true)),
            Modules = { new ModuleVersion { Id = "nobara.save", Version = "1.0.0" } },
            NextPersistentId = 43,
            GameTime = 123_456,
        };
        var dimension = new DimensionRecord { FormatVersion = SaveFormat.Version, Generator = "generator:example.save.hills", Seed = 77, Time = 9_000 };
        var chunk = new ChunkRecord
        {
            FormatVersion = SaveFormat.Version,
            Voxel = ByteString.CopyFrom(2, 0, 0, 0, 0, 0),
            BlockStates = { "block:nobara.air" },
            Sections = { new Section { Module = "nobara.lighting", Name = "light", Version = 1, Data = ByteString.CopyFrom(5) } },
            Entities = { entity },
        };
        var column = new ColumnRecord { FormatVersion = SaveFormat.Version, Heights = { Enumerable.Range(0, 1024).Select(i => i - 512) } };
        var player = new PlayerRecord { FormatVersion = SaveFormat.Version, Uuid = ByteString.CopyFrom(World.ToByteArray(bigEndian: true)), Name = "Ada", Dimension = 1, Entity = entity };

        Assert.Equal(world, RoundTrip(WorldRecord.Parser, world, r => r.FormatVersion));
        Assert.Equal(dimension, RoundTrip(DimensionRecord.Parser, dimension, r => r.FormatVersion));
        Assert.Equal(chunk, RoundTrip(ChunkRecord.Parser, chunk, r => r.FormatVersion));
        Assert.Equal(column, RoundTrip(ColumnRecord.Parser, column, r => r.FormatVersion));
        Assert.Equal(player, RoundTrip(PlayerRecord.Parser, player, r => r.FormatVersion));
        Assert.Equal(section, RoundTrip(Section.Parser, section, r => r.FormatVersion));
        Assert.Equal(entity, EntityRecord.Parser.ParseFrom(entity.ToByteArray()));
        Assert.Equal(component, ComponentRecord.Parser.ParseFrom(component.ToByteArray()));
        Assert.Equal(World, new Guid(world.Uuid.Span, bigEndian: true));
    }

    [Fact]
    public void ARecordWithoutVersionOrNotARecordIsCorrupted()
    {
        Assert.Equal(StorageFailure.Corrupted, SaveFormat.TryRead(WorldRecord.Parser, new WorldRecord { NextPersistentId = 1 }.ToByteArray(), r => r.FormatVersion, out WorldRecord? missing));
        Assert.Null(missing);
        Assert.Equal(StorageFailure.Corrupted, SaveFormat.TryRead(WorldRecord.Parser, [0xFF, 0xFF, 0xFF], r => r.FormatVersion, out _));
    }

    [Fact]
    public void ARecordOfANewerFormatIsRefused()
    {
        byte[] bytes = new DimensionRecord { FormatVersion = SaveFormat.Version + 1, Seed = 1 }.ToByteArray();

        Assert.Equal(StorageFailure.UnsupportedVersion, SaveFormat.TryRead(DimensionRecord.Parser, bytes, r => r.FormatVersion, out DimensionRecord? record));
        Assert.Null(record);
    }

    [Fact]
    public void AFieldAddedLaterIsReadAndKeptByThisVersion()
    {
        // A later version adds field 20, a string, to the metadata of a world.
        byte[] current = new WorldRecord { FormatVersion = SaveFormat.Version, NextPersistentId = 7 }.ToByteArray();
        var later = new MemoryStream();
        later.Write(current);
        using (var output = new CodedOutputStream(later, leaveOpen: true))
        {
            output.WriteTag(20, WireFormat.WireType.LengthDelimited);
            output.WriteString("from a later version");
        }

        Assert.Equal(StorageFailure.None, SaveFormat.TryRead(WorldRecord.Parser, later.ToArray(), r => r.FormatVersion, out WorldRecord? record));
        Assert.Equal(7UL, record!.NextPersistentId);

        // Written again, the record still holds the field this version does not know.
        Assert.Equal(later.ToArray(), record.ToByteArray());
    }

    [Fact]
    public void ARotationThatIsNotAQuaternionReadsAsNone()
    {
        var converter = new TransformConverter();

        Assert.Equal(System.Numerics.Quaternion.Identity, converter.Read(new TransformRecord(), default, 1, null!).Rotation);
        Assert.Equal(System.Numerics.Quaternion.Identity, converter.Read(new TransformRecord { RotationW = float.NaN }, default, 1, null!).Rotation);
        Assert.Equal(System.Numerics.Quaternion.Identity, converter.Read(new TransformRecord { RotationW = 2 }, default, 1, null!).Rotation);
    }

    private static T RoundTrip<T>(MessageParser<T> parser, T record, Func<T, uint> version)
        where T : IMessage<T>
    {
        Assert.Equal(StorageFailure.None, SaveFormat.TryRead(parser, record.ToByteArray(), version, out T? read));
        return read!;
    }
}
