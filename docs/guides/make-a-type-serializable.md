# Make a type serializable

This guide makes the state of a harvester, in a fictional farming game,
serializable for the network: its position, heading, speed, crop, and tank.
The code excerpts come from
`src/nNetwork/Nobara.Network.Tests/Samples/HarvesterState.cs`, which the
tests of nNetwork compile and run.

Prerequisites:

- a module with a dependency on `nobara.network`: the SDK then runs the
  serialization generator in its compilation.

## 1. Mark a partial struct

Declare the data as a `partial struct` marked `[NetSerializable]`. Every
instance field is serialized in declaration order; the attributes on the
fields choose how many bits each one takes:

```csharp
[NetSerializable]
internal partial struct HarvesterState
{
    // Where the harvester is: exact chunk, position in the chunk to 1/256 of a block.
    [NetQuantize(1f / 256f)]
    public WorldPosition Position;

    // Its heading, on 10 bits per component.
    [NetBits(10)]
    public Quaternion Heading;

    // Its speed, from -5 to 15 blocks per second, to 1/20 of a block per second.
    [NetQuantize(-5f, 15f, 0.05f)]
    public float Speed;

    // The crop it cuts, on the 2 bits that three values need.
    public Crop Crop;

    // The fill of its tank, from 0 to 1000.
    [NetRange(0, 1000)]
    public int Grain;

    public bool Unloading;

    // The animation of the reel, which each client computes itself.
    [NetIgnore]
    public float ReelAngle;
}
```

The struct holds no reference, its fields are not `readonly`, and it has no
auto-implemented property. When one of these rules is broken, the build fails
with one of the errors `NOB601` to `NOB606` of [the analyzer
reference](../reference/analyzers.md#network-serialization), and the struct
gets no generated code.

Choose the encodings from what the other side needs:

- `[NetQuantize(min, max, precision)]` writes a float or a vector as a number
  of steps between two bounds, with an error of at most half the precision. A
  value out of the bounds is clamped.
- `[NetQuantize(precision)]` on a `WorldPosition` keeps the chunk exact and
  quantizes the position in the chunk: a harvester a billion blocks from the
  origin is as precise as one at the origin.
- `[NetRange(min, max)]` writes an integer on the bits that the interval
  needs; a value out of the bounds fails the write.
- `[NetVarInt]` takes fewer bits for small integers; `[NetBits(n)]` gives the
  bits of an unsigned integer, or of each component of a quaternion.
- An enumeration takes the bits of the range of its values, with no attribute.
- `[NetIgnore]` leaves a field off the wire.

The full list is in [the nNetwork module
sheet](../../src/nNetwork/README.md#serializable-structs).

## 2. Write and read the whole struct

Rent a buffer large enough for the largest write, write the struct, and set
the length of the buffer to the bytes written. On the other side, read it
back, and use the value only when the read succeeds:

```csharp
NetworkBuffer buffer = pool.Rent(NetSerializer.MaxBitCount<HarvesterState>() / 8 + 1);
BitWriter writer = buffer.CreateWriter();
NetSerializer.Write(ref writer, state);
buffer.Length = writer.BytesWritten;

BitReader reader = buffer.CreateReader();
bool valid = NetSerializer.Read(ref reader, out HarvesterState received);
buffer.Dispose();
return valid ? received : default;
```

A read fails on input that is too short or holds a value its encoding cannot
produce, such as a crop that does not exist; it never throws. Data from the
network is not trusted, so check the result before using any field.

## 3. Send only what changed

When the receiver already holds a state, called the baseline, write the
difference: one bit per field, followed by the fields that changed. The
receiver applies it to the same baseline:

```csharp
NetworkBuffer buffer = pool.Rent(NetSerializer.MaxDeltaBitCount<HarvesterState>() / 8 + 1);
BitWriter writer = buffer.CreateWriter();
NetSerializer.WriteDelta(ref writer, acknowledged, current);
buffer.Length = writer.BytesWritten;

// The receiver holds the same acknowledged state, and applies the changes to it.
BitReader reader = buffer.CreateReader();
bool valid = NetSerializer.ReadDelta(ref reader, acknowledged, out HarvesterState received);
buffer.Dispose();
return valid ? received : acknowledged;
```

When only the tank fills, the difference takes 6 bits of flags and the 10
bits of `Grain`. A change smaller than the precision of a quantized field is
not a change: `NetSerializer.HasChanges` tells whether anything would be
sent at all.

Writing, reading, and differences allocate nothing, and a warm pool lends its
buffers without allocating either.
