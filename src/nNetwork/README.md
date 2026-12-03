# nNetwork

This page is the module sheet of nNetwork, the network module. It describes
what the module provides to other modules and the rules it enforces. Terms
are defined in [the glossary](../../docs/explanation/glossary.md).

## Purpose

nNetwork carries data between a client and a server. It listens and connects
through transports, UDP on LiteNetLib by default and others in extensions,
opens the channels of the protocol, and lets modules exchange typed
messages, validated and rate-limited on the server. It also writes and reads
that data: bit packing in pooled buffers, quantization declared on fields,
and a source generator that writes the serialization of the structs that
modules mark, in full or as a difference from a baseline.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
No module.

Third-party libraries: `LiteNetLib` 2.1.5.
<!-- nobara:generated:end -->

nNetwork uses LiteNetLib (MIT), a reliable UDP library, for its UDP
transport. LiteNetLib stays inside the module: no type of it appears in the
API, and its threads never run code of nNetwork or of other modules.

The source generator `Nobara.Network.Generators` is not a module and is
never shipped with a game: the SDK attaches it to the compilation of
nNetwork and of every module that depends on `nobara.network` directly (see
[the SDK page](../../tools/Nobara.Sdk/README.md#source-generators)).

## Entry points

nNetwork publishes two services in each context:

| Service | Use |
| --- | --- |
| `INetwork` | Listen or connect, follow the connections, declare message types, subscribe handlers, and send messages. The guide [Send a message between client and server](../../docs/guides/send-a-message.md) shows it. |
| `INetworkTransports` | Where a transport extension registers its transport. |

The types used with them:

| Member | Use |
| --- | --- |
| `NetworkTransport`, `ITransportEvents` | What a transport implements, and what it tells nNetwork. |
| `NetworkChannel`, `NetworkChannels` | The channels and their guarantees. |
| `NetworkConnection` | One connection, its state, and its counters. |
| `MessageType<T>`, `MessageDirection`, `MessageRate` | A declared message type, which side sends it, and the rate a server accepts. |
| `MessageHandler<T>`, `ConnectionHandler`, `NetworkSubscription` | The handlers of messages and of connections, and the handle that removes them. |
| `[NetSerializable]` | Marks a partial struct that the generator serializes. The guide [Make a type serializable](../../docs/guides/make-a-type-serializable.md) shows it. |
| `[NetIgnore]`, `[NetBits]`, `[NetRange]`, `[NetVarInt]`, `[NetQuantize]` | Choose the encoding of a field: left off the wire, a number of bits, bounds, a variable-length integer, a quantization. |
| `NetSerializer` | Calls the generated members: `Write`, `Read`, `HasChanges`, `WriteDelta`, `ReadDelta`, `MaxBitCount`, `MaxDeltaBitCount`. |
| `INetSerializable<TSelf>` | The interface the generator implements. Generic code constrains a type parameter to it; it is never implemented by hand. |
| `BitWriter`, `BitReader` | Write and read values bit by bit into a span, with no allocation. Both are `ref struct`s. |
| `QuantizedFloat` | A quantization between two bounds with a precision: its number of bits, its steps, and its largest error. |
| `CompressedQuaternion` | The compression of a rotation into three components. |
| `NetComparison` | Tells whether two values would be written identically; the generated differences use it. |
| `NetworkBufferPool`, `NetworkBuffer` | A pool of byte buffers by powers of two, and a rented buffer with the number of bytes in use. `INetwork.Buffers` is the pool of the context. |

<!-- nobara:generated:begin states -->
States provided: none.
<!-- nobara:generated:end -->

### Transports

A transport carries whole packets between two sides, on the channels below,
and gives each channel at least its guarantee. nNetwork builds everything
else on it: connections, messages, and their checks.

| A transport provides | nNetwork provides |
| --- | --- |
| Listening and connecting, by an address in its own syntax | Roles: a server listens, a client connects |
| Sending and receiving packets on a channel | Messages, grouped into packets, and their checks |
| Reliability, order, and sequencing of each channel; the splitting of a large packet on a reliable channel | Rate limits, size limits, and rejection of malformed messages |
| Disconnection, and the reason for it | Connection objects, their handlers, and their counters |
| The largest packet sent whole (MTU) | The size of the packets it groups |
| Its counters: packets, bytes, losses, round trip | Counters by channel |

Every member of a transport runs on the loop thread of its context. A
transport that has threads of its own queues their events and hands them
over in `Poll`; no exception of those threads may escape. One instance
either listens or connects. A transport extension creates one instance per
context, registers it with `INetworkTransports.Register` when it
initializes, and disposes it when it is released; nNetwork stops it when
nNetwork stops.

The UDP transport, named `udp`, is part of nNetwork. LiteNetLib provides its
reliability, order, sequencing, and splitting, with one LiteNetLib channel
per channel of nNetwork. It listens on `host:port`, where an empty host
means every interface, IPv4 and IPv6, and port 0 takes any free port. It
accepts a connection only with the key of the protocol, and refuses it when
`network.maxConnections` connections are open. It discovers the MTU of each
path, starting from a small packet.

A server may listen with several transports at once: a listen server uses
memory for the player who hosts the game and UDP for the others. A client
has one connection.

### Channels

| Channel | Guarantee | Content |
| --- | --- | --- |
| `Snapshots` | Unreliable, sequenced | The state of entities and grids |
| `Inputs` | Unreliable, sequenced | The inputs of the player |
| `Chunks` | Reliable, ordered | Whole chunks and their differences |
| `Lod` | Reliable, ordered | Reserved for level-of-detail tiles |
| `Messages` | Reliable, ordered | Reliable messages of modules |
| `UnreliableMessages` | Unreliable | Unreliable messages of modules |

Each channel is independent: a large transfer of chunks does not hold back
the messages. A sequenced packet that arrives after a later one is dropped.

### Connections

A `NetworkConnection` stands for the other side: on a server, one per
client; on a client, the one to the server. It is `Connecting` on a client
until the server answers, then `Connected`, then `Disconnected` for good,
with a `DisconnectReason`: `Closed` by this side, `ClosedByPeer`, `Timeout`
after `network.timeout` with nothing received, `ConnectionFailed`,
`Rejected` by a full server, `TooManyRejectedMessages`, or `TransportError`.
The handlers of `SubscribeConnections` run when a connection opens or
closes, on the loop thread; `Disconnect` and `Stop` call them before they
return.

There is no handshake yet: a connection is open as soon as its transport is.

### Typed messages

A module declares each message type once per context, when it initializes,
with `Declare<T>`: a name unique in the distribution, a channel, a direction
(`ClientToServer`, `ServerToClient`, or `Both`), and the rate a server
accepts from one connection. The struct `T` is serializable; its largest
size is what its serialization writes at most, so it needs no declaration.
Client and server declare the same types. The identifier of a type on the
wire is a 32-bit hash of its name; two names with the same hash are refused.

| Limit | Value |
| --- | --- |
| Largest message on a reliable channel | 64 KiB |
| Largest message on an unreliable channel | 1,193 bytes, so that it fits in one packet |
| Default rate | 30 messages per second, in bursts of 60 |

`Send` writes the message at once, into a buffer of the connection, and
queues it on its channel; `SendToAll`, on a server, writes it once for every
connected client. The messages of a frame are grouped into packets of at
most 1,200 bytes, or the largest packet of the connection on an unreliable
channel, and handed to the transport in the phase `PostSimulation`. A
message larger than that goes alone on a reliable channel, which the
transport splits; on an unreliable channel, it is dropped and counted, as a
lost packet would be.

Received packets are read in the phase `Input`, before the handlers of that
phase of the modules that depend on nNetwork. Handlers of a type run in the
order they subscribed; an exception is charged to the module of the handler,
with its error policy, and the other handlers still run.

A packet is a sequence of records: the identifier of the type on 4 bytes,
little endian, the length of the message as a variable-length integer, then
the message, starting on a byte boundary.

### Validation

A server trusts nothing a client sends. Before a handler runs, each message
is checked, and rejected when:

- its header is truncated (the rest of the packet is dropped);
- no declared type has its identifier;
- it arrives on another channel than the one of its type;
- the server does not receive its type (`ServerToClient`);
- it is longer than the largest message of its type;
- it is more frequent than the rate of its type, for this connection;
- it does not decode, or leaves bytes after its fields.

A rejected message is counted on the connection (`RejectedMessages`) and on
its channel, and logged: the first rejection of a connection as a warning,
the next ones at the debug level. A rejection does not stop the reading of
the other messages of the packet. Rejections fill a bucket of
`network.rejectionLimit` per connection, emptied by one each second; when
it overflows, the server closes the connection with
`TooManyRejectedMessages`. A client checks the same things, except the rate,
and never closes its connection for them.

### Measurements

A connection gives two kinds of counters:

- `GetChannelStatistics(channel)`: the messages sent, received, rejected,
  and dropped, and the packets and bytes that nNetwork handed to the
  transport or received from it, by channel;
- `Statistics`: the counters of the transport, headers and resends
  included: packets and bytes sent and received, packets lost, and the round
  trip time, also given by `RoundTripTime`.

The profiler of the core measures the time of the receipt and of the
sending, as the handlers of nNetwork in the phases `Input` and
`PostSimulation`.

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

None on the event bus. The handlers of `INetwork.SubscribeConnections` hear
the opening and the closing of connections.

## Configuration

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `network.address` | user | string | `` |  | server |
| `network.maxConnections` | user | int | `256` | 1 to 4096 | server |
| `network.port` | user | int | `24600` | 1 to 65535 | server |
| `network.rejectionLimit` | distribution | int | `20` | 0 to 100000 | server |
| `network.timeout` | distribution | int | `10000` | 1000 to 120000 | both |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `network.address` | The address the UDP transport of a server listens on with `Listen()`: empty for every interface, or one IPv4 address. |
| `network.port` | The UDP port a server listens on with `Listen()`. |
| `network.maxConnections` | The most connections a server accepts on each transport. Read when a transport starts listening. |
| `network.timeout` | The time, in milliseconds, after which a connection that receives nothing closes with `Timeout`. Read at initialization. |
| `network.rejectionLimit` | The size of the bucket of rejected messages of a connection, emptied by one each second; when it overflows, the server closes the connection. 0 never closes. Read at initialization. |

## Resources

None.

## Constraints

- Threads: call `INetwork` and read connections on the loop thread of the
  context. LiteNetLib receives and sends on threads of its own; its events
  wait in its queue until the loop thread polls them, so no code of nNetwork
  or of a handler runs elsewhere. A `NetworkBufferPool` may be used from any
  thread; a `BitWriter`, a `BitReader`, and a `NetworkBuffer` belong to one
  thread at a time. Each context has its own network and its own pool;
  nothing is shared between contexts.
- No allocation: sending and receiving messages, grouping them, and
  dispatching them to handlers allocate nothing once the buffers of the
  connections have grown to the traffic. So do writing and reading, full or
  as a difference, and renting and returning buffers of a warm pool. Opening
  and closing connections, declaring types, and subscribing handlers
  allocate. The generated code calls only `BitWriter`, `BitReader`, and the
  helpers of the module, with no reflection, so it is compatible with
  ahead-of-time compilation.
- Malformed input: a `BitReader` never reads outside its span and never
  throws for its input. A read past the end, or of a value that its encoding
  cannot produce, sets `HasError`, and every later read returns a default
  value. Generated reads return `false` then; check the result before using
  any field. Floats read are always finite, and a world position read is
  always in its chunk.
- Values that cannot be written: a value out of its bounds, a float that is
  not finite, or a write that does not fit sets `HasError` on the writer, and
  every later write writes nothing. A quantized value out of its bounds,
  infinities included, is clamped instead; only not a number fails. Once
  `HasError` is set, the content of the buffer is not to be sent; `Send`
  throws `ArgumentException` for such a message.
- Errors of the generator are compilation errors `NOB601` to `NOB606`, listed
  in [the analyzer reference](../../docs/reference/analyzers.md#network-serialization).

## Known limitations

- No handshake, encryption, authentication, or check of the versions of
  modules yet: any client that speaks the protocol connects, and the
  identifiers of message types are hashes of their names rather than numbers
  agreed for the session.
- No transport in memory yet: a server in the same process as its client
  still connects through UDP.
- Messages go to one connection or to all; sending to the clients that see a
  position or an entity waits for the area of interest.
- The UDP transport listens on every interface or on one IPv4 address; it
  cannot listen on a single IPv6 address.
- The MTU of a UDP connection starts small and grows while LiteNetLib
  discovers the path: early unreliable messages larger than about 500 bytes
  may be dropped.
- A transport stays registered for the life of its context: a transport
  extension disabled by its error policy is still polled. An exception
  thrown by the `Poll` of a transport is charged to nNetwork, whose policy
  stops the context.
- LiteNetLib puts a split reliable packet back together before nNetwork
  checks it: the size of a received packet is not bounded yet, only the size
  of each message in it.
- Connecting to a host name resolves it on the loop thread, which waits for
  the answer; an IP address does not wait.
- The profiler of the core has no counters: the counters of the network are
  read on the connections, not in the reports of the profiler.
- Strings are meant for the connection handshake: a serializable struct has no
  string field.
- Collections and fixed-size buffers cannot be serialized fields.
- The SDK attaches the generator to the modules whose dependency on
  `nobara.network` is a local project; a dependency restored as a package
  does not bring it yet.
