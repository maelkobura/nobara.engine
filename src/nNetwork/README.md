# nNetwork

This page is the module sheet of nNetwork, the network module. It describes
what the module provides to other modules and the rules it enforces. Terms
are defined in [the glossary](../../docs/explanation/glossary.md).

## Purpose

nNetwork writes and reads the data that client and server exchange: bit
packing in pooled buffers, quantization declared on fields, and a source
generator that writes the serialization of the structs that modules mark,
in full or as a difference from a baseline.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
None.
<!-- nobara:generated:end -->

The source generator `Nobara.Network.Generators` is not a module and is
never shipped with a game: the SDK attaches it to the compilation of
nNetwork and of every module that depends on `nobara.network` directly (see
[the SDK page](../../tools/Nobara.Sdk/README.md#source-generators)).

## Entry points

The module registers no service yet: its types are used directly.

| Member | Use |
| --- | --- |
| `[NetSerializable]` | Marks a partial struct that the generator serializes. The guide [Make a type serializable](../../docs/guides/make-a-type-serializable.md) shows it. |
| `[NetIgnore]`, `[NetBits]`, `[NetRange]`, `[NetVarInt]`, `[NetQuantize]` | Choose the encoding of a field: left off the wire, a number of bits, bounds, a variable-length integer, a quantization. |
| `NetSerializer` | Calls the generated members: `Write`, `Read`, `HasChanges`, `WriteDelta`, `ReadDelta`, `MaxBitCount`, `MaxDeltaBitCount`. |
| `INetSerializable<TSelf>` | The interface the generator implements. Generic code constrains a type parameter to it; it is never implemented by hand. |
| `BitWriter`, `BitReader` | Write and read values bit by bit into a span, with no allocation. Both are `ref struct`s. |
| `QuantizedFloat` | A quantization between two bounds with a precision: its number of bits, its steps, and its largest error. |
| `CompressedQuaternion` | The compression of a rotation into three components. |
| `NetComparison` | Tells whether two values would be written identically; the generated differences use it. |
| `NetworkBufferPool`, `NetworkBuffer` | A pool of byte buffers by powers of two, and a rented buffer with the number of bytes in use. |

<!-- nobara:generated:begin states -->
States provided: none.
<!-- nobara:generated:end -->

### Serializable structs

A struct marked `[NetSerializable]` is `partial`, not generic, not a
`ref struct`, and unmanaged; the types that contain it are `partial` and not
generic. Every instance field is serialized in declaration order, except the
fields marked `[NetIgnore]`. A serialized field is not `readonly`, and the
struct has no auto-implemented instance property. Client and server run the
same build of a module, so the order of the fields needs no version: the
connection handshake checks that both have the same versions of modules.

| Field type | Default encoding | Attributes |
| --- | --- | --- |
| `bool` | 1 bit | — |
| Integer types | Full width | `[NetBits(n)]` (unsigned types only), `[NetRange(min, max)]`, `[NetVarInt]` |
| Enumeration | The bits of the range of its declared values; for a `[Flags]` enumeration, the bits of all its flags | — |
| `float` | 32 bits | `[NetQuantize(min, max, precision)]` |
| `double` | 64 bits | — |
| `Vector2`, `Vector3` | 32 bits per component | `[NetQuantize(min, max, precision)]`, per component |
| `Quaternion` | Three components of 12 bits and a 2-bit index; the zero quaternion, the default value, is written as the identity | `[NetBits(n)]`, 2 to 20 bits per component |
| `WorldPosition` | Chunk coordinates as signed variable-length integers, then 32 bits per component of the position in the chunk | `[NetQuantize(precision)]` for the position in the chunk |
| Another serializable struct | Its own serialization | — |

An enumeration with a negative flag, or with a value above `long.MaxValue`,
takes the full width of its underlying type.

The generator implements, for each marked struct:

- `Write` and `Read`: every serialized field. `Read` sets an ignored field
  to its default value.
- `WriteDelta` and `ReadDelta`: one change bit per serialized field, followed
  by the field when it changed. A nested struct is itself written as a
  difference. `ReadDelta` keeps the value of the baseline for unchanged and
  ignored fields, and the baseline and the result may be the same variable.
- `HasChanges`: whether at least one field would be written differently.
- `MaxBitCount` and `MaxDeltaBitCount`: the largest sizes of both writes, to
  rent a buffer large enough.

A field changes when its written form changes: full floats are compared bit
for bit, quantized ones by their codes, so a change smaller than the
precision is not sent.

### Wire format

Values are written lowest bit first, with no alignment between them, except
raw bytes and strings, which start at the next byte boundary after zero
padding bits.

| Value | Encoding |
| --- | --- |
| Integer on n bits | Its n lowest bits. A signed integer is written in two's complement. |
| Integer between bounds | Its offset from the smallest value, on the bits that the largest offset needs. |
| Variable-length integer | Groups of 7 bits, lowest first, each with a continuation bit as its eighth bit: 1 to 5 groups for 32 bits, 1 to 10 for 64 bits. A signed value is zigzag-encoded first. |
| Float, double | The 32 or 64 bits of the IEEE 754 value. Only finite values are written. |
| Quantized float | The number of steps from the smallest value, from 0 to the number of steps, on the bits that this number needs. The steps are the smallest number no wider than the precision, give or take one part in a million. |
| Quaternion | The index of its largest component on 2 bits, then the three other components in the order X, Y, Z, W, each quantized from minus to plus the inverse of the square root of two. The quaternion is negated first when its largest component is negative. |
| World position | Its three chunk coordinates as signed variable-length integers, then its position in the chunk, in full or quantized from 0 to the size of a chunk. |
| Raw bytes | The bytes, from the next byte boundary. Their count is not written. |
| String | Its length in UTF-8 bytes as a variable-length integer, then its UTF-8 bytes from the next byte boundary. |
| Difference | For each serialized field, one bit set when the field changed, then the field. |

### Buffers

A `NetworkBufferPool` rents buffers whose size is the power of two at or
above the size asked for, from 256 bytes to its largest size, 1 MiB by
default. A buffer belongs to whoever rented it until it is returned, with
`Dispose` or `Return`, or handed to an API that documents that it takes it
over. A rented buffer keeps the content of its last owner; `BitWriter`
clears the bytes it writes, and `CreateReader` reads only the `Length` bytes
in use.

## Events

None.

## Configuration

<!-- nobara:generated:begin configuration -->
None.
<!-- nobara:generated:end -->

## Resources

None.

## Constraints

- No allocation: writing and reading, full or as a difference, and renting
  and returning buffers of a warm pool allocate nothing. The generated code
  calls only `BitWriter`, `BitReader`, and the helpers of the module, with no
  reflection, so it is compatible with ahead-of-time compilation. A cold pool
  allocates a buffer when none of its size is free.
- Threads: a `BitWriter`, a `BitReader`, and a `NetworkBuffer` belong to one
  thread at a time. A `NetworkBufferPool` may be used from any thread. Each
  context creates its own pool; nothing is shared between contexts.
- Malformed input: a `BitReader` never reads outside its span and never
  throws for its input. A read past the end, or of a value that its encoding
  cannot produce, sets `HasError`, and every later read returns a default
  value. Generated reads return `false` then; check the result before using
  any field. Floats read are always finite, and a world position read is
  always in its chunk.
- Values that cannot be written: a value out of its bounds, a float that is
  not finite, or a write that does not fit sets `HasError` on the writer, and
  every later write writes nothing. A quantized value out of its bounds,
  infinities included, is clamped instead; only not a number fails. Once `HasError` is set, the content of the buffer is not
  to be sent.
- Errors of the generator are compilation errors `NOB601` to `NOB606`, listed
  in [the analyzer reference](../../docs/reference/analyzers.md#network-serialization).

## Known limitations

- No transport, connection, message, or replication yet: the module provides
  only the serialization.
- Strings are meant for the connection handshake: a serializable struct has no
  string field.
- Collections and fixed-size buffers cannot be serialized fields.
- The SDK attaches the generator to the modules whose dependency on
  `nobara.network` is a local project; a dependency restored as a package
  does not bring it yet.
