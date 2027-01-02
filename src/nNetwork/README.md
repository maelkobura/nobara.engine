# nNetwork

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="nNetwork" src="logo-light.png" width="334">
</picture>

This page is the module sheet of nNetwork, the network module. It describes
what the module provides to other modules and the rules it enforces. Terms
are defined in [the glossary](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md).

## Purpose

nNetwork carries data between a client and a server. It listens and connects
through transports, UDP on LiteNetLib by default and others in extensions,
opens the channels of the protocol, runs the connection handshake (keys and
encryption, identity of the server, authentication, compatibility of modules
and resources, session index tables, entry into the world), and lets modules
exchange typed messages, validated and rate-limited on the server. It carries
the inputs of the players, numbered by tick, keeps the clock of a client a
little ahead of its server, and lets a client follow the game time of its
server. It also writes and reads
that data: bit packing in pooled buffers, quantization declared on fields,
and a source generator that writes the serialization of the structs that
modules mark, in full or as a difference from a baseline.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

nNetwork.Entities:

<!-- nobara:generated:begin level nobara.network.entities -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

nNetwork.MemoryTransport:

<!-- nobara:generated:begin level nobara.network.memorytransport -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

nNetwork.Voxel:

<!-- nobara:generated:begin level nobara.network.voxel -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.context` | `^1.0` | Required |
| `nobara.event` | `^1.0` | Optional |
| `nobara.game` | `^1.0` | Optional |

Third-party libraries: `LiteNetLib` 2.1.5.
<!-- nobara:generated:end -->

nNetwork.Entities:

<!-- nobara:generated:begin dependencies nobara.network.entities -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.context` | `^1.0` | Required |
| `nobara.entity` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.network` | `^1.0` | Required |
| `nobara.event` | `^1.0` | Optional |
<!-- nobara:generated:end -->

nNetwork.MemoryTransport:

<!-- nobara:generated:begin dependencies nobara.network.memorytransport -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.context` | `^1.0` | Required |
| `nobara.network` | `^1.0` | Required |
<!-- nobara:generated:end -->

nNetwork.Voxel:

<!-- nobara:generated:begin dependencies nobara.network.voxel -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.entity` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.network` | `^1.0` | Required |
| `nobara.network.entities` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.voxel.renderer` | `^1.0` | Optional |

Third-party libraries: `K4os.Compression.LZ4` 1.3.8.
<!-- nobara:generated:end -->

nNetwork uses LiteNetLib (MIT), a reliable UDP library, for its UDP
transport. LiteNetLib stays inside the module: no type of it appears in the
API, and its threads never run code of nNetwork or of other modules.

nNetwork.Voxel uses K4os.Compression.LZ4 (MIT) to compress the chunks it
sends, in LZ4 blocks at the fastest level; no type of it appears in the API.

nNetwork needs nContext: a client ties its connection to its world session,
and a server lets players in while its session is active. The event bus is
optional: with it, nNetwork tells when a player leaves (see [Events](#events)).
The dimension of an entry into the world is a `DimensionId` of the contract
assembly of nGame, an optional dependency that need not be present.

The source generator `Nobara.Network.Generators` is not a module and is
never shipped with a game: the SDK attaches it to the compilation of
nNetwork and of every module that depends on `nobara.network` directly (see
[the SDK page](../../tools/Nobara.Sdk/README.md#source-generators)).

## Entry points

nNetwork publishes two services in each context:

| Service | Use |
| --- | --- |
| `INetwork` | Listen or connect, follow the connections, declare message types, subscribe handlers, and send messages. The guide [Send a message between client and server](https://github.com/NobaraEngine/docs/blob/main/guides/send-a-message.md) shows it. |
| `INetworkTransports` | Where a transport extension registers its transport. |

`INetwork.Objects` (`INetworkObjects`) replicates objects outside the ECS by
subscription; `INetwork.Players` (`INetworkPlayers`) gives the players in the world and
the hooks of the handshake; `INetwork.SessionTables` (`ISessionTables`) is
where modules register their session index tables; `INetwork.Areas`
(`IInterestAreas`) gives, on a server, the area of interest of each player
and the areas that hold a cell. `INetwork.Bots` (`INetworkBots`) starts, on a
client context, lightweight clients driven by a script (see [Bots](#bots)).

The types used with them:

| Member | Use |
| --- | --- |
| `NetworkTransport`, `ITransportEvents` | What a transport implements, and what it tells nNetwork. |
| `NetworkChannel`, `NetworkChannels` | The channels and their guarantees. |
| `NetworkConnection` | One connection, its state, its player, its refusal, and its counters. |
| `NetworkOpening`, `NetworkOpeningState` | A request of a client to open the integrated server of its process to the network, and its answer; see [Opening to the network](#opening-to-the-network). The guide [Host a solo game](https://github.com/NobaraEngine/docs/blob/main/guides/host-a-solo-game.md) shows it. |
| `NetworkPlayer`, `PlayerIdentity`, `WorldEntry` | A player in the world, who they are, and where they entered. |
| `IPlayerAuthenticator`, `AuthenticationResult`, `ICredentialsProvider` | The authentication module: checking credentials on the server, giving them on the client. The guide [Plug in an authentication module](https://github.com/NobaraEngine/docs/blob/main/guides/plug-in-an-authentication-module.md) shows it. |
| `IServerIdentityVerifier`, `ServerIdentity` | Whether a client trusts the identity key of a server. |
| `IPlayerEntryStep`, `PlayerEntryPreparation` | What a module prepares before a player enters the world; see [Entry steps](#entry-steps). |
| `IWorldEntryProvider` | Where a player enters the world when no entry step knows it. |
| `InterestArea`, `AreaCell`, `AreaExtent` | The area of interest of a player on a server, a cell of the size of a chunk, and the cylinder of cells around the center; see [Areas of interest](#areas-of-interest). |
| `AreaChange`, `AreaHandler`, `AreaCellHandler` | What changed about an area, and the handlers of the changes of areas and of the cells that enter and leave them. |
| `ConnectionRefusal`, `RefusalReason` | Why the handshake refused a connection. |
| `SessionTableRegistration`, `SessionTable` | A registered session index table, and the table agreed on a connection. |
| `IPlayerEntities` (nNetwork.Entities) | Links the players of a server to their entities; see [Players and their entities](#players-and-their-entities). |
| `INetworkEntities`, `NetworkEntitiesSettings` (nNetwork.Entities) | Replicates entities: marks components, replicates entities, adds visibility filters, and gives the measurements; and its configuration keys. See [Entity replication](#entity-replication); the guide [Replicate a component](https://github.com/NobaraEngine/docs/blob/main/guides/replicate-a-component.md) shows it. |
| `MarkedComponent`, `ComponentReplication`, `ReplicationMode`, `ReplicationAudience`, `IWireForm<T, TSelf>` (nNetwork.Entities) | A marked component, how it travels and to whom, and the form on the wire of a component that cannot be marked `[NetSerializable]` itself. |
| `NetworkEntityId`, `ReplicatedEntity` (nNetwork.Entities) | The identifier of a replicated entity on the network, and the component that holds it on both sides. |
| `VisibilityFilter`, `VisibilityFilterHandle` (nNetwork.Entities) | A filter that hides replicated entities from clients, and the handle that removes it. |
| `EntityReplicationStatistics`, `EntityReceiveStatistics` (nNetwork.Entities) | What a server sent to a client, and what a client received. |
| `NetworkVoxelModule`, `NetworkVoxelSettings`, `INetworkChunks`, `ChunkStreamStatistics`, `ChunkReceiveStatistics` (nNetwork.Voxel) | The identifier of the extension that streams chunks, its configuration keys, what a server sent to each client, and what a client received; see [Chunk streaming](#chunk-streaming). |
| `INetworkChunks.SubscribeDisplayEvents`, `ChunkDisplayEvent`, `DisplayCell`, `DiffStreamStatistics`, `DiffReceiveStatistics` (nNetwork.Voxel) | The display events of the changes of a chunk on a client, and the measurements of the differences on both sides; see [Chunk differences](#chunk-differences). |
| `INetworkChunks.AddAttachment`, `ChunkAttachment<TContent>`, `IChunkAttachmentHandler<TContent>` (nNetwork.Voxel) | Modules send their own data with each chunk; see [Chunk attachments](#chunk-attachments). |
| `INetworkChunks.AddUpdates`, `ChunkUpdates`, `ChunkUpdateMessage`, `IChunkUpdateHandler`, `ChunkUpdateStatistics` (nNetwork.Voxel) | Modules send the changes of what they write in the chunks without a batch of blocks; see [Chunk updates](#chunk-updates). |
| `INetworkChunks.TryGetRequestStatistics`, `BlockRequestStatistics` (nNetwork.Voxel) | What became of the block requests of the clients, on both sides; see [Block requests](#block-requests). |
| `MemoryTransportModule`, `MemoryTransportSettings` (nNetwork.MemoryTransport) | The name of the memory transport, its conventional address, and its configuration keys; see [Transport in memory](#transport-in-memory). |
| `INetworkInputs`, `InputType<T>` | The inputs of the players: their declaration, what a client submits at each tick, and what a server gives for the tick that runs; see [Inputs](#inputs). The guide [Declare the inputs of a player](https://github.com/NobaraEngine/docs/blob/main/guides/declare-player-inputs.md) shows them. |
| `InputStatistics`, `ClientClockStatistics` | What a server measured about the inputs of a client, and what the clock of a client measured; see [Clock of a client](#clock-of-a-client). |
| `INetworkEntities.LinkInputs`, `InputLink`, `IInputRules<T>` (nNetwork.Entities) | Carries the inputs in a component of the entity each player controls, with the rules a prediction replays; see [Inputs](#inputs). |
| `INetworkEntities.HasInputRules`, `TryGetOwned`, `SetPredicted`, `ReplayInput` (nNetwork.Entities) | Tells whether the inputs are linked with rules, finds the entity the local player owns, keeps the replication from writing its transform, and applies the rules again to the input of a past tick, for the prediction of nPhysics; see [Prediction](#prediction). |
| `MessageType<T>`, `MessageDirection`, `MessageRate` | A declared message type, which side sends it, and the rate a server accepts. |
| `ByteMessageType`, `ByteMessageHandler` | A declared byte message type, whose payload is an opaque block of bytes of a bounded length, and its handler; see [Typed messages](#typed-messages). |
| `MessageHandler<T>`, `ConnectionHandler`, `NetworkSubscription` | The handlers of messages and of connections, and the handle that removes them. |
| `INetworkObjects`, `ReplicatedObjectType<TState, TChange>`, `ReplicatedObjectId` | Replicated objects: their types, declared on both sides, and the identifier a server gives each object; see [Replicated objects](#replicated-objects). The guide [Replicate an object outside the ECS](https://github.com/NobaraEngine/docs/blob/main/guides/replicate-an-object-outside-the-ecs.md) shows them. |
| `ReplicatedObject<TState, TChange>`, `InitialStateWriter<TState, TChange>`, `InitialChanges<TChange>`, `ObjectSubscription` | An object on a server, the writer of its initial state, and the handle of a subscribed connection. |
| `IReplicatedObjectReceiver<TState, TChange>` | What a client hears of the objects of a type: their state, their changes, their end, the settlements of its intents, and the end of each frame of the server. |
| `ReplicatedByteObjectType`, `ReplicatedByteObject`, `ByteObjectIntentType`, `IReplicatedByteObjectReceiver`, `InitialByteStateWriter`, `ByteIntentHandler`, `IntentOutcome` | The byte form of the replicated objects and of their intents, for content whose size varies. |
| `ObjectIntentType<T>`, `IntentHandler<T>` | A type of intent of clients on a type of object, and the handler that validates it on a server. |
| `[NetSerializable]` | Marks a partial struct that the generator serializes. The guide [Make a type serializable](https://github.com/NobaraEngine/docs/blob/main/guides/make-a-type-serializable.md) shows it. |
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

### Opening to the network

A server is open to the network once it listens on a transport that reaches
other processes, such as UDP: `INetwork.NetworkAddress` is then the address
where it first listened that way. A transport that only joins the contexts
of one process, such as the memory transport, declares it with
`NetworkTransport.IsInProcess`; listening on it alone keeps the server
closed.

From then on, the game time of the server cannot pause: when nGame is
present, nNetwork holds a pause block (`IGameTime.BlockPause`) until its
transports stop, and a pause under way is lifted. Players other than the
host cannot all be stopped. A dedicated server that listens with UDP never
pauses either. Closed to the network, an integrated server pauses when its
host asks; see [Game time](#game-time).

The host of a solo game opens it to other players from its own context,
since the server runs in another one:

```csharp
// In the client, connected to its integrated server with the memory transport:
NetworkOpening opening = network.OpenToNetwork();

// In a later frame:
if (opening.State == NetworkOpeningState.Opened)
{
    // Show opening.Address to the player.
}
```

- The request is a record of the protocol, `network.open`, sent on the
  connection to the server; the server answers with `network.opened`. The
  server listens with UDP as `Listen()` does, on `network.address` and
  `network.port` of the server, without reloading its world.
- Only the host may ask: the server rejects the request from a connection
  whose transport is not in process, as a malformed request, and counts it.
- When the server cannot listen, such as on a port taken by another
  program, the request fails with the reason. A second call while a request
  runs, or once it succeeded, returns the same request.

### Transport in memory

The extension nNetwork.MemoryTransport (`nobara.network.memorytransport`)
carries packets between the two contexts of one process: a client and the
integrated server it hosts. A solo game thus takes exactly the path of a
multiplayer game, handshake and messages included, and a replication bug
shows in solo already. A distribution that offers a solo game ships the
extension; a dedicated server can do without it. Being of both sides, the
extension is in every process of the distribution, as nNetwork is.

The transport is named `memory`. The server context listens on a name, and
the client context of the same process connects to that name; `local`
(`MemoryTransportModule.DefaultAddress`) is the convention. In the server
context of an integrated server, the extension listens on `local` as it
starts, unless a module listened with it already: the listening is up before
the client learns that the server started. Creating the integrated server is
the job of nContext (`IIntegratedServer`); a state of the client connects
once it runs:

```csharp
// In the client, once IIntegratedServer.State is Running:
network.Connect(MemoryTransportModule.DefaultAddress, MemoryTransportModule.TransportName);
```

The extension depends on nContext to know whether its server context is an
integrated server.

- The two contexts meet on the process bridge of the core, which the
  extension holds through its reservation of `core.bridge` (see [the core
  module sheet](../Core/README.md#process-bridge)). There is one listener per
  process: a second one throws `InvalidOperationException`. Connecting to a
  name where nothing listens fails with `ConnectionFailed`, and the listener
  rejects a client beyond `network.maxConnections` with `Rejected`.
- Each connection has one queue each way, guarded by a short lock. A packet
  is copied into a buffer of the shared array pool, which the receiving
  context returns once its handlers have seen the packet. Sending and
  receiving allocate nothing once the queues have grown to the traffic.
- Packets arrive whole and in order, and none is lost: every channel gets
  its guarantee, unreliable ones included. Reliable packets are never split.
  An unreliable packet is at most 1 200 bytes, as over UDP.
- The transport is secure (`NetworkTransport.IsSecure`): the handshake skips
  the key exchange, the identity of the server, and the encryption, and runs
  every other step. `network.encryption` does not apply to it.
- The transport is in process (`NetworkTransport.IsInProcess`): a server that
  listens on it alone is not open to the network.
- Closing a connection reaches the other side after the packets sent
  before, as `ClosedByPeer`. When the server context is destroyed, nNetwork
  stops its transports, and the client sees `ClosedByPeer`; the bridge then
  keeps no reference to the connection or its queues.
- In development mode, `memorytransport.latency` holds each packet back and
  `memorytransport.loss` drops a share of the packets of unreliable channels,
  each way, to exercise prediction and interpolation in solo and in tests.
  A change applies to the packets sent from then on. Outside development
  mode, both keys are ignored, with a warning.

### Chunk streaming

The extension nNetwork.Voxel (`nobara.network.voxel`) sends the chunks of
the voxel world from a server to its clients. Client and server declare its
message types as they initialize:

| Name | Channel | Direction | Content |
| --- | --- | --- | --- |
| `networkvoxel.chunk` | `Chunks` | server to client | One fragment of a chunk record, in bytes |
| `networkvoxel.unload` | `Chunks` | server to client | A chunk the client forgets |
| `networkvoxel.area` | `Chunks` | server to client | The area of interest of the client: dimension, center, view and simulation |
| `networkvoxel.view` | `Messages` | client to server | The view the client asks for |
| `networkvoxel.diff` | `Chunks` | server to client | One fragment of the changes of a chunk, in bytes |
| `networkvoxel.attachment` | `Chunks` | server to client | An attachment of a chunk that changed without its blocks, in bytes |
| `networkvoxel.resend` | `Messages` | client to server | A chunk the client asks for again, whole |
| `networkvoxel.request` | `Messages` | client to server | A block request: to place, to break, or to use a block, in bytes |
| `networkvoxel.settle` | `Chunks` | server to client | The answer to a block request, after the changes it caused |

A chunk record holds the coordinate of the chunk, the lengths of its parts,
the serialized chunk followed by its [attachments](#chunk-attachments), compressed
together with LZ4, and, when the server joins them, the heights of the column of
the chunk, compressed too. A record longer than
60 KiB is cut into fragments that the client puts back together, in order, on
the reliable channel. A client refuses a record longer than 1 MiB, one whose
chunk would take more than 2 MiB once decompressed, or one whose header
disagrees with its length, and never throws for one.

On a server, the extension streams the chunks of the terrain of each area of
interest:

- As it initializes, it gives the areas the view and the simulation area of
  nVoxel on the server (`voxel.viewRadius`, `voxel.viewHeight`,
  `voxel.simulationRadius`, `voxel.simulationHeight`) as `DefaultView` and
  `DefaultSimulation`.
- For each area, it places two area tickets on the terrain of its dimension,
  around the position of the player: the simulation extent at `Active`, the
  view (with its cap, `EffectiveView`) at `Loaded`. They follow the area as
  it moves, are placed again when its extents change or it moves to another
  dimension, and are released when the client leaves. Clients in the same
  place share the chunks their tickets hold.
- A chunk in memory that leaves the view as the client moves, but that the
  margin (`network.areaMargin`) keeps in the area, is held by a ticket of its
  own, until the view takes it back or its cell leaves the area. A player who
  walks back and forth over the edge of a chunk makes the server unload and
  produce none of the chunks it has in memory. A player who has not moved
  costs no more than the view; one who stops keeps the chunks they left in
  the margin, at most those of the view grown by the margin. A view that
  shrinks holds nothing more: it shrinks to free chunks.
- It sends `networkvoxel.area` when the area is created, each time it is
  resized or moves to another dimension, and once every chunk of the
  simulation extent around the center was sent, with `SimulationSent` set.
- A cell that enters the area waits until its chunk is in memory on the
  server. A cell that leaves after its chunk was sent makes the client forget
  it with `networkvoxel.unload`; since a cell leaves only beyond the margin
  of the area, a player who walks back and forth over the edge of a cell
  receives nothing again.
- When a client sends `networkvoxel.view`, the server applies that view to
  its area, each dimension capped by its own default view. A message that
  does not decode, such as a radius above 64, is rejected as any other.

Each tick, at the stage `Late`, the tick system
`nobara.network.voxel.stream` gives each client tokens at
`networkvoxel.rate`, up to a quarter of a second of that rate and at least
64 KiB. A client with tokens left takes its waiting chunks in order: those of
the simulation extent first, then by distance, a step along Y counting
twice; the direction the player looks in plays no part, since the server
does not know it; at most 64 per tick, until their estimated size spends its tokens. A
chunk that is not loaded yet keeps its place; past 256 such chunks in a tick, the
farther ones wait for a later tick, so a server that loads slowly does not pass
over every waiting chunk of every client at each tick. The
chunks that no client was sent at their current version are serialized
(`ReplicatedOnly`, with their dense channels and block data) and compressed
in a job that reads `IVoxelWorlds.ChunkAccess`, once for every client: the
compressed chunks stay in a cache until they go 60 ticks without being sent,
or leave memory. A chunk whose channels were [written in
place](../nVoxel/README.md#channels-written-in-place) since is serialized again
for the next client that needs it, and is not sent again to those that hold it. The record of a chunk carries the heights of its column
when the client was never sent them, or when they changed since; the server
forgets what it sent of a column once the client holds none of its chunks.
The actual size of the records is taken from the tokens, which may go below
zero: the client then waits. Sending a chunk allocates nothing once the
traffic is steady.

A server shrinks the views of its clients when the chunks its tickets hold
approach the limit of nVoxel (`voxel.chunkLimit`), and widens them back when
the load falls. Every 30 ticks, in the next frame and before its simulation,
the extension compares the chunks in memory and those still to load
(`LoadedChunks` plus `PendingChunks`) with `ChunkLimit`. Counting the chunks
still to load lets a server that loads more slowly than its clients ask
shrink the views before the chunks reach memory, instead of loading and
unloading in turn below the limit:

- From 90% of the limit, the view radius of the most isolated areas loses
  one cell, through `LimitView`. An area is more isolated when fewer areas of
  its dimension have their center closer than twice its view radius,
  horizontally: the chunks that clients side by side share cost nothing
  more. An area is never taken below one cell beyond its simulation radius,
  nor below two cells.
- Up to 75% of the limit, the most reduced areas gain one cell back, and
  their cap is lifted once it meets the view they asked for.
- In between, nothing changes.

Each step touches one area in ten, at least one, and logs one line at the
level `Information` with the chunks in memory, the limit, and the areas it
changed. The view ticket of an area follows its cap, so the server unloads
the chunks beyond it; the cells that leave the area, beyond its margin, make
the client forget their chunks. The client receives its new area with
`networkvoxel.area`, and `TryGetStatistics` gives the cap. Looking at the
load allocates nothing; a step allocates its line of log and its tickets.

On a client, the extension loads the chunks it receives into the terrain of
the dimension of its area:

- As it initializes, it adds a content provider to nVoxel, above every other
  provider. While the client is neither connected nor connecting, the
  provider declines, and the terrain loads as it would without the network.
  From the moment the client starts connecting, the server is the only
  source of its terrains: the provider produces the chunks of the terrain of
  the dimension of the area whose record arrived, and keeps for later every
  other chunk of a terrain, in any dimension, so a local generator of the
  distribution never produces one. It declines only the grids that are not a
  terrain: a grid of the client loads by itself, and a replicated grid keeps
  its chunks in memory and receives them as described in
  [Replicated grids](#replicated-grids). When the connection closes, the
  chunks kept for later are asked again of the other providers.
- When its connection enters the world, it sends `networkvoxel.view` with
  the view area of nVoxel on the client.
- A record that arrives holds its chunk with a ticket at `Loaded`, so the
  blocks of a client never tick, or asks nVoxel to produce the chunk again
  when it is in memory. The provider decompresses and reads the record in the
  job of nVoxel: the states are translated by the session table
  `blocks.states` of the connection, and the heights of the column, when the
  record carries them, are given to the height map, so the height of a column
  stays known above the chunks the client holds. A record that does not read
  leaves its chunk empty; it is counted, logged as a warning, and the client
  stays connected.
- `networkvoxel.unload` releases the ticket of the chunk. A move of the area
  to another dimension releases every chunk.
- A world session that starts while the client connects waits for the
  loading task `network.chunks`: it ends once the server said that it sent
  the simulation extent, and every chunk of that extent that arrived is
  loaded, and meshed when nVoxel.Renderer is present. The rest of the view
  keeps arriving in game. When the client has no terrain in the dimension of
  the area, the task ends as soon as the server sent the simulation extent:
  the loading does not wait for chunks the client drops.

Receiving a chunk allocates nothing once the traffic is steady, apart from
the ticket of a chunk the client did not hold.

`INetworkChunks` gives the measurements of a client on a server
(`TryGetStatistics`): the chunks and the bytes sent, the bytes before
compression, the chunks waiting, the simulated time until the simulation
extent was sent, and the cap of the view. On a client,
`TryGetReceiveStatistics` gives the chunks and the bytes received, the
records refused, and the time until the simulation extent was loaded.

### Chunk attachments

A module sends its own data with each chunk of the terrains, such as a map of the
chunk that nVoxel does not know. It adds an attachment while it initializes, on both
sides, with `INetworkChunks.AddAttachment`; the sides agree on the attachments through
the session index table `networkvoxel.attachments`, whose entries are the
identifier of the module, a slash, and the name of the attachment, so a server
refuses a client that lacks one. The module gives an `IChunkAttachmentHandler`:

- On the server, the module gives the content of a chunk with
  `ChunkAttachment.Set`, on the loop thread, as the chunk loads and each time its
  data changes. The content never changes once given: `Write` turns it into
  bytes, at most 32 KiB, in the jobs that serialize the chunks. nNetwork.Voxel
  forgets it when the chunk leaves memory.
- A chunk record carries the attachments of its chunk, and so does a difference that
  sends the whole chunk. The compressed chunk in the cache is made again after
  `Set`, so a client that comes later never receives an old attachment.
- When the client holds the chunk already, `networkvoxel.attachment` brings it the
  attachment alone, at the end of the tick and after the differences: the coordinate
  of the chunk and the index of the attachment, four variable-length integers, a byte
  that tells whether there is a content, then the bytes of the content. Several
  calls to `Set` in a tick send the last content once.
- On the client, `Read` turns the bytes into a content, in the job that reads the
  chunk, and `Load` takes it on the loop thread just before nVoxel announces the
  chunk. An attachment that comes alone, before its chunk is in memory, waits for it.
  `Load` receives `null` for a chunk without content.

In a record, each attachment is its index in the session table and its length, two
little-endian 16-bit integers, then its bytes. A client refuses a record whose
attachments are cut short or have an unknown index. When only the content of an
attachment does not read, the chunk loads without it, and the attachment is counted
(`ChunkReceiveStatistics.AttachmentsRejected`) and logged. A handler that throws on
the server, or writes too much, is a fault of its module, and the chunk goes
without the attachment. Only the terrains have attachments: the chunks of a [replicated
grid](#replicated-grids) do not.

### Chunk updates

A module that writes a channel of the chunks [in
place](../nVoxel/README.md#channels-written-in-place) changes no block, so no
difference tells it to the clients. It sends updates of its own instead: while it
initializes, on both sides, it calls `INetworkChunks.AddUpdates` with the name of a
message type and an `IChunkUpdateHandler`.

- On the server, `Send` runs at the end of each tick, after the records and the
  differences, and before the answers to the block requests. The module chooses what to
  send and when, asks which clients hold a chunk with `ChunkUpdates.GetHolders`, makes a
  message once with `TryEncode`, and gives it to each of them with `Send`. The bytes count
  in the rate of the chunks of the client.
- On the client, `Apply` runs in a tick, in the system `nobara.network.voxel.updates`,
  after `nobara.voxel.batches`. An update waits until its chunk is in memory and the
  differences that came before it are applied. A new record of the chunk drops the
  updates that wait, since it holds what they tell.
- `Land` tells the client side of the module that a chunk took a whole record.

An update carries values, not variations: a client may receive one whose values its
record holds already. A message has the coordinate of the chunk, three
variable-length integers, the length of the content before compression, or 0 when it is
not compressed, then the content. It goes on the channel `Chunks`, in one piece: a content
has 80 KiB at most, and `TryEncode` answers `false` for one that stays too long once
compressed. Above `networkvoxel.diffCompressionThreshold`, it is compressed with LZ4 when
that is shorter.

When `Apply` answers `false`, because the bytes do not read, the client counts the update,
logs it, and asks for the whole chunk again.
`INetworkChunks.TryGetUpdateStatistics` gives the messages and the bytes of each kind of
update on both sides. Only the terrains have updates.

### Chunk differences

Once a chunk was sent to a client, every change of its blocks reaches that
client as one record `networkvoxel.diff` per chunk and per tick, whatever the
number of batches that changed it. The extension listens to the notifications
of `IVoxelBatches`, marks the cells that changed, and at the end of the tick
reads the final state of each: a block placed, broken and placed again in a
tick is sent once, as it ended.

A record carries the version of the chunk before and after the tick, and
takes the more compact of two encodings:

- a list of cells, each with its state, and, when the cell holds replicated
  block data or a replicated dense channel, their values, under a table of
  names the record carries, with the names behind the indices that a channel
  holds, such as those of fluids;
- the whole chunk, in the format of a chunk record, when the list would not be
  shorter, for example after an explosion.

Block data and channels that their type does not replicate are never sent,
as in a chunk record. A payload longer than `networkvoxel.diffCompressionThreshold`
bytes (256 by default, 0 compresses every payload) is compressed with LZ4 when
that makes it shorter. The record of a tick is built once and sent to every
client that holds the chunk; a client that was not sent the chunk yet receives
nothing, since the chunk it will be sent already holds the change. The chunks
of the replicated grids follow the same records, with the grid named in their
header.

A record also carries the display events of the tick: for each batch that
changed the chunk, its cause, its actor, the number of cells it changed, and
the first 32 of them with their state before and after. A client reads them
with `INetworkChunks.SubscribeDisplayEvents`, and a game plays its effects
from them (particles, sounds, an animation of break). The callback runs on the
loop thread, before the blocks of the record are applied, and its
`ChunkDisplayEvent` is the handler's own: it may keep it. A record may
carry several events. The entity of an actor is the identifier it has on the server.
When that entity is the entity of a player (`IPlayerEntities.Bind`) and the
server replicates it, the event also carries its network identifier,
`ActorNetworkId`, and the client sets `IsLocalActor` when it owns that
entity: the change was caused by the local player, and the client predicted it
when it came from one of its block requests. A game checks `IsLocalActor` so
as not to play twice an effect, such as a sound, that it played at the
prediction.

The client applies a record on the loop thread, once the chunk it belongs to
holds the last record it received. When the version before the record is not
the version of the chunk, or the record does not read, the client keeps the
chunk as it is, logs a warning, and sends `networkvoxel.resend`: the server
sends the chunk again, whole, and the changes continue from that record. A
client asks only once for a chunk until a new record of it arrives.

`INetworkChunks.TryGetStatistics` splits what a server sent in differences by
encoding (`ListDiffs`, `FullDiffs`), counts those that were compressed, and
gives the bytes sent and the bytes before compression; `TryGetReceiveStatistics`
counts the differences received, applied, rejected, the version mismatches,
and the chunks asked for again. Building and sending the differences
allocates nothing once the traffic is steady.

### Replicated grids

On a server, every grid of nVoxel other than a terrain is a replicated
entity, from the tick after its creation to its destruction: nNetwork.Voxel
replicates it through its factory `nobara.network.voxel.grid`, whose data are
the bounds of the grid. A client that sees it creates an empty grid with the
same bounds, kept in memory (`GridResidency.Kept`), whose transform follows
the server as the transform of any replicated entity, interpolated with the
same delay; it destroys that grid with its entity, and every such grid when
its world session ends, connected or not. A grid that a module
replicated by itself before keeps its replication, and its blocks are not
sent.

The transform of a grid travels in the precise form: its position to
1/1024 of a block at any distance from the origin, and its rotation on three
components of 16 bits, within 5e-5 radian, so that the far blocks of a large
grid stay where the server has them. A grid is placed in the areas by its
box: the world box of its bounds, or of the chunks it holds when it has no
bounds, set again when its transform or its chunks change. A grid that does
not move and does not change sends nothing.

Once a client holds the entity of a grid, the server sends it each chunk of
the grid, as a fresh list of its cells that are not air, on the channel
`Chunks` and within the rate of the client, after the chunks of its terrain.
Then the changes of a chunk the client holds reach it as differences, as for
the terrain, never as a whole chunk record; a chunk the grid gains later is
sent fresh. The client writes the cells in technical batches with the cause
`network.diff`, the cells a fresh list does not name becoming air. A
difference that does not continue from the version the client has, or does
not read, makes the client ask for the chunk again with
`networkvoxel.resend`, which names the grid; the server sends it fresh. A
client that no longer holds the grid is sent nothing more of it, and drops
what still arrives. The display events of a grid carry it in
`ChunkDisplayEvent.Grid`.

### Block requests

While a client is connected, nNetwork.Voxel routes the block actions of nVoxel
on its terrain and on the grids its server replicates to the server: `Place`,
`Break`, `Interact`, and the use of a block item, which places through them.
The client shows a placement or a breaking at once, as a provisional change
(see [Provisional changes](../nVoxel/README.md#provisional-changes)), and sends
`networkvoxel.request` with the number of the request, its kind, the grid
(none for the terrain), and its cells, with the state of each block to place
in the indices of the server. A use is sent without a number: it shows
nothing ahead.

The server reads the request and checks it before any hook:

- the request reads, and its number fits its kind; at most 256 cells;
- the client sends no more than `networkvoxel.requestRate` requests each
  second (20 by default), in bursts of twice as many;
- the player has an entity in the world, in the dimension of the grid;
- the client holds the grid, and the chunk of each cell of the terrain;
- the center of each cell is within `networkvoxel.reach` blocks (8 by
  default) of the position of the entity;
- each state is a block of the registry, not air;
- no other request changes one of its cells in the same tick: of two players
  who place on one cell at once, the first is accepted, the second refused.

It then calls the same action of `IVoxelBatches`, in the name of the entity of
the player (`BlockActor.OfEntity`, its index in the low 32 bits and its
generation in the high ones) with the cause `hand`: the hooks `Placing` and
`Breaking` of the server decide as for any action, and a protection cancels
the batch. An action that throws, for a cell already taken for example, is a
refusal. A use runs `Interact` on the server, and is not answered.

Once the batch of a request applied, or at once when it is refused, the
server sends `networkvoxel.settle` to the client that made it alone: the
number of the request, and whether the server applied it, if only in part. It
goes on the channel `Chunks`, at the end of the tick, after the differences
of that tick: the client applies the changes the server made first, then
settles the request, and a cell the server confirmed shows the same state all
along. A refused cell turns back to the state the server sent last, block data
included.

A client waits for 64 requests at most: past that, an action on a routed grid
throws `InvalidOperationException`, and a use of an item passes. A request
not answered within 5 seconds is settled all the same, and shows the blocks
of the server; a disconnection settles every request. `TryGetRequestStatistics`
gives, on a client, the requests sent, accepted, refused and expired on its
last connection; on a server, those received, accepted, refused, and rejected
unread (malformed or above the rate). A malformed request is logged as a
warning and refused. On a server, the reasons of the refusals are logged at
the level `Debug`.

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
until the transport of the server answers, then `Handshaking` on both sides
while the [handshake](#handshake) runs, then `Connected` once the player
entered the world, then `Disconnected` for good, with a `DisconnectReason`:
`Closed` by this side, `ClosedByPeer`, `Timeout` after `network.timeout` with
nothing received, `ConnectionFailed`, `Rejected` by the transport of a full
server, `TooManyRejectedMessages`, `TransportError`, `Refused` by the
handshake, or `Replaced` when the same player connected again. The handlers
of `SubscribeConnections` run when a connection becomes `Connected` and when
a connected one closes, on the loop thread; `Disconnect` and `Stop` call them
before they return. A connection refused during the handshake never opened
for them.

A client has one connection at a time. Once it is `Disconnected`, for any
reason, a failed attempt included, the client may `Connect` again, to the
same server or to another, on the same transport or another one.

Messages of modules flow only between `Connected` sides: `Send` returns
`false` before, and a server rejects a message of a module that arrives
before the end of the handshake.

`GetMaxMessageSize(channel)` gives the largest payload a connection carries
in one message of a channel: on an unreliable channel, what fits in one packet
of the path once the header of the message and the cipher are counted, so
that a module can fill a packet without it being dropped; on a reliable
channel, the bound of the channel. On an unreliable channel, it is 0 once the
connection is closed.

### Handshake

Each connection follows these steps; each must end within
`network.handshakeTimeout`, counted again at each step:

1. The transport connects.
2. Keys are exchanged, the server proves its identity, and encryption starts
   (skipped without encryption).
3. The client sends its name, its credentials, and the list of its modules;
   the server authenticates the player.
4. The server compares the modules and the resources of both sides.
5. The server sends its session index tables, and the client accepts them.
6. Once the world session of the server is active, the server sends where
   the player enters the world and the identity of its world, and both sides
   are `Connected`.

Any step may refuse the connection. The side that refuses sends the reason,
then closes after a second, so that the other side reads it; both end with
`DisconnectReason.Refused`, and `NetworkConnection.Refusal` holds a
`ConnectionRefusal`: a `RefusalReason`, what it concerns (`Subject`: a
module, a resource, a table, or a step), a text, and whether the other side
refused (`ByPeer`).

| `RefusalReason` | When |
| --- | --- |
| `ProtocolMismatch` | The two sides speak different versions of the handshake. |
| `EncryptionMismatch` | One side encrypts and the other does not. |
| `ServerIdentityRejected` | The server could not prove its identity, or the client does not trust it. |
| `AuthenticationFailed` | The authentication module refused the player, with its own text; in offline mode, the name is not valid. |
| `ModuleMissing` | A module that runs on both sides is on one side only. |
| `ModuleVersionMismatch` | A module has different versions on the two sides. |
| `ContentMismatch` | The resources of a module differ; the subject names the resource when known. |
| `TableMismatch` | A session index table differs between the two sides. |
| `Timeout` | A step took longer than `network.handshakeTimeout`. |
| `Malformed` | A record of the handshake could not be read, or came at the wrong step. |
| `HookFailed` | A module that takes part in the handshake threw, gave an invalid answer, or is disabled. |

When a player connects again while a previous connection with the same
UUID is open, the previous connection closes with `Replaced`: a player
back from a network cut does not wait for the old connection to time out.

The handshake allocates; the exchange of messages that follows does not.

### Encryption

Connections are encrypted by default. The two sides exchange ephemeral
P-256 keys (ECDH), derive one AES-256 key per direction (HKDF-SHA256), and
encrypt every packet with AES-GCM, which also authenticates it. A packet
carries a counter per channel: a packet received twice, or too late for a
window of 1,024 packets, is dropped and counted as replayed; a packet that
does not decrypt is dropped, counted as forged, and counts as a rejection
toward `network.rejectionLimit`. A packet moved to another channel does not
decrypt. Encryption adds 24 bytes to each packet, taken from the room of
unreliable channels. Encrypting and decrypting allocate nothing.

The distribution may disable encryption with `network.encryption`, for
development or a local network; the player cannot, and both sides must
agree. A transport whose packets nobody else can read, such as one between
two contexts of a process, declares it with `NetworkTransport.IsSecure`, and
skips the key exchange, the identity of the server, and encryption.

### Identity of the server

A server has a persistent ECDSA P-256 key, created at its first start in
`network-identity.pem` of its configuration folder (PKCS#8 PEM, readable by
OpenSSL, readable by its owner only on Unix), or in the file that
`network.identityKey` names, relative to the configuration folder. It signs the key exchange, so a client knows
that the server holds the key; `NetworkConnection.ServerIdentity` gives the
public key and its SHA-256 fingerprint.

Whether the client trusts that key is the choice of the game: a module sets
an `IServerIdentityVerifier` (trust on first use, a key signed by an account
service, a list of known servers).

> **Warning.** Without such a module, the connection is encrypted, but
> nothing proves that the server is the one the player meant to join: an
> attacker in the middle could read the credentials the client sends.
> nNetwork logs a warning once per context.

### Authentication

A player is known by a `PlayerIdentity`: a UUID, the same at each
connection and the key of the data kept for the player, and a name of 1 to
64 characters, shown to other players. Two identities are equal when their
UUIDs are.

A game module authenticates players with an `IPlayerAuthenticator` on the
server and an `ICredentialsProvider` on the client. The client always sends
its name (`network.playerName`) and, beside it, the credentials of the
provider: at most 4,096 bytes, none without a provider. The authenticator
receives both and answers with a `PlayerIdentity` or a refusal; the UUID and
the name it gives win over the name the client declared. An
`IWorldEntryProvider` chooses where each player enters the world. Each hook
takes one module, runs on the loop thread, and may complete later (`ValueTask`): an `await` resumes on the loop thread, and
the token is canceled when the connection closes or the step times out.

Without an authentication module, the server is in **offline mode**: the
identity is the name the client declares, and a UUID derived from it, a
version 3 UUID (the MD5 of `nobara:offline:` followed by the name in UTF-8).
The same name always gives the same UUID, and two names that differ only by
case give two UUIDs. The name has 1 to 64 characters, no control character,
and no space at its start or end; any other name is refused with
`AuthenticationFailed`.

> **Warning.** In offline mode, anyone may take any name, and with it the
> UUID and the data of the player who had it. The server logs a warning at
> each connection. Offline mode is for development, tests, and local
> networks.

Without an entry provider, players enter dimension 0 at the origin.

### Entry steps

A module that keeps data of players, such as a save, reads them in an entry
step, before the player enters the world (`INetworkPlayers.AddEntryStep`).
Several modules may add one: the steps run one after another, once the world
of the server is open. A step answers with one of these:

- `PlayerEntryPreparation.Ready`: the player may enter; the module does not
  know where.
- `PlayerEntryPreparation.At(entry)`: the player enters there, such as where
  they left. The first step that knows decides, and the `IWorldEntryProvider`
  is not asked: it places the players that no step knows.
- `PlayerEntryPreparation.Refuse(message)`: the player may not enter. The
  client receives the message, with the reason `HookFailed`.

```csharp
internal sealed class ProfileStep(ProfileStore store) : IPlayerEntryStep
{
    public async ValueTask<PlayerEntryPreparation> PrepareAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation)
    {
        Profile? profile = await store.LoadAsync(player.Uuid, cancellation);
        return profile is null ? PlayerEntryPreparation.Ready : PlayerEntryPreparation.At(profile.Place);
    }
}
```

A step may run for a player who never enters, when the connection closes
first, and for one who is in the world already, through a connection that
the new one replaces.

### Identity of the world

A server may name the world it hosts with a UUID: a module that keeps
worlds, such as a save module, calls `INetworkPlayers.SetWorldId` on the
server, at most one module at a time, and disposes the registration to
remove it. The server sends it to each player as it enters the world, with
where the player enters, and `NetworkConnection.WorldId` holds it on both
sides once the connection is `Connected`; `INetworkPlayers.WorldId` gives
the current value on the server. A client uses it to tell worlds apart, for
example to keep a cache of its own for each world, even when two worlds
share an address. Without such a module, the identity is `Guid.Empty`. The
value is read as each player enters: a player already in the world keeps the
one it received.

### Compatibility

The client sends, for each module of its context, its identifier, its
version, its sides, and a fingerprint of the resources it defines: the
SHA-256 of the identifiers and content hashes of those resources, overrides
included. The server refuses a module that runs on both sides but is present
on one side only, or whose versions differ: client and server must run the
same build of each module, since the serialization has no version. Modules
of one side only are left out.

When the fingerprints of a module differ, the server asks the client for the
list of its resources, and names the first resource that differs, or that is
on one side only. This costs nothing when everything matches.

### Session index tables

Identifiers such as `block:example.dirt` do not travel as strings. A module
registers a session index table on both sides, during its initialization,
with `SessionTables.Register`: a name prefixed with its short name, and a
function that gives its identifiers in the order of the indices of the
context, read at each handshake. The server sends its tables, in records of
at most 60 KiB, each identifier written as the prefix it shares with the
previous one and the rest. The client matches them against its own and keeps
a `SessionTable` per connection: `ToLocal` turns an index of the server into
the index of the same entry in the client, and `ToServer` the reverse, both
without allocating. A table of one side only, or an entry of the server that
the client does not have, refuses the connection. Indices are never saved.

A table has at most 1,048,576 entries, each at most 256 bytes long. The engine
registers `blocks.states` (nBlocks), `items.types` (nItems), and`n`audio.sounds` (nAudio) when nNetwork is present.

### World sessions

On a client, the state that connects also starts the world session. When the
session starts while a connection runs its handshake, nNetwork adds two
loading tasks, `network.connection` (done once `Connected`) and
`network.tables` (done once the tables arrived), which fail with the reason
of a refusal or a closing; the session then fails, and the state reads the
reason on the connection. A session that starts without a connection loads
without the network. When the connection is lost during a session, nNetwork
ends the session.

On a server, players enter the world only while the world session is
active: a client whose handshake is done waits for it, within the timeout of
the step. When the session ends, every connection closes with `Closed`.

At the end of a session, a server disposes the [replicated
objects](#replicated-objects) still alive and numbers the objects of the
next session from 1; a client releases the objects it holds and forgets its
intents. In development mode, the counters `replicated objects`, `object
subscriptions`, and `pending intents` are checked to be zero.

### Players and their entities

The extension nNetwork.Entities (`nobara.network.entities`) links the players
of a server to entities of nEntity. A game that gives each player an entity
links it with `IPlayerEntities.Bind`; a game without player entities, such
as a city builder, leaves the extension out or does not link anything.

When a linked player leaves, the extension emits `PlayerEntityReleasing`
(identity, dimension, entity, reason) on the event bus. A handler that sets
`KeepEntity` keeps the entity in the world, linked to no connection, such as a
sleeping player who stays vulnerable; otherwise the entity is removed from
its world, with the reason `Unloaded`, since the player may come back. Without
the event bus, the entity is removed. When the player connects again, they
take the kept entity back: `TryGetEntity` gives it from their entry into the
world, before the handlers of connections of the modules that depend on the
extension run. A connection replaced by a new one of the same player hands its
entity over without the event. Kept entities are forgotten when the world
session of the server ends. `GetLinks` lists the entities that belong to
players, linked and kept, for a module that treats them apart from the others,
such as a save. `SubscribeRemoving` calls a handler just before the entity of
a player who left is removed, while it can still be read; it needs no event
bus.

While a player is linked, the area of interest of their connection follows
their entity: each tick, on the server, the tick system
`nobara.network.entities.areas` (stage `Late`, after the transforms of nEntity)
reads the `WorldTransform` of the entity in the entity world of its dimension
and calls `MoveTo` with that dimension and position. A new link, or a link to
another dimension, moves the area at the next tick. When the entity is gone,
has no `WorldTransform`, or its world is gone, the area stays where it is. A
player without a linked entity keeps the area where the game puts it with
`Move` or `MoveTo`, such as at their entry into the world before their entity
exists. Following the entities allocates nothing once the players are linked.

The extension also registers the session index table of the entity
definitions, `networkEntities.definitions`, on both sides, and replicates
entities (see [Entity replication](#entity-replication)).

### Entity replication

nNetwork.Entities also replicates entities of nEntity: a server sends the
entities it chooses to the clients that see them, and each client keeps a copy
of them in the entity world of their dimension. `INetworkEntities` gives it on
both sides. The guide [Replicate a component](https://github.com/NobaraEngine/docs/blob/main/guides/replicate-a-component.md)
shows it.

**What travels.** Modules mark the components that travel with
`INetworkEntities.Mark`, on both sides, while they initialize, before any
entity world exists. A marked component is a struct marked
`[NetSerializable]`, whose fields carry their own encoding and quantization
(see [Serializable structs](#serializable-structs)); a component that cannot
be marked itself travels through another struct that implements
`IWireForm<T, TSelf>`, with `Mark<T, TWire>`. `ComponentReplication` chooses,
for each marked component:

- the mode: `Delta` (by default) writes the fields that changed since the
  state the client acknowledged; `Full` writes every field whenever one
  changes;
- the audience: `Everyone` (by default) who sees the entity, or `Owner`, its
  owner only.

A component that is not marked never travels: a client gets it from the
definition it creates the entity from, or adds it itself. The extension marks
`nobara.entity.transform` itself, through a form with the position to 1/1024
of a block, chunk included, the rotation compressed on three components of 12
bits, and the scale. For large structures that turn, where 12 bits would move
a point far from the origin of the entity by centimeters, a module calls
`MarkPreciseTransform` with a component, on both sides while it initializes:
the entities whose archetype holds that component send their transform in a
precise form, the rotation on three components of 16 bits, an error under
5·10⁻⁵ rad, which keeps a point 128 blocks away within a centimeter. The
precise form counts as one more marked component. Marking a
component turns on the tracking of its changes in nEntity: the server finds
what to send from the change versions. A context marks at most 64 components.
The two sides agree on the marked components through the session index table
`networkEntities.components`.

**Which entities.** A server replicates an entity with
`Replicate(dimension, entity, definition, owner)`: the entity has a
`WorldTransform`, and the client creates it from `definition`, which the
session index table `networkEntities.definitions` names on the wire. The
owner is the connection that controls the entity, which alone receives its
components for the owner; without one, the player linked to the entity by
`IPlayerEntities.Bind`, if any. `SetOwner` changes it. The entity gets the
component `ReplicatedEntity` on both sides: its `NetworkEntityId` and, on a
client, whether the client owns it. Replication stops when the entity is
destroyed, which the server notices at the next tick, or with
`Unreplicate`, which leaves it on the server.

Some entities are made by their module rather than from a definition, such
as the grids of nVoxel, which come with their storage. Their module adds an
`IReplicatedEntityFactory` with `AddFactory`, by the same name on both sides
while it initializes, and the server replicates them with
`Replicate(dimension, entity, factory, data, owner)`: `data`, at most 256
bytes, is what the client needs to create the entity, such as the bounds of
a grid, and does not change for its life. The client calls the factory with
that data instead of creating the entity from a definition, then applies the
values of the marked components, the transform included even when the entity
was created without one. It destroys the entity through the same factory
when the server destroys it, when it stops seeing it, or when the
connection closes. A factory that refuses the data, throws, or that the
client did not add makes the client drop the snapshot, which the server then
sends again; the exception is charged to the module of the factory. The two
sides agree on the factories through the session index table
`networkEntities.factories`.

A `NetworkEntityId` is an index and a generation. An index is used again only
once every client that held the entity acknowledged its destruction, with the
next generation. `TryGetNetworkId` gives the identifier of an entity on both
sides, and `TryGetEntity` the entity of an identifier on a client, with the
entity world that holds it if asked. On a server, `TryGetOwner` gives the
connection that owns an entity, and `IsHeldBy` whether a client holds it (see
below): data about an entity sent to its holders, such as a sound that
follows it, reaches no client that a filter hides it from. These lookups
declare their own read of the component `nobara.network.entities.replicated`:
a tick system may call them, directly or through a service such as the
emission of sounds, without declaring that component.

**Who sees what.** A client sees the replicated entities whose cell is in the
view of its area of interest (see [Areas of interest](#areas-of-interest)),
and that every visibility filter lets it see. A module adds a filter with
`AddVisibilityFilter`, which runs on the loop thread each tick for each entity
and each client whose area holds it, and declares the data it reads besides
the structure of the worlds, so that development mode checks it; disposing
the handle removes it. A filter that throws hides the entity and is charged
to its module. The owner of an entity sees it whenever its area is in the
dimension of the entity. An entity that a client stops seeing is destroyed on
the client; when it is seen again, it is created again.

A large entity, such as a grid, is placed by a box rather than by its
position: `SetBounds` gives it a box in the world, which its module keeps
where the entity is, and the entity is in an area whenever its box meets the
area; its distance to the area, which sets its priority, is that of the box.
`ClearBounds` takes the box away. A box of fewer cells than there are areas
is looked up in the index of the cells, each area found once; a larger one
asks each area of the dimension whether it holds the cell of the box closest
to its center, so the cost follows the smaller of the two.

A module that sends a client data about an entity, such as the blocks of a
grid, waits until the client holds the entity: `SubscribeHoldings` hears, on
a server, each `EntityHolding`. A client holds an entity once it
acknowledged its creation, and stops holding it once it acknowledged its
destruction, or as soon as the server creates it again before that, since
the client may have forgotten it; it then holds it again at the next
acknowledged creation. The handlers run on the loop thread, after the tick
system or the acknowledgment that found the change; an exception is charged
to the module of its handler. A client that leaves, and the end of the world
session, are heard through the connections and the sessions, not here.

**Snapshots.** Each tick, the tick system `nobara.network.entities.snapshots`
(stage `Late`, after the areas of the players and the transforms of nEntity)
reads the marked components that changed, then writes, in a job for each
client, the snapshots of that client: byte messages
`networkentities.snapshot` on the channel `Snapshots`, each one packet. A
snapshot holds the tick, the destructions, the creations, with the definition
and every value the client receives, and the updates, each a difference from
the last state of the entity the client acknowledged. The client acknowledges
each snapshot it read with `networkentities.ack` on the channel
`UnreliableMessages`: the newest sequence number and the 64 before it. The
server keeps, for each client, the last 64 snapshots it sent (about two
seconds at 30 ticks per second, when one snapshot per tick suffices); an
entity that changes after its acknowledged state left that history travels in
full, and one that does not change sends nothing, however old the state the
client holds. A creation and a destruction are sent again until a snapshot
that holds them is acknowledged. When nothing changes, a client still
receives one snapshot per tick, with no entity.

**Priority and budget.** Each tick, every entity that changed since the state
a client acknowledged gains priority for that client: its importance divided
by one plus its distance to the center of the area, in chunks; eight times
that for its owner, twice for a creation. The entities go in order of
priority while the budget of the client lasts, and an entity sent starts
again from zero, so that a far or less important entity waits longer but
never forever. `networkentities.budget` sets the budget of each client, 64
KiB per second by default; what is not spent carries over for up to two
ticks, or up to one full snapshot. `SetImportance` sets the importance of the
entities of a definition, 1 by default.

**On the client.** A client reads the snapshots in the phase `Input`. It
creates each entity from its definition, which gives it its components of the
client, adds `ReplicatedEntity`, and applies the values of the marked
components, adding those the entity lacks; a component the server stops
sending is removed. It destroys the entities the server destroys, and all of
them when the dimension of the snapshots changes, when the connection closes,
or when the world session ends. A snapshot that cannot be read to its end,
or whose dimension has no entity world on the client, is not acknowledged:
the server sends its content again. What was read before an error stays
applied.

The client shows the entities it does not own `InterpolationDelay` in the
past (`networkentities.interpolationDelay`, 100 ms by default): each tick,
the tick system `nobara.network.entities.interpolation` (stage `Intents`, so
before the physics) writes their `WorldTransform` between the two states that
surround that moment of the server. When the snapshots stop coming, an entity
that was in the newest one read, and so was moving, goes on at its last
velocity for at most 200 ms, then stops; an entity that the server no longer
sends has not changed, and stays where it is. `InterpolationTick` gives the
tick of the server, with its fraction, at which the last run placed them: the
estimate of the tick of the server less the delay, 0 on a server and before
the first snapshot. A prediction that runs ahead of the server measures from it
how far in the past these entities are shown.
The other marked components, and the transform of an entity the client owns,
are applied as they arrive, except the transform of an entity the client
predicts (see [Prediction](#prediction)).
With nPhysics, the body of a replicated entity on a client is kinematic and
follows that transform: nPhysics never simulates it (see
[Replicated entities](../nPhysics/README.md#replicated-entities)).

**Measurements.** `TryGetStatistics(connection)` gives, on a server, what it
sent to a client: snapshots and their bytes, states of entities sent and
deferred for lack of budget, entities seen, creations and destructions
acknowledged, and how far behind, in ticks, the client is on average.
`TryGetReceiveStatistics` gives, on a client, the snapshots read and rejected,
their bytes, the entities held, created, and destroyed, and the ticks in
which an entity was extrapolated.

Once the entities are created and the histories have grown to the traffic,
reading the changes, choosing, writing, and sending the snapshots, reading
them, and interpolating allocate nothing. A creation, the first entity of an
archetype, and a filter added allocate.

### Players and disconnection

`Players.Players` lists the players in the world: on a server, one per
connected client; on a client, the local player. `NetworkConnection.Player`
gives the player of a connection once it is `Connected`.

A connection closes when one side disconnects, or when nothing arrives for
`network.timeout`: the transport keeps an idle but live connection open with
its own packets, so only a lost peer times out. A player who leaves does not
take an entity away by themselves: nNetwork knows players, not entities; the
extension above links them.

### Areas of interest

On a server, each player in the world has an `InterestArea`: a dimension,
a position, and around the cell of that position (`Center`), two cylinders
of cells, a cell being the size of a chunk (`AreaCell`). The view (`View`)
holds the cells sent to the client; the simulation extent (`Simulation`)
holds those the server keeps running for them. A cylinder (`AreaExtent`) has
a horizontal radius and a vertical half-height, from 0 to 64 cells: a cell is
inside when its offsets along X and Z, squared, add up to at most the
squared radius, and its offset along Y is at most the half-height. nNetwork
knows no voxel: an extension that streams chunks, or replicates entities,
reads the areas and acts on its cells.

nNetwork creates the area when the client enters the world, at the dimension
and the position of its `WorldEntry`, with `Areas.DefaultView` (8 cells,
4 up and down) and `Areas.DefaultSimulation` (4 cells, 2 up and down). The
handlers of `AreaChange.Created` run first and may resize the area; then its
cells enter; then the handlers of connections of the modules hear that the
connection is `Connected`, so they find the area with `Areas.TryGet`. When
the connection closes, the area is removed before those handlers hear it: the
handlers of `AreaChange.Removed` run, without an event for each cell. A
client has no area.

A module moves the area with its player: `Move` in the same dimension,
`MoveTo` to another one, where every cell leaves before the cells of the new
dimension enter, since a client sees one dimension at a time. A move within
the same cell does nothing more, and allocates nothing. A cell enters when it
comes inside the view; it leaves only once outside the view grown by
`network.areaMargin` cells along the radius and the height, so a player who
walks back and forth over the edge of a cell does not unload and load the
same chunks. `SetView` and `SetSimulation` resize the area; `LimitView` caps
the view radius, to lighten a loaded server, until it is lifted
(`EffectiveView` is the view with the cap). The handlers of
`SubscribeCells` hear each cell that enters or leaves, during the call that
causes it, the cells that leave first; those of `SubscribeAreas` then hear
`Moved` or `Resized`. An exception of a handler is charged to its module,
and the other handlers still run. A handler of cells may not change an area:
the call throws `InvalidOperationException`.

`Areas.GetAreas` and `Areas.CountAreas` give the areas that hold a cell of a
dimension, from an index by cell: the cost follows the cells that enter and
leave, never the number of clients times the number of chunks.

```csharp
IInterestAreas areas = network.Areas;
areas.SubscribeCells(context, (area, cell, entered) =>
{
    if (entered)
    {
        // Send the chunk at the coordinates of the cell to area.Connection.
    }
});

// When the player moves, each frame:
if (areas.TryGet(connection, out InterestArea? area))
{
    area.Move(position);
}
```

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

**Byte messages.** A serializable struct has no string or collection, so it
cannot carry a payload whose size varies, such as a serialized chunk.
`DeclareBytes` declares a byte message type: an opaque block of bytes of at
most a declared size, from 1 byte to what its channel carries. It shares the
names, the hashes, and the checks of typed messages. `Send` and `SendToAll`
take a `ReadOnlySpan<byte>`, possibly empty, and copy it straight into the
queue of the connection, without allocating; a payload longer than the
declared size is refused with an `ArgumentException`. On receipt, the bytes
go through the same validation, their length against the declared size
included, and are handed to the `ByteMessageHandler`s undecoded, as a span
valid during the call only: a handler copies what it keeps.

A packet is a sequence of records: the identifier of the type on 4 bytes,
little endian, the length of the message as a variable-length integer, then
the message, starting on a byte boundary.

### Replicated objects

An object outside the ECS, such as an inventory, a quest, or a group, reaches
only the connections subscribed to it. A module declares a type of object on
both sides with two serializable structs, `Declare<TState, TChange>(name)`:
the state, sent once to each new subscriber, and a change. An object of any
size travels as a state followed by a list of changes, such as one per
filled slot of an inventory. Type names are unique among the types of
objects, prefixed with the short name of the module; a type is known on the
wire by the hash of its name, as message types are.

On a server, `Create(owner, type, writer)` gives an object a new identifier,
valid for the world session. `Subscribe(connection)` calls the writer at
once: it returns the state and adds the changes that rebuild the object, and
both are queued for the connection. The returned `ObjectSubscription` ends
the subscription when disposed. A connection may hold several on the same
object, such as the owner of an inventory who also opens it as a container:
it receives a single state, and stays subscribed until the last handle goes.
A subscription also ends when the connection closes, silently, and when the
object is disposed. The client hears every other end.

`Publish(change)` sends a change to every subscriber, after the changes
before it. The changes of a frame are kept per object and leave in the phase
`PostSimulation`, before the other messages of nNetwork are handed to the
transports: written once, then queued for each subscriber in one message,
or several when they exceed 64 KiB. A subscriber that joined during the frame
receives only the changes published after its state. An object without
subscribers writes nothing.

On a client, the receiver of the type, set with `Receive`, hears
`OnSubscribed` with the state, then `OnChanged` for each change, in order,
and `OnUnsubscribed` when the server ends the subscription, when the
connection closes, or when the session ends. Without a receiver, the client
holds the objects and drops what they carry. A message is checked whole
before any of it is handed out: an unknown type or object, a state for an
object already held, or a record that does not decode rejects it.

A client never changes an object. `SendIntent(type, object, intent)` sends
an intent, declared with `DeclareIntent<T>(objectType, name, rate)` as a
message type of its own, with its rate, on an object the client holds; it
returns the number of the request, or 0 when nothing was sent. On the
server, the handler of the intent type, set with `HandleIntents`, runs in the
phase `Input`, applies an accepted intent by publishing changes, and returns
whether it accepted it. An intent on an object the client is not subscribed
to, or no longer, or without a handler, is refused without calling a
handler. An intent that does not decode, targets an object of another type,
or exceeds the rate of its type is rejected like a message, and refused as
soon as its request number reads. The client hears `OnIntentSettled` with the
number and the answer, after the changes of the frame; it may come after
`OnUnsubscribed`. An intent whose number does not read, which a client of
nNetwork never sends, gets no answer, and the intents still waiting when the
connection closes are dropped.

The messages of one frame of the server may take several packets, which
arrive in different frames of the client. `OnFrameReceived` tells every
receiver that all of them were heard: states, changes, ends, and
settlements. A receiver that shows several objects together, or that
predicts its intents, keeps what it hears and applies it there: it never
shows an item that left one object and has not reached the other, nor the
result of an intent twice. The call also follows the release of the objects
when the connection closes or the session ends.

#### Byte objects

A serializable struct has a size known in advance. An object whose content
varies in size, such as a stack of items with its components, is declared
with `DeclareBytes(name, maxStateSize, maxChangeSize)`: its state and its
changes are opaque blocks of bytes, which the module writes and reads
itself. `DeclareByteIntent` does the same for an intent, on an object of
either form. Everything else is the same: names, subscriptions, order, rates,
and settlements.

nNetwork checks the length of each block and hands it over as a span, valid
during the call only. The handler of a byte intent decodes it, and returns
an `IntentOutcome`: `Accepted`, `Refused`, or `Malformed` when the bytes are
not an intent of the type. A malformed intent is refused, and counted as a
rejected message.

#### Messages of the objects

Every message of the objects travels on `Messages`, reliable and ordered:

| Message | Content |
| --- | --- |
| `network.object_state` | The object (variable-length integer), its type (hash of its name, 32 bits), the number of changes (variable-length integer), the state, then the changes. |
| `network.object_changes` | The object, the number of changes, then the changes. |
| `network.object_end` | The object. |
| `network.intent_settled` | The number of the request, and whether it was accepted. |
| `network.object_frame` | Nothing: it ends the messages above of one frame, for a connection that received at least one. |
| A type of intent | The object and the number of the request (variable-length integers), then the intent. |

The state, each change, and each intent start on a byte boundary, with zero
padding bits after them; those of a byte type are their length
(variable-length integer), then the bytes. A message holds at most 65,536 changes. The changes
of a state that do not fit in its message follow in change messages.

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

### Inputs

The controller of the player, a module of the game, declares the type of
the inputs with `INetwork.Inputs.Declare<T>(name)` while it initializes, on
both sides, with the same name. The type is a [serializable
struct](#serializable-structs) of the states the player wants at a tick: a
movement, a direction, buttons held. A context has one type of inputs. The
inputs need nGame, which runs the ticks: without it, `Inputs.IsAvailable` is
false and `Declare` throws.

During each tick, the client gives the input of that tick with `Submit`; a
second call in the same tick replaces the first. The client keeps the input
as the server reads it, quantized by its encoding, and `TryGetSubmitted(type,
tick, out input)` gives it back for one of the last 64 ticks. At the end of the frame,
nNetwork sends one packet on the channel `Inputs` with the newest input and
those of the ticks before it that the server has not acknowledged, up to
`network.inputRedundancy`: a lost packet costs nothing while a later one
brings its inputs in time.

The server keeps a queue for each client, `network.inputQueue` ticks long.
nNetwork inserts the stage `nobara.network.inputs` (`INetworkInputs.Stage`)
before `Intents`: at the start of each tick, the input of each client for
that tick becomes its current input, which `TryGet(type, connection, out
input)` gives to the logic. When it is missing, the last input received is
repeated: an input of held states keeps its meaning when repeated, which an
input of "pressed" events would not. An input for a tick the server ran
already is ignored; one beyond the queue is dropped. On a client, the stage
comes after `Intents`, once the controller wrote the input.

nNetwork.Entities carries the inputs in a component of the entity each
player controls, with `INetworkEntities.LinkInputs(module, type,
component)`: on a client, in the stage of the inputs, it submits the
component of the replicated entity the local player owns, then sets the
component to the input as the server reads it; on a server, before
`Intents`, it writes the input of each player into the component of the
entity linked to them by `IPlayerEntities.Bind`, and adds the component when
the entity lacks it. The controller writes the component, the rules of the
game read it, and neither knows the network. Rules that run after the stage
of the inputs, such as in `World`, read the same input on both sides.

### Prediction

The rules of the game given to `LinkInputs(module, type, component, rules,
ruleReads, ruleWrites)`, an `IInputRules<T>`, turn the input of a tick and
the input of the tick before into what the entity does, such as a movement
intent. The game still applies them itself each tick, on both sides; on a
client, `ReplayInput(world, entity, tick, time)` applies them again to the
input submitted for a past tick, written into the component first, with the
input of the tick before, or the same input when that one is gone. An
exception of the rules is charged to the module that linked them. In
development mode, a replay may touch only the structure of the entity
worlds, the linked component, and the data of `ruleReads` and `ruleWrites`.

nPhysics uses them to predict the movement of the local player (see
[Prediction of the player](../nPhysics/README.md#prediction-of-the-player)):
it predicts only when the inputs are linked with rules (`HasInputRules`).
`TryGetOwned(component, out world, out entity)` finds the replicated entity
the local player owns with a component, and `SetPredicted(world, entity,
true)` keeps the snapshots from writing its transform, which the client then
simulates. Only an owned entity can be predicted, and an entity is no longer
predicted once it is no longer owned.

A server checks each packet of inputs: a packet without inputs, with more
inputs than ticks, with more than 32, that does not decode, or with bytes
after its inputs is rejected as a malformed message, and counts toward
`network.rejectionLimit`. A client may send two packets per tick of the
server on average, 60 in a burst; beyond, they are rejected as too frequent.
The rate counts ticks of the server, so it follows its time scale and tick
rate.

### Clock of a client

The simulation of a client runs ahead of its server, by about half the round
trip and a margin, so that the input of tick T reaches the server before the
server runs T. The client numbers its ticks on the network with an offset
over the tick of its context: `Inputs.Tick` gives that number, while
`IGameTime.Tick` still counts the ticks the context ran. On a server, both are
the same.

Once per frame of the server in which a tick ran, each client in the world
receives the last tick of the server, the newest tick up to which the server
holds every input, and the margin: how many ticks before their tick its
latest inputs arrived. At the first of those, the client sets its numbers
from the tick of the server, the round trip, and the target, and starts
sending; `Inputs.IsSynchronized` turns true.

After that, the client smooths the margins and compares them with
`network.inputLead`. A small difference changes the cadence of its ticks in
proportion, by 2% per tick of difference and at most 5% either way, through
the game time it follows (see [Game time](#game-time)): a change of latency
fades in a few seconds, with no visible jump. A difference beyond 10 ticks
moves the numbers at once, by the newest margin: after a stall, one jump
brings the inputs back on time.

A client that sends no inputs gets no margin: its entity has not arrived, or
it has nothing to submit. Its numbers then only follow the tick of the
server: when they fall behind it, such as after a stall of the client, they
are set again as at the first feedback. Without that, the inputs it sends
later would all arrive late, and its prediction, which only replays states
older than its own tick, would never start. `Inputs.Clock` counts that among
the jumps.

The margin also gives the copies of a lost input the time to arrive: with a
margin of n ticks, n - 1 packets lost in a row cost nothing. A redundancy
larger than the margin only covers late acknowledgments. Under 20% loss and a
round trip of 100 ms, a margin of 4 and a redundancy of 5 leave fewer than
1% of the ticks without their input; with the default margin of 2, two
packets lost in a row miss a tick.

`Inputs.Clock` gives, on a client, the round trip, the smoothed margin and its
target, the cadence, and the jumps of the numbers. `Inputs.GetStatistics(connection)`
gives, on a server, the inputs received, repeated, late, and dropped of a
client, the inputs in its queue, and its newest tick.

### Bots

A bot is a lightweight client: a full connection to a server, driven by a
script of inputs, without a world. A client context hosts the bots:
`INetwork.Bots.Start(type, script, options)` starts bots that connect to the
address of the options, a few per frame (`StartsPerFrame`, 10 by default). A
bot goes through the whole handshake, encrypted when the distribution
encrypts, in offline mode under its name: `bot-0001`, `bot-0002`, and so on
by default, or the names of the options. The identity of a bot is therefore the same from one
run to the next. The server treats bots as players: nothing in the
server tells them apart.

The context gives its bots what its distribution has: the manifest of its
modules, the fingerprints of its resources, its session tables, and its input
type, so that the server admits them as it admits a client of the same
distribution. The context itself does not connect: its world stays empty, and
its modules never hear of a bot. No connection handler, no handler of
messages, and no list of `INetwork` includes a bot. The connections of the bots
are in a list of their own, and their messages reach no handler of the context.

Once the clock of a bot follows its server, at each tick the bot asks its
script (`IBotScript<TInput>.Next(bot, tick)`) for its input at its network
tick. It sends the input with the redundancy of a client, and adjusts its
numbers with the feedback of the server as a client does
(see [Clock of a client](#clock-of-a-client)). It does not change the cadence
of the context, which its bots share: a jump of the numbers corrects a
drift instead. What a bot receives is counted by channel, not applied.
An extension that a client must answer registers a handler with
`Bots.Handle(module, type, handler)`. nNetwork.Entities acknowledges the
snapshots of each bot this way, so that the server sends a bot the same
deltas as a player. The chunks travel on a reliable channel and need no
answer.

`BotWander<TInput>` is a script of the engine: each bot heads for a point,
the point of its index among the points given, or where it entered the world,
then wanders at random within a radius. The distribution turns a horizontal
direction into its input type. The guide [Write a bot script](https://github.com/NobaraEngine/docs/blob/main/guides/write-a-bot-script.md)
walks through it.

`NetworkBot.Statistics` gives, for each bot:

- the bytes received on the channels of snapshots, of chunks, of messages,
  and of inputs (the feedback of the server);
- the bytes sent;
- the round trip;
- the inputs sent;
- the corrections of its clock;
- the messages handled.

`Bots.Measure()` gives them for every bot with their totals, and writes them
as JSON (`BotMeasurements.WriteJson`) for the tools that check them.
`Stop(bot)` and `StopAll()` disconnect bots.

On a test machine, 200 bots and their server, in one process over the
loopback, connect in about 1.3 s. At steady state, they cost the process
about 0.03 to 0.06 ms of CPU per bot and per frame, server included, and about
125 to 375 KiB of memory per bot, its connection on the server included.

### Game time

The game time of the server has authority. When a client enters the world,
nNetwork takes a follower of its game time (`IGameTime.Follow`, see [the
nGame sheet](../nGame/README.md#game-time)): until the client leaves, its
levers on the time scale, the tick rate, the jumps, and the freezes throw,
and the server drives them. A context that is not the client of a
connection keeps its levers.

The pause is the exception: `IGameTime.Paused` on a client asks its server
with the message `network.pause_request`, and the client pauses or resumes
when the game time of the server comes back, not at once.
`IGameTime.CanPause` on the client tells whether the server may pause; when
it may not, setting `Paused` to `true` throws. The server grants a request
only to the host, the client of its own process, and only while nothing
blocks its pause: an integrated server closed to the network pauses for its
host, and one open to the network or a dedicated server never does. A
request from another client is rejected as a request only the host may
make, and counts toward `network.rejectionLimit`.

The server sends the game time on the reliable channel `Messages`: as the
client enters the world, every second of ticks, and at the end of each frame
in which the pause, whether it may pause, the time scale, the tick rate, or the freeze of a
dimension changed, or a clock jumped. A message holds the pause and whether
the server may pause, the scale, the rate, and the clock of the dimension of the area of interest of the
client, with whether it is frozen and whether it jumped. The client updates
only the dimensions it has a clock for.

Between two messages, nGame moves the clocks of the client at each tick, as
everywhere. When one arrives, the clock of a dimension that is not frozen
becomes that of the server plus the ticks the client is ahead: the client
lives ahead of its server, and so do its clocks. A clock that jumped on the
server jumps on the client too, with its event; a gap of 2 ticks or more
otherwise is set back silently.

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

Emitted synchronously on the event bus, on a server, when the bus is present
and the event has handlers:

| Event | When |
| --- | --- |
| `PlayerDisconnected` | A player who had entered the world left: the connection closed, for the `DisconnectReason` it carries. It also carries the `PlayerIdentity` and the number of the connection. |

The event, `PlayerIdentity`, and `DisconnectReason` are declared in the
contract assembly `Nobara.Network.Contracts`, in the namespace
`Nobara.Network`: a module that only listens to them may reference that
assembly without depending on nNetwork. See [contract
assemblies](../../tools/Nobara.Sdk/README.md#contract-assemblies).

The extension nNetwork.Entities emits, on a server, in the same way:

| Event | When |
| --- | --- |
| `PlayerEntityReleasing` | A player linked to an entity left; a handler sets `KeepEntity` to keep the entity in the world. Declared in `Nobara.Network.Entities.Contracts`, namespace `Nobara.Network.Entities`. |

The handlers of `INetworkChunks.SubscribeDisplayEvents` hear the display
events of the changes of a chunk, on a client.

The handlers of `INetwork.SubscribeConnections` hear the opening and the
closing of connections, on both sides.

## Configuration

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `network.address` | user | string | `` |  | server |
| `network.areaMargin` | distribution | int | `1` | 0 to 8 | server |
| `network.encryption` | distribution | bool | `true` |  | both |
| `network.handshakeTimeout` | distribution | int | `10000` | 1000 to 300000 | both |
| `network.identityKey` | user | string | `` |  | server |
| `network.inputLead` | distribution | int | `2` | 1 to 16 | client |
| `network.inputQueue` | distribution | int | `16` | 4 to 128 | server |
| `network.inputRedundancy` | distribution | int | `5` | 1 to 32 | client |
| `network.maxConnections` | user | int | `256` | 1 to 4096 | server |
| `network.playerName` | user | string | `Player` |  | client |
| `network.port` | user | int | `24600` | 1 to 65535 | server |
| `network.rejectionLimit` | distribution | int | `20` | 0 to 100000 | server |
| `network.timeout` | distribution | int | `10000` | 1000 to 120000 | both |
<!-- nobara:generated:end -->

nNetwork.Entities:

<!-- nobara:generated:begin configuration nobara.network.entities -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `networkentities.budget` | distribution | int | `64` | 1 to 65536 | server |
| `networkentities.interpolationDelay` | distribution | int | `100` | 0 to 1000 | client |
<!-- nobara:generated:end -->

nNetwork.MemoryTransport:

<!-- nobara:generated:begin configuration nobara.network.memorytransport -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `memorytransport.latency` | user | int | `0` | 0 to 5000 | both |
| `memorytransport.loss` | user | int | `0` | 0 to 100 | both |
<!-- nobara:generated:end -->

nNetwork.Voxel:

<!-- nobara:generated:begin configuration nobara.network.voxel -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `networkvoxel.diffCompressionThreshold` | distribution | int | `256` | 0 to 65536 | server |
| `networkvoxel.rate` | distribution | int | `1024` | 16 to 1048576 | server |
| `networkvoxel.reach` | distribution | int | `8` | 1 to 64 | server |
| `networkvoxel.requestRate` | distribution | int | `20` | 1 to 1000 | server |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `network.address` | The address the UDP transport of a server listens on with `Listen()`: empty for every interface, or one IPv4 address. |
| `network.port` | The UDP port a server listens on with `Listen()`. |
| `network.maxConnections` | The most connections a server accepts on each transport. Read when a transport starts listening. |
| `network.timeout` | The time, in milliseconds, after which a connection that receives nothing closes with `Timeout`. Read at initialization. |
| `network.rejectionLimit` | The size of the bucket of rejected messages of a connection, emptied by one each second; when it overflows, the server closes the connection. 0 never closes. Read at initialization. |
| `network.encryption` | Whether connections are encrypted. Client and server must agree. Read at initialization. |
| `network.handshakeTimeout` | The time, in milliseconds, that each step of the handshake may take. Read at initialization. |
| `network.identityKey` | The file of the identity key of a server, relative to the configuration folder; empty for `network-identity.pem` there. Read when a transport that encrypts starts listening. |
| `network.playerName` | The name a client declares to the server at each connection; in offline mode, it gives the identity of the player. Read at initialization. |
| `network.areaMargin` | How many cells beyond the view a cell stays in an area of interest before it leaves, along the radius and the height. Read at initialization. |
| `network.inputRedundancy` | How many inputs a client sends in each packet: the newest, and those before it that the server has not acknowledged. Read at initialization. |
| `network.inputQueue` | How many ticks ahead of the server the queue of inputs of each client holds; an input further ahead is dropped. Read at initialization. |
| `network.inputLead` | How many ticks before their tick the inputs of a client aim to reach the server. More absorbs more jitter and loss, for more latency of the actions of the player. Read at initialization. |
| `memorytransport.latency` | The time, in milliseconds, that the memory transport holds each packet back, each way. Development mode only. |
| `memorytransport.loss` | The percentage of the packets of unreliable channels that the memory transport drops, each way. Development mode only. |
| `networkvoxel.rate` | The rate, in KiB per second, at which a server sends chunks to each client. |
| `networkvoxel.diffCompressionThreshold` | The size, in bytes, above which a server compresses the changes of a chunk. |
| `networkvoxel.reach` | The farthest, in blocks, from the entity of a player to the center of a cell at which a server accepts a block request of the player. Read at initialization. |
| `networkvoxel.requestRate` | The block requests a server accepts from one client each second, in bursts of twice as many; above it, a request is refused. Read at initialization. |

## Resources

None.

## Constraints

- Threads: call `INetwork` and read connections on the loop thread of the
  context. LiteNetLib receives and sends on threads of its own; its events
  wait in its queue until the loop thread polls them, so no code of nNetwork
  or of a handler runs elsewhere. A `NetworkBufferPool` may be used from any
  thread; a `BitWriter`, a `BitReader`, and a `NetworkBuffer` belong to one
  thread at a time. Each context has its own network and its own pool. The
  only thing shared between contexts is the process bridge of the memory
  transport, with its queues; each transport instance is called on the loop
  thread of its own context. The bots of a context start no thread: each bot
  has a UDP socket of its own, which LiteNetLib reads and writes in manual
  mode on the loop thread, in the phases where nNetwork receives and sends.
- No allocation: sending and receiving messages, grouping them, and
  dispatching them to handlers allocate nothing once the buffers of the
  connections have grown to the traffic. So do writing and reading, full or
  as a difference, and renting and returning buffers of a warm pool. So do
  moving an area of interest within its cell, and finding the areas of a cell
  into a list that has grown to the result. So do publishing the changes of
  a replicated object, sending them, and handing them to a receiver, once the
  buffers of the objects have grown.
  Creating objects and subscribing connections allocate. Opening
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
  in [the analyzer reference](https://github.com/NobaraEngine/docs/blob/main/reference/analyzers.md#network-serialization).

## Known limitations

- A bot does not decode its snapshots: a script knows where its bot entered
  the world, not where the server moved it. `BotWander` estimates the
  position from the directions it sent.
- Bots connect over UDP only, one socket each: a bot does not use the
  transport in memory.
- A bot asks for no view: the server streams it the chunks of the default
  view, which a player may have reduced.
- The bots of a context share its cadence: a bot corrects the drift of its
  clock by jumps of its numbers, not by a change of cadence.
- A bot trusts the identity of the server it was started against, and gives
  no credentials: it connects as an offline player.

- A server measures the reach of a block request from the position of the
  entity of the player, not from its eyes, and does not check that a solid
  block stands between them.
- A use and the placement that follows it are two requests: when the client
  predicts that no subscriber of `Interact` consumes the use, for example
  because the subscriber exists on the server alone, it sends the placement
  too, and the server applies both.
- Every block request is applied with the cause `hand`: a tool or a
  projectile of the client is not named to the server.
- A client settles a request as soon as its answer arrives: when the change
  it caused reached the client as a whole chunk, which applies once loaded,
  the cell may show the former block for the frames in between.
- A display event carries the network identifier of its actor only when the
  actor is the entity of a player: the entity of another actor, such as a
  creature, is not translated, and its `ActorNetworkId` is the default value
  even when the server replicates it.
- The cells a request claims guard against other requests only: an action of
  a module of the server on the same cell in the same tick still applies after
  it.
- `IVoxelBatches.Submit` and the technical batches of a client are not
  routed: they apply locally, and the next change of the chunk from the
  server overwrites them.
- The chunks of a replicated grid wait in the order the grid gives them,
  after the terrain: neither the distance of the grid nor its speed orders
  them.
- On a client without nPhysics, the spatial index of nVoxel keeps a
  replicated grid where it was created: the interpolation writes its
  transform, not its place in the index. nPhysics writes it back through the
  writer of the grid transforms, which moves it in the index.
- A server keeps what it sent of a chunk until its client leaves; a chunk
  that stays in the margin of an area after the client forgot it is asked for
  again by the client if a later difference does not continue from its version.
- The identifiers of message types remain hashes of their names; the session
  index tables do not replace them.
- One integrated server per process: the memory transport has one listener
  per process.
- An integrated server open to the network does not close to it again: its
  UDP transport stops with the server. The client of a server cannot ask it
  to change its port.
- The round trip that the memory transport reports is twice its own
  simulated latency, whatever the other side simulates.
- The memory transport never splits a reliable packet nor delays it beyond
  the simulated latency: it does not reproduce the congestion of a real
  network.
- The queues of the memory transport have no bound: a context that stops
  polling, such as one held at a breakpoint, lets the other side queue
  packets in memory until it polls again.
- The content of a module is compared over the resources loaded in each
  context: an override applied by a module of one side only to a resource of
  a common module makes the fingerprints differ, and refuses the client.
- The handshake allocates and runs on the loop thread: a flood of handshakes
  costs the server time. Each step is bounded in size and time, and a record
  at the wrong step refuses the connection.
- The reason of a refusal is sent while the connection stays open for a
  second; a transport that loses it leaves the other side with
  `ClosedByPeer`.
- Without an authentication module, the identity is the name the client
  declares (offline mode); without a module that verifies servers, nothing proves the
  identity of the server to the client.
- A server whose transport refuses a connection, for example because it is
  full, gives no reason: the client sees `DisconnectReason.Rejected`.
- Players who leave are announced on the event bus only when it is present.
- Without an authentication module, the newest connection of a name wins:
  anyone may disconnect a player by taking their name.
- A client that cannot read the key of the server refuses it in clear text;
  the server, which encrypts already, drops that refusal and sees
  `ClosedByPeer`.
- An entity the client owns takes the values of the server as they arrive:
  nothing predicts it on the client yet.
- The margin the clock of a client aims for is fixed by `network.inputLead`:
  it does not adapt to the jitter or the loss it meets.
- A pause asked by the host applies on its client one round trip after the
  request; the server pauses first.
- A client follows the clock of the dimension of its area only, and only
  when it already has a clock for that dimension.
- `LinkInputs` submits, on a client, the component of one replicated entity
  the local player owns: a player who owns several entities with it sends the
  input of one of them.
- The clock of a client jumps back when its inputs arrive more than 10 ticks
  too early, such as after the latency fell sharply: tick numbers then come
  again.
- A client receives the entities of the dimension of its area only.
- The visibility filters run for each entity and each client of its area, on
  the loop thread: a costly filter costs each tick.
- At most 64 marked components in a context.
- Messages go to one connection or to all; a module sends to the clients
  that see a cell by finding their areas with `Areas.GetAreas`.
- The streaming of chunks sends a chunk once: a chunk that changes on the
  server after it was sent is not sent again. The heights travel only with
  the records of chunks.
- A client loads chunks into the terrain of a dimension only when it holds
  that terrain: it drops the chunks of a dimension it does not hold, with a
  warning.
- The order in which a server sends chunks ignores where the player looks,
  which the server does not know: the simulation extent first, then by
  distance.
- While a client is connected or connecting, a chunk of a terrain that a
  module of the client holds with its own ticket, beyond the area or in
  another dimension, stays loading until the server sends it, or until the
  connection closes.
- The margin holds only chunks in memory that a move of the client took out
  of its view. A chunk that was still to load then may not be sent until the
  view takes it back; such a chunk, or one that a smaller view leaves out,
  may leave the memory of the server while the client still holds it.
- Areas of interest place no loading ticket on chunks and filter no entity:
  the extensions that stream chunks and replicate entities do it. nNetwork
  never caps a view by itself; a module calls `LimitView`, as nNetwork.Voxel
  does on a loaded server.
- The reduction of views of nNetwork.Voxel moves by one cell every 30 ticks:
  a sudden rise of the load, such as many players arriving at once, goes
  beyond the limit for a while. It lowers only the radius, never the height;
  its thresholds are fixed; and the load counts every chunk in memory, those
  of grids that no client asked for included.
- Below 75% of the limit, nNetwork.Voxel lifts every cap step by step, a
  cap that another module set through `LimitView` included.
- A handler of the cells of an area cannot change an area; a change made
  from it throws, and the exception is charged to nNetwork.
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
