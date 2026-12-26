# Glossary

This page defines the terms used across the Nobara documentation. Each term
has one meaning; the documentation does not use a second word for it.

## Terms

### Access API

The service of nStorage that inserts, extracts, and moves items over whole
[inventories](#inventory), by item, by filter, or by number, for machines that
know neither their sections nor their slots: `IItemTransfers`. See [the
nStorage module sheet](../../src/nStorage/README.md#access-api).

### Active cell

A cell whose [fluid](#fluid) may change, which nFluid updates at the next step of
the fluid. Every other cell sleeps, and costs nothing. See
[fluids](fluids.md#active-cells).

### Ambient occlusion

The darkening of the corners where blocks meet, computed by the mesher for
each vertex from the blocks beside its corner. See [the meshing of
chunks](chunk-meshing.md#ambient-occlusion).

### Archetype

The set of components that some entities of a world have in common. Entities
are stored by archetype, in blocks of unmanaged memory with one column per
component; an entity that gains or loses a component moves to another
archetype. See [the nEntity module sheet](../../src/nEntity/README.md#entities-and-archetypes).

### Area of interest

The cells, each the size of a chunk, around a player that a server considers
for their client, in one dimension at a time: a [view
radius](#view-radius) of cells sent to the client and a smaller [simulation
radius](#simulation-radius) of cells kept running. A cell leaves only once a
margin beyond the view, so a player at the edge of a cell does not make
chunks unload and load again. See [the nNetwork module
sheet](../../src/nNetwork/README.md#areas-of-interest).

### Attached inventory

An [inventory](#inventory) that belongs to a block, an entity, a player, or a
key of the world, and is saved in the data of this owner. nStorage creates it
at its first use, closes it when the owner leaves memory, and gives its content
to the game when the owner is destroyed. See [the nStorage module
sheet](../../src/nStorage/README.md#attached-inventories).

### Auxiliary project

A project that belongs to a module without being a module: it has no manifest
and its name ends with a reserved suffix (`.Build`, `.Generators`,
`.Analyzers`, `.Scripting`, `.TypeGen`, `.Tests`, or `.Benchmarks`). A
[contract assembly](#contract-assembly) is not one either. See
[the SDK page](../../tools/Nobara.Sdk/README.md#project-kinds).

### Backend

An extension of a base module that implements the module's neutral API with
a specific third-party library or platform API, such as a graphics API. The
base module selects a backend at run time. See [Technical
variants](architecture.md#technical-variants).

### Baseline

The last state of a serialized struct that the receiver is known to hold,
from which a difference is written: only the fields that changed since the
baseline are sent. See [the nNetwork module
sheet](../../src/nNetwork/README.md#serializable-structs).

### Biome

A kind of place of a generated world, such as plains or caves, with its colors
and its climate. Every module may read a biome; how a generator makes it is in
its [biome parameters](#biome-parameters). See [the `Biome`
resource](../reference/formats/biome.md).

### Biome map

The [biomes](#biome) of a chunk, one for each cell of 4 × 4 × 4 blocks. It is
saved with the chunk, and sent to the clients with it. See [the nWorld module
sheet](../../src/nWorld/README.md#biomes-of-the-chunks).

### Biome parameters

What one type of generator reads to make a [biome](#biome): a resource that
names the biome and the [generator](#generator), so that a module adds a biome
to a generator without changing it. See [the `Generator`
resource](../reference/formats/generator.md#biomes-of-a-generator).

### Biome selector

What a [generator](#generator) uses to choose the [biome](#biome) of a position,
from the values of its axes there. An axis, such as `temperature` or `depth`,
takes its value from a [noise](#noise) or from the depth. See [the `Generator`
resource](../reference/formats/generator.md#selector).

### Biome target

The place of a [biome](#biome) on the axes of the [selector](#biome-selector) of
its generator, such as a temperature or a depth: a value or a range on each
axis. See [the `Generator` resource](../reference/formats/generator.md#target).

### Bit packing

Writing values on just the bits they need, one after the other with no
alignment to bytes, such as a boolean on one bit and a value from 0 to 15 on
four. nNetwork writes all network data this way. See [the nNetwork module
sheet](../../src/nNetwork/README.md#wire-format).

### Blend radius

How far a [biome](#biome) weighs on the height of the ground around it, so that two
biomes meet on a slope and not on a cliff. See [the `HeightmapSettings`
resource](../reference/formats/heightmap-settings.md).

### Blob

Bytes stored under a key of the storage contract, opaque to the backend that
keeps them: nSave compresses them before. See [the nSave module
sheet](../../src/nSave/README.md#the-storage-contract).

### Block hook

What happens to blocks, such as a block being broken or used, that modules
subscribe to by type of block, by tag, or for every type. It is distinct from
the event bus: the tables of subscribers are built per type, so a block whose
type has no subscriber costs nothing. See [the nBlocks module
sheet](../../src/nBlocks/README.md#block-hooks).

### Block light

The light channel that the blocks which emit light spread from block to
block, from 0 to 15; with color, a red, a green, and a blue component. See
[voxel lighting](voxel-lighting.md#two-channels-per-block).

### Block request

What a client connected to a server sends instead of acting on blocks
itself: to place, to break, or to use a block, with a [request
number](#request-number) for the first two. The server checks it (reach,
rate, the chunks the client holds), applies it through the same actions and
hooks as any action, then answers the client alone, which settles its
[provisional change](#provisional-change). See [the nNetwork module
sheet](../../src/nNetwork/README.md#block-requests).

### Block sound

A sound that a block declares for what happens to it, such as `PlaceSound`,
`BreakSound`, `StepSound`, `FallSound`, and `ImpactSound`, a free property
that names a [sound event](#sound-event). nVoxel.Sound plays it when the
block is placed or broken and, with nPhysics, when a character walks or lands
on it or a body, such as a grid, hits it. See [Give sounds to
a block](../guides/give-sounds-to-a-block.md).

### Block state

One combination of the values of the state properties of a type of block,
such as `block:example.blocks.lamp[lit=true]`, numbered by an index that is
the same in every context that loads the same blocks. Not to be confused
with a [state](#state) of the application. See [the nBlocks module
sheet](../../src/nBlocks/README.md#block-states).

### Block type

A type of cell of a grid of voxels, defined by a `Block` resource and kept in
the block registry of nBlocks, such as `block:example.blocks.lamp`. The type
describes the blocks; the blocks placed in a world belong to the module that
stores them. See [the `Block` reference](../reference/formats/block.md).

### Body

An entity that nPhysics simulates: it carries the components of nPhysics,
and nPhysics writes its position. A body is static (it never moves on its
own), [kinematic](#kinematic-body), or dynamic (gravity, forces, and
collisions move it). See [the physics of nPhysics](physics.md).

### Bot

A lightweight client that a client context hosts: a full connection to a
server, driven by a script of inputs, without a world. The server treats it
as a player. See [Write a bot script](../guides/write-a-bot-script.md).

### Brightness query

The service of nLighting that gives the light at a block, channel by
channel: the sky channel, the block channel, and the light of the
[dynamic light sources](#dynamic-light-source) near it, never combined with
the time of day. Gameplay modules use it, for example to decide where
creatures appear. See [the nLighting module
sheet](../../src/nLighting/README.md#brightness-query).

### Build target

A way to build a game, declared in `build.nobara`: a platform, a side, and
the modules it leaves out. [`nobara build`](../reference/cli.md#nobara-build-target)
turns each target into an installed game and an archive.

### Buoyancy

The upward push of a [medium](#medium) on what is in it: the weight of the
medium displaced. A body floats where it displaces its own mass. See
[the physics of nPhysics](physics.md#bodies-in-a-medium).

### Bus

A node of the mixing tree of nAudio, declared in data with the resource type
`Bus`: its volume multiplies the volume of its children, and every
[sound event](#sound-event) plays on one bus, its category. The root is
`bus:nobara.audio.master`. See [the `Bus` reference](../reference/formats/bus.md).

### Byte message

A network message whose payload is an opaque block of bytes of at most a
declared size, for content whose size varies, such as a serialized chunk. It
shares the names, the hashes, and the validation of typed messages. See the
[nNetwork module sheet](../../src/nNetwork/README.md#typed-messages).

### Byte object

A [replicated object](#replicated-object) whose state and changes are opaque
blocks of bytes of at most a declared size, for content whose size varies,
such as a stack of items with its components. See [the nNetwork module
sheet](../../src/nNetwork/README.md#byte-objects).

### Capacity

The largest amount of [fluid](#fluid) that a cell holds, from 0 to 255, and the
openings of its faces: what the [shape](#shape) of its block leaves. See [the
nFluid module sheet](../../src/nFluid/README.md#capacity).

### Center of mass

The point of a [grid body](#grid-body) around which it turns, in the frame of
its grid: the average of the centers of its blocks, weighted by their mass.
Motion centers the body there and moves it as blocks change. See [grids that
move](moving-grids.md).

### Change version

A counter of an [entity world](#entity-world) that a write to a tracked
component records, per entity and per block, so that a reader finds what
changed since its last read. See [the nEntity module
sheet](../../src/nEntity/README.md#change-detection).

### Character controller

The part of nPhysics that moves characters: entities with the component
`CharacterBody`, upright boxes that follow their
[movement intent](#movement-intent) against the voxels and the static bodies,
and stand on a [support grid](#support-grid). It needs no backend, runs the
same code on both sides, and reads no input: the player controller of a game
decides the intent. See [Make a character walk](../guides/make-a-character-walk.md).

### Contract assembly

The assembly `Nobara.X.Contracts` that holds the events a module emits on the
event bus and the types of their fields, and nothing else. It lives next to
its module, has its version, and is installed as a library, even when only a
module that depends on its module is installed: another module subscribes to
the events without depending on the whole module, and they simply never come
when the module is absent. See [the SDK page](../../tools/Nobara.Sdk/README.md#contract-assemblies).

### Crush

What happens when a kinematic grid pushes a character against voxels or a
static body and the character has nowhere to go. nPhysics asks the resolver
of crushes what to do: block the grid, the default, let it pass, or move the
character elsewhere. See [Physics](physics.md#characters).

### Chunk

A fixed-size section of a grid of voxels. The voxel module stores the chunks of a grid
and references them from the grid's entity.

### Chunk attachment

Data that a module sends to the clients with each chunk of the terrain, through
nNetwork.Voxel, such as a map of the chunk that nVoxel does not know. See [the
nNetwork module sheet](../../src/nNetwork/README.md#chunk-attachments).

### Chunk difference

The changes of the blocks of a [chunk](#chunk) during one tick, which a server
sends to the clients that hold it: a list of cells with their final state, or
the whole chunk when that is shorter. A client checks the version it
continues from, and asks for the chunk again when it differs. See [chunk
differences](../../src/nNetwork/README.md#chunk-differences).

### Chunk update

What a module sends to the clients that hold a [chunk](#chunk) when it changed the
data of the chunk without changing a block, such as the [fluid layer](#fluid-layer).
See [the nNetwork module sheet](../../src/nNetwork/README.md#chunk-updates).

### Fresh list

A [chunk difference](#chunk-difference) of a replicated grid that names
every cell of its chunk that is not air: the client makes air of the cells it
does not name. A server sends each chunk of a grid this way first, and again
when the client asks for it. See [the nNetwork module
sheet](../../src/nNetwork/README.md#replicated-grids).

### Chunk group

The geometry of one grid on the GPU, for nRenderer: the chunk sections of the
grid and the transform they share, moved and interpolated like an object of
the render world. See [GPU-driven chunk geometry](chunk-geometry.md).

### Chunk section

The geometry of one chunk on the GPU: its vertices and its opaque, cut-out,
and transparent triangles, stored in the buffers that every section shares,
with the connections of its faces for the visibility graph. See [GPU-driven
chunk geometry](chunk-geometry.md).

### Natural channel

A per-block flag in a chunk that marks cells still matching the generated terrain.
It is separate from the block state so generation can track edits without changing
the block palette.

### Palette

The compact table of block state indices used by a chunk. Cells store an entry
index, and the palette chooses the narrowest packed entry width that can represent
its current values.

### Palette of tints

The 128 colors that the vertices of chunks name by an index, the first one white.
nVoxel.Renderer fills it with the tints of the blocks, the colors of the
[biomes](#biome), and those that other modules ask for. See [the meshing of
chunks](chunk-meshing.md#tints).

### Dense channel

A lazily allocated per-block array attached to a chunk, with a fixed width of
1, 8, 16, or 32 bits and a declared default value. Storage is allocated when
a value differs from the default and can be released by compaction.

### Block data

Rare, extensible data attached to one block cell, such as an inventory or
durability value. A block data type declares serialization and an optional
quarter-turn operation; it is separate from the block state index.

### Block batch

A group of block changes applied together at the World tick by nVoxel. An
action batch fires the nBlocks placing or breaking hooks; a technical batch is
used for work such as generation, grid split, or grid merge and skips those
hooks. See [the voxel batch cycle](voxel-batch-cycle.md).

### Batch notification

The per-chunk result that nVoxel emits after one block batch: old and new
states, metadata changes, and block data detached from replaced cells. A
subscriber can filter it by block type, tag, or block-data type. See [the
voxel batch cycle](voxel-batch-cycle.md#notifications-and-neighbors).

### Contact mask

A 4 × 4 bit mask for one face of a voxel shape. It marks the parts of the
face where two neighboring shapes can make structural contact.

### Instance-dependent shape

A block shape whose collision or other physical values can depend on the
block data attached to one cell. nVoxel evaluates it with a read-only data
view instead of caching one result for the whole state.

### Multiblock

A block type that occupies several grid cells. Each cell stores a part index,
and nVoxel calculates the origin from the rotated footprint and that index.

### Orientation

The discrete rotation stored in a block state: none, four horizontal
directions, six facing directions, or one of the 24 rotations of a cube.

### Part index

The state value that identifies one cell of a multiblock footprint. Part zero
is the origin and the other parts carry no shared block data.

### Shape

The registered geometric description of a block: neutral collision boxes,
face opacity, and contact masks. A shape is independent of the render mesh.

### Block state index

The 32-bit runtime identity of a block state in a chunk palette. nBlocks
assigns it to a combination of block type and state properties; index 0 is
air and the value is not a persistence identifier.

### Chunk ticket

A revocable handle that holds chunks of a grid in memory at a level: loaded,
active (its blocks tick), or active at a reduced frequency. A chunk that no
ticket holds is unloaded after a delay. See [voxel worlds](voxel-worlds.md#loading-chunks).

### Chunk provider

A source of chunks, such as a save or a generator, asked in order for a chunk
that a ticket holds and that is not in memory. The first provider that accepts
the chunk writes its blocks in a background job. See [voxel
worlds](voxel-worlds.md#loading-chunks).

### Chunk contributor

What a module registers with nSave to save data with each chunk of the terrain,
such as its light. The data is written when the blocks are, or when the module
tells that it changed. See [the nSave module
sheet](../../src/nSave/README.md#chunk-contributors).

### Content provider

A chunk provider that writes whole chunks, their blocks and what else it has,
such as their block data and the heights of their column. It may answer that
a chunk comes later: no other provider is asked, and the chunk stays loading
until the provider wakes nVoxel. The network is the content provider of the
terrain of a client. See [voxel worlds](voxel-worlds.md#loading-chunks).

### Linked ticket

A ticket that nVoxel places on the chunks of a multi-block's footprint while
the chunk of its origin is held, so the multi-block stays whole. It does not
propagate. See [voxel worlds](voxel-worlds.md#loading-chunks).

### Scheduled tick

A tick of one block, asked for a number of ticks of its dimension clock ahead,
and delivered by the `ScheduledTick` block hook. It waits in the queue of its
chunk. See [voxel worlds](voxel-worlds.md#block-ticks-and-frozen-dimensions).

### Random tick

A tick delivered by the `RandomTick` block hook to cells drawn at random in
each active chunk, at each tick, for growth and decay. See [voxel
worlds](voxel-worlds.md#block-ticks-and-frozen-dimensions).

### Height map

For a column of chunks, the highest opaque block known in each of its 32 × 32
columns of blocks. See [voxel worlds](voxel-worlds.md#height-maps-and-queries).

### Heightmap

The module of the reference [generator](#generator), whose ground has one height for
each column of blocks. Not to be confused with the [height map](#height-map) of a
column. See [its module sheet](../../src/Heightmap/README.md).

### Client clock lead

How many ticks ahead of its server the simulation of a client runs, so that
the input of a tick reaches the server before the server runs that tick:
about half the round trip, plus a margin the server measures and the client
keeps by changing the cadence of its ticks a little. See [the nNetwork module
sheet](../../src/nNetwork/README.md#clock-of-a-client).

### Collision layer

One of the 32 layers a [body](#body) can belong to. Each body has the layers
it belongs to and the layers it collides with, as two masks; two bodies
collide when each belongs to a layer the other collides with. Physics
queries use the same masks. The last layer, bit 31, is kept for the voxels
of every grid (`CollisionFilter.VoxelLayer`).

### Continuous collision detection

A setting of a [body](#body) for fast bodies such as projectiles: the
backend follows the body along its whole path during a step, so that it
stops at a thin wall instead of going through it. It costs more than the
default detection, and is turned on body by body.

### Contact event

A contact between a body that reports its contacts and another body or a
block, as nPhysics lists it at the end of a step: a contact that began, one
that ended, or an impact, when the parts approached at the impact speed of
the body or faster. See [the physics of nPhysics](physics.md#contact-events).

### Command buffer

A list of GPU commands recorded by a module, then submitted to the
[graphics device](#graphics-device) in a frame: render passes, pipeline and
resource bindings, draws, dispatches, barriers. The OpenGL backend replays it
on the loop thread when it is submitted. See [the nGraphics module
sheet](../../src/nGraphics/README.md#command-buffers).

### Component

A piece of data attached to an [entity](#entity): an unmanaged struct,
registered under a qualified name that starts with the identifier of its
module. See [the nEntity module sheet](../../src/nEntity/README.md#components).

### Component reader

Code that a module registers with a [component](#component) to read the values
that [entity definitions](#entity-definition) write for it, instead of matching
them to the public fields of its struct by name. See [the nEntity module
sheet](../../src/nEntity/README.md#component-values).

### Configuration key

A named setting declared by a module in its manifest, with a type, a
default, bounds, and a scope (`user` or `distribution`).

### Container

The file in which nSave.Disk keeps the blobs of one group of a world, in
slots, written out of place in segments of fixed size: `.nbw` for a named
group, `.nbr` for an indexed one. See [the container
format](../reference/formats/save-container.md).

### Content hash

The SHA-256 hash that the resource compiler computes for each resource: its
content, its free properties, its binary files, and the hashes of the
resources it references. See [the `.nof` reference](../reference/formats/nof.md#content-hash).

### Content registry

A platform module that holds the definitions of one kind of game content,
such as blocks or items. It is distinct from the service registry.

### Context

An isolated runtime instance of a game side: client or server. Each context
has its own loop thread and its own service registry, and contexts share no
service. A process can host both, for example a client with an integrated
server.

### Core

The minimal part of the engine that orchestrates every module: it loads
modules, runs the loop, schedules jobs, manages configuration, and provides
the service registry. The core is not a module and knows nothing about the
game world.

### Correction smoothing

What hides a [reconciliation](#reconciliation) from the eye: the jump of the
simulated position becomes an offset, `PredictionCorrection`, that the
display adds to the position of the entity and that halves every 0.1 s.
Only what is drawn slides; the simulation is already where the server put
it. Past 4 blocks, such as after a teleport, the entity is shown at its new
place at once. See [the nPhysics module
sheet](../../src/nPhysics/README.md#prediction-of-the-player).

### Crash report

A file that the core writes to the logs folder before a context stops on an
error. It names the module, the lifecycle step, and the exception. See [the
core](../../src/Core/README.md#error-policies).

### Day and night multiplier

The factor of the sky light of chunk geometry, per channel, that a view
applies in the shader (`RenderView.SkyLight`): white by day, darker and bluer
at night. The engine knows no time of day; a game module sets it from its
clock. Changing it remeshes nothing. See [voxel
lighting](voxel-lighting.md#day-and-night).

### Debug drawing

Lines, boxes, and spheres that any module draws in the world for a time, to
see what its code does: chunk borders, colliders, paths. On in [development
mode](#development-mode) only. See [the nRenderer module
sheet](../../src/nRenderer/README.md#debug-drawing).

### Debug tools

The windows of [nDebug](#ndebug) for the developer, such as the profiler and
the settings, with their menu bar. F1 opens and closes them; the key
`debug.tools` of the distribution decides whether they are available. See
[the nDebug module sheet](../../src/nDebug/README.md#tools-and-screens).

### Debug window

A window of [nDebug](#ndebug) that a module registers and draws with Dear
ImGui: a [debug tool](#debug-tools), or a screen of the game such as a menu.
See [the nDebug module sheet](../../src/nDebug/README.md#debug-windows).

### Decoder

The code that the module owning a resource type registers with the core to
turn each loaded resource of the type into an object of the module. The core
decodes each resource once per process. See [the core
page](../../src/Core/README.md#loading-resources).

### Depth prepass

A pass that draws the depth of the opaque geometry before any color, so that
the next pass shades each pixel once, for the nearest surface only.
[UNGP](#ungp) runs one, which can be turned off. See [the render
pipelines](render-pipelines.md#why-a-depth-prepass).

### Depth pyramid

The depth of a frame reduced level by level, each value keeping the farthest
depth of the four below it, also called a Hi-Z buffer. The culling of the GPU
tests a box against the level where it covers at most two values per axis: a
box nearer than none of them was hidden. nRenderer builds it from the depth of
one frame for the culling of the next. See [GPU-driven chunk
geometry](chunk-geometry.md#occlusion-culling).

### Hi-Z

See [depth pyramid](#depth-pyramid).

### Deferred event

An event that a module queues instead of emitting at once. The event bus hands
it to its handlers after the simulation, on the loop thread. Any thread can
queue one, jobs included. A deferred event cannot be cancelled.

### Derived random

A random draw whose seed is hashed from what the draw is for, such as the
[generation seed](#generation-seed) of a dimension, a stage, and a chunk,
rather than taken from a global generator: it does not depend on the order in
which chunks are generated. See [the nWorld module
sheet](../../src/nWorld/README.md#random-draws).

### Deterministic generation

World generation that gives the same blocks, to the bit, for the same seed,
whatever the processor and the order in which the chunks are generated. An
assembly that takes part in it is marked `[assembly: DeterministicGeneration]`,
and the analyzers then report the operations that break it. See [deterministic
generation](deterministic-generation.md) and [the analyzer
reference](../reference/analyzers.md#deterministic-generation-rules).

### Development build

A build of a target for development, made with `nobara build --development`:
debug configuration, no ReadyToRun, no archive. Its executable accepts
`--hot-reload`. See [the command-line reference](../reference/cli.md#development-builds).

### Development mode

A way to run the engine with checks that cost time, chosen when the engine
starts (`EngineOptions.DevelopmentMode`). In this version it checks the data
that jobs and tick systems declare, it accepts reloaded resources, and it
turns on [debug drawing](#debug-drawing). See
[the core page](../../src/Core/README.md#declared-accesses).

### Dimension clock

The game time of one dimension: a raw count of game ticks on 64 bits, which
goes up by one at each tick unless the dimension is frozen, and which can
jump forward. It knows no day or season. See [the nGame module
sheet](../../src/nGame/README.md#game-time).

### Display event

What a client reads with a chunk difference to play an effect: the cause and
the actor of a batch of blocks, how many cells it changed, and the first of
them with their state before and after. See [chunk
differences](../../src/nNetwork/README.md#chunk-differences).

### Display mode

How the [window](#window) occupies the screen: windowed, borderless full
screen, or exclusive full screen at a chosen [video mode](#video-mode). The
player chooses it with the configuration keys of [nFrames](#nframes). See
[its module sheet](../../src/nFrames/README.md#configuration).

### Distribution

A game, as a set of modules declared in a project file and an engine file
and fixed when it is built. The result is a distribution manifest.

### Dynamic light source

An entity that carries light, such as a torch held in the hand, through the
component `nobara.lighting.dynamic_light`. Its light is not spread through
the blocks: the [brightness query](#brightness-query) adds it by its
distance, so it costs nothing when it moves. See [voxel
lighting](voxel-lighting.md#dynamic-light-sources).

### EFX

The effects extension of OpenAL: low-pass filters on a source, effect slots,
and effects such as reverberation, which a source sends to. nAudio.OpenAL
uses it for the cutoff of a voice and for
[reverberation buses](#reverberation-bus). A device without it reports
neither filters nor effects. See [the OpenAL backend](../../src/nAudio/README.md#naudioopenal).

### Emergency hook

Code that a module registers to run before a context stops on an error, such
as an emergency save of the world.

### Emission processor

A link of the chain of nAudio through which a module changes every voice from
the world around it: a factor of its gain, the cutoff of a low-pass filter,
and the level of a send to a [reverberation bus](#reverberation-bus). nAudio
smooths what the chain produces. See [the voices of
nAudio](audio-voices.md#emission-processors).

### Emission service

The service of nAudio, `IServerSounds`, through which a server sends a sound
to the clients that should hear it, which play it; the server plays nothing.
Not to be confused with an [emission processor](#emission-processor), which
changes the voices a client plays. See [Play a sound from the
server](../guides/play-a-sound-from-the-server.md).

### Entity

An object of the game world in the entity component system, identified by
the components attached to it and by an `EntityId` in its
[entity world](#entity-world). A grid of voxels is an entity.

### Entity command buffer

Structural changes to an [entity world](#entity-world), such as creating
entities or adding components, recorded while an
[entity system](#entity-system) runs and applied once it returns. See [the
nEntity module sheet](../../src/nEntity/README.md#structural-changes-during-a-system).

### Entity component system

The architecture that represents the game world as entities, components, and
systems. It is provided by the platform module [nEntity](#nentity).

### Entity converter

Code of a module that reads the [free properties](#free-property) of each
[entity definition](#entity-definition) when the definition is loaded, and adds
or fills components of that module, such as a body built from `Weight`. Without
the module, the property adds nothing. See [the nEntity module
sheet](../../src/nEntity/README.md#converters).

### Entity definition

The components of an entity and their initial values, written in an `Entity`
resource of a `.nof` file and loaded once per context by nEntity, which creates
entities from it. Its components are fixed when it is loaded. See [the `Entity`
reference](../reference/formats/entity.md).

### Entity factory

An object a module adds on both sides to nNetwork.Entities, under a name, to
replicate entities that have no [entity definition](#entity-definition), such
as grids: the server registers an entity with the factory and a few bytes of
data, and the client asks the factory to create its own entity from them. See
[the nNetwork module sheet](../../src/nNetwork/README.md#entity-replication).

### Entity holding

The fact, on a server, that a client holds a replicated entity: it
acknowledged the creation of the entity, and not yet its destruction. A
module waits for it before it sends data of its own about the entity. See
[the nNetwork module sheet](../../src/nNetwork/README.md#entity-replication).

### Entity system

A [system](#system) registered with nEntity. nEntity registers it with nGame
as one [tick system](#tick-system) that runs it once per
[entity world](#entity-world), in the order of the dimensions, skipping
frozen ones. See [the nEntity module sheet](../../src/nEntity/README.md#entity-systems).

### Entity world

The entities of one dimension, with their components: an ECS world. Each
dimension has its own, created and destroyed by the module that owns the
dimensions during a [world session](#world-session). See [the nEntity module
sheet](../../src/nEntity/README.md#worlds).

### Entry step

What a module of a server prepares before a player enters the world, such as
reading their data from a save. It can let the player in, give the place where
they enter, or refuse them. See [the nNetwork module
sheet](../../src/nNetwork/README.md#entry-steps).

### Entry assembly

The assembly of a game that holds its `main()` for each side and embeds its
distribution manifest. `nobara generate` writes its project; it is never
written by hand. See [the command-line tool page](../../tools/Nobara.Cli/README.md#the-entry-assembly).

### Error policy

What the core does when a module throws: stop the context, disable the module
and every module that requires it, or log and continue. The distribution
chooses it for each module; required and platform modules always stop. See
[the core](../../src/Core/README.md#error-policies).

### Event

A `struct` that a module declares to tell other modules that something
happened or is about to happen, such as a player joining. Handlers receive it
by reference, and an event that implements `ICancellable` can be cancelled.
See [the nEvent module sheet](../../src/nEvent/README.md).

### Event bus

The part of a context that delivers events to their handlers, supplied by the
platform module nEvent. It is not used on hot paths. See [the nEvent module
sheet](../../src/nEvent/README.md).

### Event handler

The code that a module subscribes to the event bus for one type of event. A
handler has a priority, and the module receives a handle that removes it. A
handler that throws is logged with its module and the other handlers still
run. Not to be confused with a phase handler, which a module subscribes to a
phase of the loop.

### Event priority

The place of an event handler among the handlers of an event: `Lowest`,
`Low`, `Normal`, `High`, `Highest`, then `Monitor`, which only reads the final
event. Handlers run from the lowest priority to the highest, so the highest
has the last word. Handlers of the same priority run in the load order of
their modules, then in the order they subscribed.

### Extension

A module that adds something to a parent module (a feature, a backend, a
transport, or a client-only part). It has the same level as its parent and
depends on it. See [Extensions](architecture.md#extensions).

### Extractor

Code of a module that copies what it draws to the [render
world](#render-world) at every frame, before the frame is drawn: only what
changed since its previous call. See [the frames of the renderer](render-frames.md#why-a-render-world-filled-by-extraction).

### Extruded sprite

A sprite with thickness: its image on the front and on the back, and a side
along each edge of its opaque texels. nItems.Renderer shows so in the world the
items that declare a sprite. See [the nItems module
sheet](../../src/nItems/README.md#the-look-of-an-item).

### Face shade

The factor by which the chunk shader of [UNGP](#ungp) darkens a face of
chunk geometry by its direction: the top is brightest and the bottom
darkest, so the shape of the terrain reads before there is lighting. See
[the render pipelines](render-pipelines.md#why-chunk-faces-are-shaded-by-their-direction).

### Feature

Something that generation places many times in a world, such as a tree, a vein of ore, a
boulder, or a plant: a resource that says its shape, how often it is there, on which
blocks, and in which [biomes](#biome). One that crosses several chunks is whole. See [the
`Feature` resource](../reference/formats/feature.md).

### Feature extent

How far a [feature](#feature) may place blocks around its origin, at most 32 blocks in
each direction. Each chunk looks for the features that start this far from it. See [the
nWorld module sheet](../../src/nWorld/README.md#features).

### Fixed phase

A phase of the loop that runs once per tick due rather than once per frame,
so zero, one, or several times in a frame. See [the core
page](../../src/Core/README.md#loop).

### Fluid

What a cell of a [grid](#grid) may hold beside its block, such as water, defined
by a [`Fluid` resource](../reference/formats/fluid.md).

### Fluid layer

What every cell of a [grid](#grid) holds of a [fluid](#fluid): a
[dense channel](#dense-channel) of the chunks, which nFluid writes. See [the nFluid
module sheet](../../src/nFluid/README.md).

### Fluid pool

A mass of [fluid](#fluid) that generation places at rest in a closed hollow of the ground
or of a cave, such as a lake. See
[fluids](fluids.md#fluids-made-by-generation).

### Fluid reaction

What happens where a [fluid](#fluid) touches another fluid, or a block, defined by a
[`FluidReaction` resource](../reference/formats/fluid-reaction.md). See
[fluids](fluids.md#reactions).

### Flow distance

The number of blocks that a [fluid](#fluid) of the mode `Levels` runs from its
[source](#source) on flat ground. See [fluids](fluids.md#levels).

### Frame

One pass of the loop of a context: the synchronization point, the start of
the frame, then each phase in order.

### Frame in flight

A frame that the GPU may still be running while the CPU records the next
one. The [graphics device](#graphics-device) keeps up to two by default and
waits, at the start of a frame, for the one that used the same slot, so the
CPU never rewrites data the GPU still reads. See [the nGraphics module
sheet](../../src/nGraphics/README.md#frames-in-flight).

### Free property

A value of a resource that its own type does not declare, written in its
`<Properties>` block for other modules to read, such as `Weight`. See [the
`.nof` reference](../reference/formats/nof.md#free-properties).

### Freeze

The time during which the simulation waits, between two ticks, while nSave
copies what changed for a save point. The game goes on while the copy is
written. See [the nSave module sheet](../../src/nSave/README.md#save-points).

### Frozen body

A body that no [physics region](#physics-region) holds, or that reaches a
chunk of the terrain that is not loaded or not active: nPhysics keeps its
position and velocities, and simulates it again once a region holds it and
those chunks are active.

### Full velocity

The mode of a [movement intent](#movement-intent) in which the module of a
character gives the velocity of the step on its three parts, and nPhysics
only resolves the collisions: a game writes its own gravity, jumps, and drag.

### Game module

A module that implements a feature of a game, such as a world generator or a
mob. It depends on platform modules and on other game modules. See
[Architecture](architecture.md#overview).

### Game time

The time of the simulated world, as opposed to real time: the tick number of
the context and the dimension clocks. It stops during a pause and follows the
time scale. See [the nGame module sheet](../../src/nGame/README.md#game-time).

### Generation band

The heights that a [generator](#generator) fills. There is only air above it,
and a single block or nothing below. It does not limit where players build. See
[the `Generator` resource](../reference/formats/generator.md#content).

### Generation seed

A number of 64 bits from which the generation of a world draws all that is
random. Others are derived from it by hashing: that of a stage, of a chunk, of a
feature. A client never receives it. See [the nWorld module
sheet](../../src/nWorld/README.md#random-draws).

### Generation settings

Everything that decides the blocks that a dimension is generated with, besides
the code and the [generation seed](#generation-seed): its [generator](#generator),
its [band](#generation-band), its [biomes](#biome), and its
[stages](#generation-stage). A saved world keeps them, with their
[fingerprint](#settings-fingerprint). See [the nWorld module
sheet](../../src/nWorld/README.md#saved-worlds).

### Generation stage

A step of the generation of a chunk, such as its caves. It declares what it
reads and writes, and how far around the chunk it reads. A
[generator](#generator) can turn it off by name, and another module can insert
its own at an [insertion point](#insertion-point). Not to be confused with a
[stage](#stage) of the simulation tick. See [the nWorld module
sheet](../../src/nWorld/README.md#stages).

### Generator

A description of a world to generate, which a dimension may use: a type of
generator, which a module registers in code, and its settings, which are
resources. See [the `Generator` resource](../reference/formats/generator.md).

### Generic representation

The compiled form of XML content whose schema the compiler does not know: an
element with its attributes, children, typed values, and positions. It holds
components, free properties, and module configurations.

### Ghost body

The double of a body in the [physics region](#physics-region) next to its
own, near their border: a body of the same kind, placed again where the body
is before each step, so that the bodies of that region collide with it.

### Global event

Something that happens to the whole application, such as a stop request,
which the active state of the state stack decides about first. When the state
does not handle it, its default action applies. See [the nContext module
sheet](../../src/nContext/README.md#global-events).

### Game time follower

A hold on the game time of a context, taken by nNetwork when a client enters
the world: while it is held, the context has no authority over game time, its
levers throw, except the pause, which it asks of its server, and the follower
applies the pause, the time scale, the tick rate, the jumps, and the freezes
of the server. See [the nGame module
sheet](../../src/nGame/README.md#game-time).

### Graphics device

The object of nGraphics that talks to the GPU through a
[backend](#backend): it creates GPU resources and pipelines, runs
[command buffers](#command-buffer), and paces the
[frames in flight](#frame-in-flight). See [the nGraphics module
sheet](../../src/nGraphics/README.md).

### Greedy meshing

The meshing of cubes that covers each slice of a chunk with the largest
rectangles of equal visible faces, so a flat floor of a chunk is one quad.
See [the meshing of chunks](chunk-meshing.md#greedy-meshing-of-cubes).

### Grid

A set of voxels organized in chunks, such as a world dimension. A grid is an
entity. The word *grid* is used for every voxel grid, terrain included.

### Grid body

A [grid](#grid) that Motion makes a [body](#body) of nPhysics: its mass,
[center of mass](#center-of-mass), and inertia come from its blocks, and it
moves dynamically or kinematically. See [grids that move](moving-grids.md).

### Grid index

The records of the saved grids of a dimension other than its terrain, which nSave
reads when a world opens: where each grid is, what it covers, and where its chunks
are stored. See [the nSave module sheet](../../src/nSave/README.md#grids).

### Grid joint

A hinge, a slider, or a fixed joint that Motion makes between a grid and its
carrier, another grid that Motion moves or the terrain, with an optional
motor. It is given in the frame of the grid. See
[grids that move](moving-grids.md#joints).

### Grid lead

How far ahead of the replicated grids it shows a client predicts the
character of its player, in seconds: the predicted tick less the tick of
the server the interpolation shows. For that character alone, a replicated
grid that moves stands where its shown velocities take it by then. Not the
[client clock lead](#client-clock-lead), which is how far the simulation of a
client runs ahead of its server. See [the nPhysics module
sheet](../../src/nPhysics/README.md#prediction).

### Grid merge

The technical operation that rotates and moves every occupied cell of one
voxel grid into another, then destroys the absorbed grid after its removal
batch completes. See [the voxel batch cycle](voxel-batch-cycle.md#placement-and-grid-moves).

### Grid pack

The group of a save where nSave keeps the chunks of all the small grids of a
dimension, so that hundreds of them do not make hundreds of files. A grid too
large for a [region](#region) leaves it for regions of its own. See [the nSave
module sheet](../../src/nSave/README.md#grids).

### Grid split

The technical operation that moves a complete selection of voxel cells,
including complete multiblocks and their metadata, into a new grid. See [the
voxel batch cycle](voxel-batch-cycle.md#placement-and-grid-moves).

### HDR

High dynamic range: colors stored as linear floating-point values that may
exceed 1, so that very bright light keeps its difference from bright light.
[UNGP](#ungp) draws the scene in HDR, then converts it to the colors of the
screen by [tonemapping](#tonemapping). See [the render
pipelines](render-pipelines.md#why-the-scene-is-drawn-in-hdr).

### Headless

Running without a display: no window shows, and nothing is rendered. A
dedicated server is headless, since it runs without nFrames. A headless
client uses the null backend of [nFrames](#nframes), which paces its frames
and takes the events of its window from a test or a script. See
[nFrames.Null](../../src/nFrames/README.md#nframesnull).

### Handshake

The steps a connection follows before the player enters the world: keys and
encryption, proof of the identity of the server, authentication of the
player, comparison of the modules and resources of both sides, the
[session index tables](#session-index-table), and the entry into the world.
Each step may refuse the connection with a named reason. See [the nNetwork
module sheet](../../src/nNetwork/README.md#handshake).

### Hot path

Code that runs often enough for allocations or slow constructs to matter,
marked with the `[HotPath]` attribute. Managed allocations, LINQ, capturing
closures, and boxing are forbidden there, and the engine analyzers enforce it.
Hot path code may call a method marked `[AllocatingWork]`, with the reason.
See [the analyzer reference](../reference/analyzers.md#hot-path-rules).

### Hot reload

Reloading the resources of modules while a development build runs, from
their `.nof` files and the files they reference: the changed module is
compiled again and each context takes the result at its next frame. See [the hot reload page](../../tools/Nobara.HotReload/README.md).

### HRTF

Head-related transfer function: the filtering by which the head and the ears
change a sound according to its direction. A device that applies it to a
stereo output lets a player with headphones place a sound ahead, behind,
above, or below. `audio.hrtf` turns it on, off, or leaves the decision to
the device. See [the voices of nAudio](audio-voices.md#the-listener).

### Immersion

The share of the height of a [character](#character-controller) that is in a
[medium](#medium), from 0 to 1. The [movement rules](../guides/react-to-the-immersion-of-a-character.md)
of a game read it to swim.

### Input action

What the game reads instead of keys, such as "jump" or "move": a resource of
type `InputAction` that declares its kind of value (button, float, 1D axis,
or 2D axis), its default bindings, and its interaction. The player can change
its bindings. See [the `InputAction` reference](../reference/formats/input-action.md).

### Input binding

A key, an axis, a composite of keys, or a combination of keys that gives the
value of an input action. Keys are named by physical position, such as
`Key.W`. See [the `InputAction` reference](../reference/formats/input-action.md#bindings).

### Input interaction

How a press of the bindings of an input action becomes a press of the action:
press, release, hold, tap, double tap, or toggle. It is declared in the
resource, and the player can change it. See [the `InputAction`
reference](../reference/formats/input-action.md#interactions).

### Input layer

A reader of input in the stack of [nInput](#ninput), such as the debug
overlay, a screen, the heads-up display, or the player controller. Input goes
from the layer of highest priority down; each layer evaluates the actions from
what reaches it, and may consume an input or capture a device. See [the
nInput module sheet](../../src/nInput/README.md#layers).

### Input map

A group of input actions that the game turns on and off together, such as
"on foot" or "vehicle": a resource of type `InputMap`. An action of an
inactive map is not evaluated.

### Input redundancy

The inputs of earlier ticks that a client repeats in each packet of inputs,
until the server acknowledges them, so that a lost packet costs nothing when
a later one arrives in time. See [the nNetwork module
sheet](../../src/nNetwork/README.md#inputs).

### Input sampler

What reads the input actions of a layer at the fixed tick: each sample
gathers what happened since the previous one, so that no press is lost
between two ticks and the movements of the mouse add up. See [the nInput
module sheet](../../src/nInput/README.md#reading-actions).

### Insertion point

A named place in an order of work that one module sets, where other modules add
their own: [render passes](#render-pass) in the [render graph](#render-graph)
of a [render pipeline](#render-pipeline), such as after the opaque geometry
([the nRenderer module sheet](../../src/nRenderer/README.md#insertion-points)),
or [generation stages](#generation-stage) between those of a
[generator](#generator), such as once the ground is made ([the nWorld module
sheet](../../src/nWorld/README.md#stages)).

### Installed game

The folders that a build of a target produces: `bin/` for the runtime, the
core, and the entry assembly; `system/` and `game/` for the modules; `lib/`
for their libraries and contract assemblies; the executable at the root. See [the command-line
reference](../reference/cli.md#the-installed-game).

### Integrated server context

The server context that a client creates in its own process, for a solo game
or a listen server, and destroys when the game ends. It runs on its own loop
thread and talks to the client only through a transport. See [the core module
sheet](../../src/Core/README.md#integrated-server), and [the nContext module
sheet](../../src/nContext/README.md#integrated-server) for the states that
drive it.

### Interaction kind

A way of using an item that handlers are attached to, such as `Use`,
`UseOnBlock`, `UseOnEntity`, or `Attack`; a module may declare more. Which
input triggers which kind is up to the game. See [the nItems module
sheet](../../src/nItems/README.md#usage).

### Interned components

The differences of an [item stack](#item-stack) from the default components
of its item, kept once per context and shared by every stack with the same
item and the same differences: comparing two stacks compares two
references, and many identical stacks cost one set. See [the nStorage module
sheet](../../src/nStorage/README.md#interned-components).

### Interpolation delay

How far in the past a client shows the replicated entities it does not own:
it places them between two states received from the server, so that a late
or lost snapshot does not make them jump. 100 ms by default. See [the
nNetwork module sheet](../../src/nNetwork/README.md#entity-replication).

### Inventory

An object of nStorage that holds [item stacks](#item-stack) in named
[sections](#inventory-section), outside the entity worlds. It changes by
[transactions](#inventory-transaction) only. See [the nStorage module
sheet](../../src/nStorage/README.md#inventories).

### Inventory layout

The description of an [inventory](#inventory): its sections, their shape, and
their rules. An `Inventory` resource gives one, such as
`inventory:example.chest`, which every inventory of that kind shares; code can
create others. See [the `Inventory`
reference](../reference/formats/inventory.md).

### Inventory request

An [inventory transaction](#inventory-transaction) that a client asks its
server to apply. The client shows it at once in a [provisional
layer](#provisional-layer), and the server judges it with its own rules. See
[the nStorage module
sheet](../../src/nStorage/README.md#requests-of-a-client).

### Inventory section

A named part of an [inventory](#inventory): a list of slots with one stack in
each, or a spatial grid where a stack covers the cells of its size. See [the
nStorage module sheet](../../src/nStorage/README.md#inventories).

### Inventory transaction

A list of operations on one or several [inventories](#inventory), such as
insertions and moves, simulated without effect, or applied as a whole or not
at all. See [the nStorage module
sheet](../../src/nStorage/README.md#transactions).

### Inventory view

What a server holds while it sends an [inventory](#inventory) to a client, as
its owner or as a viewer. The client receives the inventory until its last
view is disposed. See [the nStorage module
sheet](../../src/nStorage/README.md#inventories-sent-to-clients).

### Isolation class

A class marked `[UsesOptionalDependency]` that holds all the code of a module
that uses one of its optional dependencies, so that the module loads when the
dependency is absent. See [the analyzer
reference](../reference/analyzers.md#optional-dependency-rules).

### Item

A type of object that can be held and stored, defined by an `Item` resource
and kept in the item registry of nItems, such as `item:example.food.steak`.
An item describes a type, never an instance: stacks of items belong to the
module that stores them. See [the `Item` reference](../reference/formats/item.md).

### Item component

A piece of data attached to an item, defined in code by a module and given
default values in the `.nof` file of the item, such as the nourishment of a
food. A stack may change the value for itself. Not to be confused with a
[component](#component) of an entity. See [the nItems module
sheet](../../src/nItems/README.md#item-components).

### Item icon

The small image of an item for a user interface, drawn once from its model, its
block, or its sprite by nItems.Renderer, and kept in a texture array. See [the
nItems module sheet](../../src/nItems/README.md#icons).

### Item stack

An [item](#item), a quantity, and the [item components](#item-component)
of the stack, as [interned components](#interned-components): the value that
inventories, items on the ground, and loot hold. A stack never changes;
its operations return another stack. See [the nStorage module
sheet](../../src/nStorage/README.md#stacks).

### Job

A unit of work that the core's job system runs on a worker thread: a struct
that implements `IJob`, or `IJobFor` for a parallel job that runs once per
index of a range. Modules never create threads. See [the core
page](../../src/Core/README.md#jobs).

### Job data

The name of a piece of data that jobs read or write, such as the storage of a
component. Jobs declare the job data they touch, so that the job system orders
conflicting jobs, and checks the declarations in development mode.

### Journal

The file `journal.nbj` of a world in nSave.Disk, which records the new root
of every container that a commit changes before any of them is written, so
that a crash leaves the commit either whole or absent. See [the journal
format](../reference/formats/save-journal.md).

### Kinematic body

A [body](#body) that code moves, through velocities or a target to reach at
the end of the next step: it pushes dynamic bodies and is never pushed, as
an elevator or a scripted platform.

### Lacunarity

The factor from the frequency of an [octave](#octave) of a [noise](#noise) to
that of the next: at 2, each octave has shapes half the size.

### Layer mesher

The code that a module gives to nVoxel.Renderer to draw what it keeps in the cells of a
chunk beside their blocks, such as fluids. It is called once per chunk, where a
[mesher](#mesher) is called per block. See [the meshing of
chunks](chunk-meshing.md#a-mesher-per-layer).

### Lazy reference

A reference to a persistent entity by its [persistent id](#persistent-id), which
stays good while the entity is not in memory, and tells when it is not. nSave does
not load an entity because something refers to it. See [Reference a saved
entity](../guides/reference-a-saved-entity.md).

### Level

The classification of a module declared in its manifest: platform or
game. The core uses it only for load order and for the dependency rule.

### Lever

A control that the core grants to the module that holds the matching
reservation: the tick levers (pause, time scale, tick rate), the lever on
contexts, and the interception of stop requests. See [the core page](../../src/Core/README.md#reserved-phases-and-levers).

### Lifecycle

The ordered steps that a module goes through: discovery, loading,
registration, initialization, start, execution, stop, and release. See
[Lifecycle](architecture.md#lifecycle).

### Light channel

One of the two values of light that each block holds, from 0 (dark) to 15
(full): [sky light](#sky-light) or [block light](#block-light). See [voxel
lighting](voxel-lighting.md#two-channels-per-block).

### Light emission

The light that a block or a fluid emits, declared by the free property
`<LightEmission>` of its type, and changed by block state through variants. See
[voxel lighting](voxel-lighting.md#sources-and-filters).

### Light filter

The levels that a block or a fluid takes from the light that crosses it, on top of the
level lost at each block, declared by the free property `<LightFilter>`;
with color, each component on its own. See [voxel
lighting](voxel-lighting.md#sources-and-filters).

### Light focus

A point of interest of nLighting, such as the camera of a client: when the
[propagation budget](#propagation-budget) does not cover a change in one
tick, the chunks nearest the points of interest are lit first. See [voxel
lighting](voxel-lighting.md#a-budget-per-tick).

### Light layer

What a module keeps beside the blocks and that emits or filters light, such as
the fluids of nFluid, added to nLighting as one kind per cell. See [voxel
lighting](voxel-lighting.md#what-is-beside-the-blocks).

### Listener

The ears of the player in nAudio: one per client, claimed and moved at every
tick by the module that owns the camera. Every position is heard relative to
it. See [the voices of nAudio](audio-voices.md#the-listener).

### Listen server

An integrated server open to the network: the player who hosts the game
plays through the memory transport, and other players join over UDP. See
[the nNetwork module sheet](../../src/nNetwork/README.md#opening-to-the-network).

### Loading task

A share of the work that a world session waits for before it is active,
such as reading a save or meshing the chunks around the player: a module adds
it when the session starts, with a name, a weight, and a progress. See [the
nContext module sheet](../../src/nContext/README.md#loading-tasks).

### Lock file

`project.nobara.lock`, which records every module of a game with the version
it resolved to. See [its reference](../reference/formats/project-nobara-lock.md).

### Loop callback

Code that a loop phase runs, marked with the `[LoopCallback]` attribute. It is
never `async`. See [NOB301](../reference/analyzers.md#nob301).

### Loop access

The data that code on the loop thread, such as a tick system, declares it
reads and writes, checked in development mode while the code runs. See [the
core page](../../src/Core/README.md#declared-accesses).

### Loop thread

The thread that runs the loop of a context. There is one per context: the
main thread of the process for the main context, and a second thread, owned
by the core, for the server context of an integrated server.

### Manifest

A file that declares what a unit contains. A module manifest declares its
name, version, level, side, dependencies, conflicts, reservations, and
configuration keys. A distribution manifest is compiled from the project
file and the engine file of a distribution.

### Material

A resource of type `Material` that says how a surface is drawn: a
[shader](#shader) and its [variant](#shader-variant), the textures and
parameters it gives to the shader, and a render mode (opaque, cutout, or
transparent). See [the `Material` reference](../reference/formats/material.md).

### Material slot

A part of a [mesh](#mesh) drawn with one material, named after the material
of the glTF file. The `Mesh` resource gives a material to each slot. See [the
`Mesh` reference](../reference/formats/mesh.md#material-slots).

### Medium

What fills a place and acts on what moves through it, such as water: a
density, a drag, and a current. Modules describe it to nPhysics as providers
of medium, and nPhysics applies its [buoyancy](#buoyancy) and its drag. See
[the physics of nPhysics](physics.md#bodies-in-a-medium).

### Memory transport

The [transport](#transport) named `memory`, from the extension
nNetwork.MemoryTransport, that carries packets between a client and the
integrated server it hosts in one process, through queues in memory and the
[process bridge](#process-bridge), with no socket nor encryption. See [the
nNetwork module sheet](../../src/nNetwork/README.md#transport-in-memory).

### Mesh

A resource of type `Mesh` that wraps a glTF binary file: static triangles in
one vertex buffer and one index buffer, split in [material
slots](#material-slot). See [the `Mesh` reference](../reference/formats/mesh.md).

### Mesher

The code that turns the blocks of one shape into chunk geometry. nVoxel.Renderer
meshes cubes and models; a module that adds a shape registers its mesher. See
[the meshing of chunks](chunk-meshing.md#a-mesher-per-shape).

### Multi-draw indirect

One draw command that runs many draws whose arguments (index count, first
index, base vertex, instance) are read from a GPU buffer, which a compute
shader may write. Chunk geometry is drawn with one per category of faces. See
[GPU-driven chunk geometry](chunk-geometry.md#shared-buffers-and-indirect-draws).

### Module

A unit of the engine with a name, a version, a level, and declared
dependencies. A distribution is an assembly of modules. See
[Modules](architecture.md#modules).

### Module configuration

The `<ModuleConfig>` block of the engine file that targets one module, given
to that module in the generic representation for configuration that does not
fit in configuration keys.

### Module entry

The class of a module that implements `IModule`, named by the `[assembly:
ModuleEntry]` attribute and instantiated once per context.

### Module map

The file `obj/nobara/modules.props`, which associates module identifiers with
local projects; `nobara generate` writes it. [Nobara.Sdk](#nobarasdk) turns a
dependency into a project reference when the map names a project for it. See [the SDK
page](../../tools/Nobara.Sdk/README.md#local-modules).

### Module presentation

What a module declares about itself for a screen that lists modules: display
name, description, logo, banner, authors, license, and links. The logo is a
square image, the banner a wide one. It can be read when the module does not
run. See [the `<About>` element](../reference/formats/module-nobara.md#about).

### Module source

Where the core finds the modules of a distribution: one assembly per module in
the `system/` and `game/` folders, or, on platforms without dynamic loading,
modules compiled into the executable.

### Movement authority

The one module that writes the positions of simulated entities and the
transforms of grids: nPhysics. Other modules move a body through its
commands, and a grid only through the module that reserves
`voxel.grid.transform`. See [the physics of nPhysics](physics.md#the-movement-authority).

### Movement intent

The component `MovementIntent` of a character: the horizontal velocity it
wants, relative to the ground it stands on, and the speed of a jump. Any
module writes it at the stage `Intents`, from the input of a player or the
decisions of a mob; the [character controller](#character-controller)
follows it. In the mode [full velocity](#full-velocity), it gives the whole
velocity instead.

### Movement memory

The 32 bits of a [movement intent](#movement-intent) in which the movement
rules of a game keep what they need at the next tick. nPhysics gives them no
meaning; the [prediction](#prediction) restores them before a replay.

### nAudio

The audio module: the resource types `Sound` and `Bus`, the tree of buses,
the decoding of sounds on the client, and their playback through the
neutral API of its backends: voices, the listener, emitters, and emission
processors. See [its module sheet](../../src/nAudio/README.md).

### nBlocks

The platform module of the block registry: the resource type `Block`, the
block types, their states and tags, the air, and the block hooks. See [its
module sheet](../../src/nBlocks/README.md).

### nContext

The platform module that drives the states of the application: it keeps the
state stack of each context, applies the transitions at the start of a frame,
hands stop requests to the active state, and runs the world sessions. See [its module
sheet](../../src/nContext/README.md).

### nDebug

The platform module of the debug user interface, on the client: Dear ImGui
drawn by [nRenderer](#nrenderer) over the frame, fed by the input layer of
highest priority, with the [debug windows](#debug-window) of the modules, the
window of the [profiler](#profiler), and the window of the settings. See [its
module sheet](../../src/nDebug/README.md).

### nEntity

The platform module of the entity component system: one
[entity world](#entity-world) per dimension, component types,
[entity systems](#entity-system), change detection, and the hierarchy of
entities. See [its module sheet](../../src/nEntity/README.md).

### nEvent

The platform module that supplies the event bus of each context: typed events,
priorities, cancellation, synchronous and deferred delivery, and removable
handlers. See [its module sheet](../../src/nEvent/README.md).

### nFluid

The module of the [fluids](#fluid) and of the [fluid layer](#fluid-layer). See [the
nFluid module sheet](../../src/nFluid/README.md).

### nFrames

The platform module of the window, on the client: the neutral API of the
window, its display modes and events, the raw input events, and the
registry of window backends. See [its module
sheet](../../src/nFrames/README.md).

### nGame

The platform module that owns the simulation tick and game time. It splits
the simulation phase into stages, runs the tick systems in a deterministic
order, keeps pause, time scale, tick rate, and dimension clocks, and runs the
scheduler. See [its module sheet](../../src/nGame/README.md).

### nGraphics

The platform module of the [RHI](#rhi), on the client: the neutral API of the
GPU, its capabilities, the [graphics device](#graphics-device), and the
registry of graphics backends. See [its module sheet](../../src/nGraphics/README.md).

### nInput

The platform module of input, on the client: the resource types
`InputAction` and `InputMap`, the evaluation of the actions from the raw
input of [nFrames](#nframes), the stack of input layers, text input, the mode
of the mouse, the sampling at the fixed tick, and the bindings of the player.
See [its module sheet](../../src/nInput/README.md).

### nItems

The platform module of the item registry: the resource type `Item`, the item
types and their tags, the types of item components, and the usage service
of items, with their handlers and prolonged uses. See [its module
sheet](../../src/nItems/README.md).

### nLighting

The platform module that computes the light of voxel grids: the sky and
block channels of each block, the sources and filters of the blocks, their
propagation within a budget per tick, the light of the terrain around the
other grids, and the brightness query. See [its module
sheet](../../src/nLighting/README.md).

### nNetwork

The platform module of the network: the [transports](#transport), the
connections and their [handshake](#handshake), the [network
channels](#network-channel), the [typed messages](#typed-message), and their
serialization (bit packing, quantization, pooled buffers, and the source
generator that serializes the structs that modules mark). See [its module
sheet](../../src/nNetwork/README.md).

### Network channel

One of the channels between a client and a server, each with its own
guarantee: snapshots and inputs are unreliable and sequenced, chunks and
reliable messages are reliable and ordered, unreliable messages may be lost.
A channel never waits for another. See [the nNetwork module
sheet](../../src/nNetwork/README.md#channels).

### Network entity identifier

The identifier of a replicated entity on the network, `NetworkEntityId`: an
index and a generation chosen by the server, the same for every client, which
a client maps to its own copy of the entity. See [the nNetwork module
sheet](../../src/nNetwork/README.md#entity-replication).

### nPhysics

The physics module: the neutral physics API, the registry of physics
[backends](#backend), and the step of the [physics worlds](#physics-world).
It is the [movement authority](#movement-authority). See [its module
sheet](../../src/nPhysics/README.md).

### nRenderer

The platform module, on the client, that organizes the rendering of a frame
on top of [nGraphics](#ngraphics): the [render world](#render-world), the
[render graph](#render-graph) of a [view](#view), and [debug
drawing](#debug-drawing). It also defines the resource types `Shader`,
`Material`, `Mesh`, and `Texture`, and creates their GPU objects. See [its
module sheet](../../src/nRenderer/README.md).

### Nobara.Sdk

The MSBuild SDK that reads the manifest of a module and generates its version
and its references. See [the SDK page](../../tools/Nobara.Sdk/README.md).

### Noise

A value that varies smoothly with the position and depends only on it, on
settings, and on a [seed](#generation-seed). World generation makes relief,
climates, and caves from it. nWorld provides Perlin, simplex, and value noises.
See [the nWorld module sheet](../../src/nWorld/README.md#noises).

### nWorld

The framework of [world generation](#deterministic-generation): functions,
random draws, and [noises](#noise) that give the same bits on every machine, and
the resources of [generators](#generator) and [biomes](#biome). It brings each
chunk through the [generation stages](#generation-stage) that a generator module
writes. See [the nWorld module
sheet](../../src/nWorld/README.md).

### Object identifier

The identifier of a defined object, derived from its type, namespace, and
name: `block:example.blocks.dirt`. See [the `.nof` reference](../reference/formats/nof.md#identifiers).

### Occlusion culling

Leaving out what other geometry hides from the camera, before drawing it.
For chunk geometry, it combines the [depth pyramid](#depth-pyramid) of the
previous frame and the [visibility graph](#visibility-graph); [UNGP](#ungp)
turns both on or off with `IUngp.OcclusionCulling`. See [GPU-driven chunk
geometry](chunk-geometry.md#occlusion-culling).

### Octave

One of the layers added together to make a [noise](#noise). Each is finer than
the one before, by the [lacunarity](#lacunarity), and weaker, by the
[persistence](#persistence).

### Offline mode

How a server with no authentication module identifies players: it takes the
name the client declares and derives the UUID of the [player
identity](#player-identity) from it. Anyone may take any name, so it is for
development, tests, and local networks. See [the nNetwork module
sheet](../../src/nNetwork/README.md#authentication).

### Open to the network

Said of a server that listens on a transport that reaches other processes,
such as UDP, and not only in process. Its game time no longer pauses. See
[the nNetwork module sheet](../../src/nNetwork/README.md#opening-to-the-network).

### Optional component

A component of a definition marked `optional="true"`: it is ignored, without
a message, when the module that registers it is declared by the distribution
but not active, and an error otherwise. See [the `Entity`
reference](../reference/formats/entity.md#optional-components).

### Optional dependency

A dependency on a module that the dependent module can work without. When
the target is active, it loads before the dependent module.

### Orphan section

What a module absent from the context wrote in a save, such as the value of
a component, a section, a dense channel, or block data: nSave keeps it as it
was read and writes it again byte for byte, so that adding the module back
finds it intact. See [the save
records](../reference/formats/save-records.md#absent-modules).

### Override

A resource marked `override="true"` that changes the resource with the same
identifier, with simple fields and queries. See [the `.nof`
reference](../reference/formats/nof.md#overrides).

### Parent link

The component of a child entity that names its parent, its depth in the
hierarchy, and what happens to it when the parent is destroyed. The child is
placed relative to its parent, and its world transform follows. See [the
nEntity module sheet](../../src/nEntity/README.md#hierarchy).

### Pause block

A hold that keeps the simulation of a context from pausing until it is
disposed, taken with `IGameTime.BlockPause`, such as by a server open to the
network. See [the nGame module sheet](../../src/nGame/README.md).

### Persistence

The factor from the amplitude of an [octave](#octave) of a [noise](#noise) to
that of the next: at 0.5, each octave counts half as much.

### Persistent component

A component that a module marks with nSave, with a converter to its protobuf
message, so that a save keeps it. An entity that holds one is persistent and
saved; the others are not. See [Make a component
persistent](../guides/make-a-component-persistent.md).

### Persistent emitter

A sound that a place or an object of the world keeps playing, in a loop or at
random intervals, such as a machine or a waterfall: created once, changed
while it lives, suspended and resumed with what holds it. See [the module
sheet of nAudio](../../src/nAudio/README.md#emitters).

### Persistent id

The identifier of a persistent entity in a save: a 64-bit number from a
counter of the world, never 0 and never given twice. References between
entities are saved by persistent id, since an entity identifier changes from
one session to the next. See [the nSave module
sheet](../../src/nSave/README.md#persistent-ids).

### Phase

A named part of the loop of a context, such as input, simulation, or
rendering, declared by the distribution in `engine.nobara`. Modules subscribe
handlers to the phases they need.

### Physics region

An island of active chunks of a dimension that nPhysics simulates in a
[physics world](#physics-world) of its own, around an origin near its center.
Regions follow the active area tickets of the terrain, merge when they share
a chunk, and split again once far enough apart.

### Physics query

A question asked of the physics of a dimension: what a ray meets, what a
shape meets as it moves (a sweep), or what a shape overlaps. It meets the
blocks of every grid, which nPhysics tests itself, the bodies of every
region, and reports a chunk that is not loaded as such. See [the physics of
nPhysics](physics.md#queries).

### Physics world

One simulation of a physics [backend](#backend), with an origin at the
corner of a chunk: positions in it are offsets from that origin, so that no
absolute coordinate in single precision reaches the backend. Physics worlds
share nothing, and nPhysics keeps one for each
[physics region](#physics-region) that has bodies.

### Pipeline state

Everything fixed about a draw or a dispatch, gathered in one immutable
object: the shaders, the vertex layout, the resource layouts, and the
rasterizer, depth, and blend states. A pipeline is created once and bound by
a [command buffer](#command-buffer). See [the nGraphics module
sheet](../../src/nGraphics/README.md#pipelines-and-resource-sets).

### Placeholder block

`block:nobara.placeholder`, an opaque cube that stands for a block that no module
of the context defines, such as one that a saved world holds and whose module was
removed. The cell keeps the saved state, which a save writes again as long as
the placeholder is not broken or replaced; clients receive the placeholder
alone. See [the nSave module sheet](../../src/nSave/README.md#absent-modules).

### Placeholder item

`item:nobara.placeholder`, which stands for an item that no module of the context
defines. A stack of it keeps the identifier, the quantity, and the components of
the stack it was saved as, and merges with no other. See [the nStorage module
sheet](../../src/nStorage/README.md#saved-stacks).

### Platform module

A module that provides a reusable foundation for other modules, such as
rendering, voxel storage, or physics. A platform module never depends on a
game module.

### Player identity

Who a player is, as the server authenticated them: a UUID, the same at each
connection and the key of the data kept for the player, and a name to show.
An authentication module gives it during the [handshake](#handshake); in
[offline mode](#offline-mode), the server derives it from the name the client
declares. See [the nNetwork module
sheet](../../src/nNetwork/README.md#authentication).

### Precise transform

The form of `WorldTransform` on the wire for the archetypes a module marks:
the position to 1/1024 of a block, as usual, and a rotation on three
components of 16 bits instead of 12, so that the far end of a large grid
does not shake. See [the nNetwork module
sheet](../../src/nNetwork/README.md#entity-replication).

### Predicted handler

A handler of the use of an item, registered with `predicted: true`, that a
client connected to a server runs at once, ahead of the server, while the
other handlers run on the server alone; on the server, every handler runs.
The handler that places a block item is one. See [the nItems module
sheet](../../src/nItems/README.md#predicted-handlers).

### Prediction

On a client, moving the entity of the local player from its inputs at once,
with the same rules and the same [character
controller](#character-controller) as the server, instead of waiting a round
trip for the server to move it. The client keeps what it predicted for each
tick, to compare with the states of the server. See [Make a player
controller predictable](../guides/make-a-player-controller-predictable.md).

### Pregenerated area

Chunks of a saved world that nWorld generates before a player goes there, by default while no
player is connected, such as the surroundings of the spawn. See [Generate an area
before anyone goes there](../guides/pregenerate-an-area.md).

### Process bridge

The one object that the contexts of a process share, such as a client and
the integrated server it hosts, for an in-memory transport between them. The
core creates it on first use and gives it to the module that reserves
`core.bridge` alone. See [the core module
sheet](../../src/Core/README.md#process-bridge).

### Profiler

The part of the core that measures, for each context, module, phase, and
job, the time spent, the managed memory allocated, and the pauses of the
garbage collector. Any module may read it, turn it on, and reset it; the
executable of a game turns it on with `--profile`. See [the core
page](../../src/Core/README.md#profiler).

### Prolonged use

A use of an item that lasts, such as eating or drawing a bow, started by a
handler and timed by nItems on the dimension clock of its actor: the pause
and a frozen dimension suspend it. An actor has one at a time. See [the
nItems module sheet](../../src/nItems/README.md#prolonged-uses).

### Propagation budget

The number of operations that the propagation of nLighting may do in one
tick, set by the key `lighting.operationsPerTick`. A larger change takes a
few ticks, nearest the [light focuses](#light-focus) first. See [voxel
lighting](voxel-lighting.md#a-budget-per-tick).

### Propagation queue

A queue of blocks whose light spreads to their neighbors (addition) or goes
away from them (removal). nLighting corrects the light after a change with
these two queues instead of computing it again. See [voxel
lighting](voxel-lighting.md#spreading-by-queues).

### Protected namespace

A namespace that the distribution protects: a module loaded dynamically,
such as a mod, can neither define nor override a resource in it.

### Proto-chunk

A chunk that goes through the [generation stages](#generation-stage) outside the
world, where only the stages see it. It enters the world after the last stage;
one that is only read by its neighbors never does. See [the nWorld module
sheet](../../src/nWorld/README.md#generation-of-a-chunk).

### Provisional change

A block that a client connected to a server shows at once, before the server
has answered its [block request](#block-request): written in the chunk, so
that reads, meshes, and collisions see it, while nVoxel keeps the state the
server sent under it. Once the request is settled, the cell shows the state
of the server, which is the same when the server accepted it. See [the nVoxel
module sheet](../../src/nVoxel/README.md#provisional-changes).

### Provisional layer

What the [inventory requests](#inventory-request) without an answer change on
top of the content that the server sent. A client takes it off when the
server sends something, and runs those that still wait again. See [the
nStorage module sheet](../../src/nStorage/README.md#requests-of-a-client).

### Qualified property

A free property prefixed by the short name of a module, such as
`Motion.Weight`, which replaces the plain property for that module only.

### Quantization

Writing a value as a whole number of steps between two bounds instead of in
full, which takes fewer bits for a known error: a speed from -20 to 20 to
1/20 takes 10 bits instead of 32. See [the nNetwork module
sheet](../../src/nNetwork/README.md#wire-format).

### Raw input event

A key, mouse button, mouse movement, wheel movement, or typed text, as the
window backend received it, before any interpretation. [nFrames](#nframes)
hands the raw input events of each frame to the input module. See [its
module sheet](../../src/nFrames/README.md#raw-input).

### Real voice

A [voice](#voice) that holds a voice of the audio device and is heard. The
device mixes a limited number of them; nAudio gives them to the voices that
matter most at each frame.

### Reconciliation

What a client does when the state the server computed for a tick differs
from what it [predicted](#prediction) past a tolerance: it puts its player
back in the state of the server and replays, within the same tick, the inputs
the server has not confirmed yet. Taking a state with no prediction to
compare, when the prediction starts or after a jump of the clock, is a
[resynchronization](#resynchronization). See [the nPhysics module
sheet](../../src/nPhysics/README.md#prediction-of-the-player).

### Region

A cube of chunks of one grid whose blobs share an indexed container, one slot
per chunk, so that chunks read together are stored together. See [the nSave
module sheet](../../src/nSave/README.md#nsavedisk).

### Reload handler

The code that the module that defines a resource type registers to apply
reloaded resources of that type, or to refuse what needs a restart. See [the
core page](../../src/Core/README.md#reloading-resources).

### Remesh

Building the geometry of a chunk again, in a background job, after its blocks
changed or it loaded. A chunk is remeshed at most once per frame. See [the
meshing of chunks](chunk-meshing.md#copy-then-result).

### Render graph

The [render passes](#render-pass) of a frame and the resources they read and
write, declared by a [render pipeline](#render-pipeline) for a
[view](#view). nRenderer removes the passes whose result nothing uses,
creates the [transient resources](#transient-resource), and inserts barriers.
See [the frames of the renderer](render-frames.md#why-a-render-graph).

### Render pass

One step of a [render graph](#render-graph): a raster pass, which draws to
the attachments it declares, or a compute pass. For a raster pass, nRenderer
begins and ends the render pass of the [command buffer](#command-buffer)
around its draws. See [the nRenderer module sheet](../../src/nRenderer/README.md#render-graph).

### Render pipeline

The code that decides what a frame looks like: it declares the [render
passes](#render-pass) of the [render graph](#render-graph) of a
[view](#view). A module registers it with nRenderer; modules that draw never
depend on one. [UNGP](#ungp) is the pipeline of the engine. Not to be
confused with a [pipeline state](#pipeline-state). See [the nRenderer module
sheet](../../src/nRenderer/README.md#pipelines) and [the render
pipelines](render-pipelines.md).

### Render resolution

The size in pixels at which a [render pipeline](#render-pipeline) draws the
scene of a [view](#view): a fraction of its viewport, the render scale. The
pipeline scales the image to the viewport at the end of the frame. See [the
render pipelines](render-pipelines.md#why-the-render-resolution-is-apart-from-the-window).

### Render world

The copy of the scene that nRenderer draws from: objects made of a mesh,
materials, and a transform, kept from frame to frame and changed by
[extractors](#extractor). It keeps the last two states of each object to
interpolate between ticks. See [the nRenderer module sheet](../../src/nRenderer/README.md#render-world-and-extraction).

### Replicated object

An object outside the ECS, such as an inventory, a quest, or a group, that a
server sends through [nNetwork](#nnetwork) only to the connections
[subscribed](#subscription) to it: its state once, then its changes in
order, on a reliable channel. A client never changes it: it sends intents,
which the server validates and settles. See [Replicate an object outside the
ECS](../guides/replicate-an-object-outside-the-ecs.md).

### Request number

The number, never zero, that a client gives to a [block
request](#block-request) and to the [provisional
changes](#provisional-change) it shows for it, and to an intent on a
[replicated object](#replicated-object); the answer of the server names it,
and settles those changes or that intent. See [the nVoxel module
sheet](../../src/nVoxel/README.md#provisional-changes).

### Required dependency

A dependency without which a module cannot load. A missing required
dependency is always an error.

### Reservation

The declaration by a module that it holds an exclusive resource, identified
by an opaque name such as a main window. The core guarantees that each name
has a single holder.

### Reservoir

Cells of [fluid](#fluid) that give without emptying, such as an ocean, each marked
in the [fluid layer](#fluid-layer). See [fluids](fluids.md#reservoirs).

### Residue

An amount of a [fluid](#fluid) of the mode `Volume` too small to stay alone in a cell:
under 8 units out of 255. nFluid removes it, and counts it. See
[fluids](fluids.md#residue).

### Resource

An object or a file described in a `.nof` file, compiled into the assembly of
its module. See [the `.nof` reference](../reference/formats/nof.md).

### Resource barrier

A GPU command that moves one buffer or texture from a
[resource usage](#resource-usage) to another, so that later commands see what
earlier ones did. See [the nGraphics module sheet](../../src/nGraphics/README.md#barriers).

### Resource identifier

The identifier of a resource in the resource system: `type://Namespace/Name`,
as in `texture://Example/Textures/Dirt`.

### Resource plugin

A class of a `.Build` project that adds to the resource compiler what the
schema of a resource type cannot declare: validation, derived resources,
binary processing, and schema converters. See [the resource compiler
page](../../tools/Nobara.ResourceCompiler/README.md#plugins).

### Resource type

A kind of resource, such as `Block`, defined by a message of a `.proto`
schema marked with `(nobara.resource_type)`. See [the schema options
reference](../reference/formats/proto-options.md).

### Resource usage

How GPU commands use a buffer or a texture at a point of a frame: color target,
sampled texture, storage, vertex buffer, copy source, and so on. A
[resource barrier](#resource-barrier) moves a resource from one usage to
another.

### Resynchronization

A [reconciliation](#reconciliation) with no prediction of the confirmed
tick to compare: when a client starts predicting its player, or after its
clock jumped. The client takes the state of the server at once, without
[smoothing](#correction-smoothing), and replays the inputs since.

### Reverberation bus

An effect of nAudio that voices send part of their signal to, with neutral
parameters (decay, reflections, density, diffusion, gain) that a module
changes while the game runs. See [the voices of
nAudio](audio-voices.md#emission-processors).

### Reversed depth

A depth buffer where the near plane has depth 1 and the far plane depth 0.
With floating-point depth, it keeps precision over long distances. See [the
frames of the renderer](render-frames.md#why-positions-are-relative-to-the-camera).

### RHI

Rendering hardware interface: the layer that hides the graphics API behind a
neutral API modeled on the explicit APIs (immutable pipelines, command
buffers, bound resource sets). In Nobara it is [nGraphics](#ngraphics); see
[the rendering layers](rendering-layers.md).

### Save cache

Where nSave keeps the chunks and the players that changed and left memory since
the last save point, and the chunks that were generated since. They are read again from it, the next point commits it, and
a crash before that drops it. See [the nSave module
sheet](../../src/nSave/README.md#loading).

### Save participant

What a module registers with nSave to save data that is neither a component nor
in a chunk: one section for the world, per dimension, or per player. See [Write
a save participant](../guides/write-a-save-participant.md).

### Save point

The state of a world at one tick, committed as a whole by nSave when the game
asks for it: a world opened again is the one of its last save point. See [Save a
world from a game module](../guides/save-a-world-from-a-game-module.md).

### Scancode

The physical position of a key on the keyboard, whatever character the
layout gives it. Bindings use scancodes; the name shown to the player follows
the layout.

### Scenario

An automated check of a game: builds to check, then processes of its built
targets to start, with what their output and their measures must show.
`nobara test` runs the scenarios of the folder `scenarios/` of a game. See
[the `scenario.nobara` reference](../reference/formats/scenario-nobara.md).

### Scheduled task

Code that the scheduler of nGame runs later: at a tick of a dimension clock,
after a delay, periodically, or after real time. Tasks are not saved. See
[the nGame module sheet](../../src/nGame/README.md#scheduler).

### Segment

A unit of fixed size of a container. A blob occupies whole consecutive
segments, and is always written to free ones, never over the version that is
committed. See [the container format](../reference/formats/save-container.md).

### Serializable struct

A partial struct marked `[NetSerializable]`, whose fields the source
generator of nNetwork writes and reads, in full or as a difference from a
baseline. See [Make a type serializable](../guides/make-a-type-serializable.md).

### Session index table

A list of identifiers, such as the block states or the items, that the
server sends during the [handshake](#handshake), so that both sides name each
entry by its index for the rest of the session. The client maps the indices
of the server to its own. Indices are never saved. See [the nNetwork module
sheet](../../src/nNetwork/README.md#session-index-tables).

### Session lock

The file `session.lock` that nSave.Disk holds open without sharing while a
world is open, so that no other process opens it. The system releases it
when the process ends. See [the nSave module
sheet](../../src/nSave/README.md#session-lock).

### Service

An object that a module publishes in the service registry of a context, under
a type, for the modules that depend on it.

### Service registry

The part of the core that maps a service type to the instance published by a
module and enforces that callers only obtain services of their declared
dependencies. There is one per context.

### Settings file

The file `config/settings.xml` in the data folders, where the core keeps the
values of `user` configuration keys that the player chose. See [the core
page](../../src/Core/README.md#configuration-keys).

### Settings fingerprint

The SHA-256 of the [generation settings](#generation-settings) of a dimension,
the same whatever the order in which the modules load. A saved world compares it
with that of the session to tell the game that new chunks will not match those
that it holds. See [the nWorld module sheet](../../src/nWorld/README.md#saved-worlds).

### Shader

A resource of type `Shader`: GLSL sources, one per stage, compiled to
[SPIR-V](#spir-v) for a [shader target](#shader-target) when the module is
built, with its variants and the textures, parameters, and buffers it reads.
Distinct from the shader object of nGraphics, one stage of one variant on the
GPU. See [the `Shader` reference](../reference/formats/shader.md).

### Shader target

The graphics API that a SPIR-V module of a [shader](#shader) is compiled for.
The GLSL source is the same for every target. The build embeds the modules
for OpenGL. See [the `Shader`
reference](../reference/formats/shader.md#targets).

### Shader variant

The sources of a [shader](#shader) compiled with more macros, such as
`ALPHA_CUTOUT`; a [material](#material) chooses one by name. See [the
`Shader` reference](../reference/formats/shader.md#variants).

### Side

Where a module runs: client, server, or both.

### Simulation radius

The radius, in chunks, of the part of an [area of
interest](#area-of-interest) that the server keeps running for a player,
with a vertical half-height; smaller than the [view radius](#view-radius).
See [the nNetwork module sheet](../../src/nNetwork/README.md#areas-of-interest).

### Snapshot

A message of a server to a client that holds the replicated entities to
create, update, and destroy at one tick, each update written as a difference
from a [baseline](#baseline) the client acknowledged. Snapshots travel on an
unreliable channel; a lost one is replaced by the next. See [the nNetwork
module sheet](../../src/nNetwork/README.md#entity-replication).

### Sky light

The light channel that tells how much a block is exposed to the sky, from 0
to 15: 15 above the highest opaque block of its column, or above the highest
cell of a [light layer](#light-layer) that filters it, and spread from there
under it. It does not follow the time of day. See [voxel
lighting](voxel-lighting.md#the-sky).

### Slot

A place for one blob in a group of the storage contract: a number in an
indexed group, a name in a named group. See [the nSave module
sheet](../../src/nSave/README.md#the-storage-contract).

### Small grid

A [grid body](#grid-body) with few blocks, whose shape is a compound of the
collision boxes of its blocks instead of its [voxel shape](#voxel-shape),
built again at each change: many small grids then cost little. See [the Motion
module sheet](../../src/Motion/README.md#grid-bodies).

### Smooth lighting

The light of each corner of a face of a cube, averaged from the cells around
the corner instead of taken from the one cell in front of the face, so that
light fades across faces instead of in steps. See [the meshing of
chunks](chunk-meshing.md#smooth-light).

### Sound anchor

What a sound or a [persistent emitter](#persistent-emitter) of nAudio
follows, such as an entity or a moving grid: an object that gives its
transform in the world while it exists. A sound attached to it stops when it
is gone.

### Sound event

What plays when a module asks for a sound: a resource of type `Sound`, such
as `sound:example.sounds.step`, which groups [variants](#variant) and their
settings (volume, pitch, bus, spatial settings, loop, streaming, priority,
limit of instances). See [the `Sound` reference](../reference/formats/sound.md).

### Source

A cell from which a [fluid](#fluid) of the mode `Levels` runs, marked in the [fluid
layer](#fluid-layer). It becomes an ordinary cell when fluid is taken from it. See
[fluids](fluids.md#the-rule).

### SPIR-V

The binary format of the shaders that nGraphics loads. Shaders are written in
GLSL and compiled to SPIR-V ahead of time; the OpenGL backend loads it
through OpenGL 4.6. See [the nGraphics module sheet](../../src/nGraphics/README.md#shaders).

### Stage

A milestone of the simulation tick that orders the tick systems joined to
it: `Intents`, `Schedule`, `World`, `Entities`, `Physics`, `Late`, and the
stages that modules or the distribution insert. A stage holds no code. See
[the nGame module sheet](../../src/nGame/README.md#stages).

### Start-up point

`Engine.Run`, which every `main()` of a game calls: it loads the engine,
runs the loop of the main context, and returns the exit code of the
process.

### State

A step of the path of the application, such as a main menu, a loading screen,
the game, or a pause menu: a class that a module provides, declares in its
manifest under an identifier such as `state:example.menu`, and registers with
nContext. Not to be confused with the state of a module, its data, or with a
[block state](#block-state). See [the
nContext module sheet](../../src/nContext/README.md#states).

### State stack

The states of a context in a stack: the state at the top is the active state,
and the states below it are suspended or keep running. Transitions push, pop,
or replace states at the start of a frame, and the context stops when the
stack becomes empty. See [the nContext module
sheet](../../src/nContext/README.md#the-stack).

### Stop request

A request to stop a context that comes from outside the game: Ctrl+C, the
host of the engine, or the player closing the window, which a module
relays. The module that intercepts stop requests receives it instead, and
nContext hands it to the active state. See [the core
page](../../src/Core/README.md#reserved-phases-and-levers).

### Storage batch

Writes and deletions of a world kept apart from its committed data until they
are committed, all at once, or abandoned. See [the nSave module
sheet](../../src/nSave/README.md#the-storage-contract).

### Storage contract

What nSave asks of a storage backend: worlds of blobs under keys, batches
committed atomically, failures with named reasons, and nothing about the game
or about files. See [the nSave module
sheet](../../src/nSave/README.md#the-storage-contract).

### Streaming

Decoding a sound in blocks while it plays, in background jobs, instead of
decoding it whole when it loads; for music and long ambiences. See
[the nAudio module sheet](../../src/nAudio/README.md#decoding).

### Structure

A building that generation places, larger than a [chunk](#chunk) or not, such as a ruin
or a village: a resource that says how far apart, at which height, in which
[biomes](#biome), and of which [templates](#structure-template) it is made. It is decided
whole before any of its chunks is generated. See [the `Structure`
resource](../reference/formats/structure.md).

### Structure marker

A cell of a [structure template](#structure-template) that code finishes, such as a chest
to fill: a name that a module handles, once, when the chunk is generated. See [the nWorld
module sheet](../../src/nWorld/README.md#markers).

### Structure template

A box of blocks with their data, in a `.nbst` file, that a [structure](#structure) places in
any of the four directions. A cell may leave the world as it is, which is not the same as
air. See [its format](../reference/formats/structure-template.md).

### Subscription

The link between a [replicated object](#replicated-object) and a connection
that receives it, held by the server through a handle that a module
disposes; it also ends when the connection closes or the object goes. A
connection may hold several on the same object, and receives a single state.

### Support grid

The grid a character stands on. The
[character controller](#character-controller) makes the character a child of
the grid entity, through a [parent link](#parent-link), so that it moves and
turns with the grid, and resolves its collisions in the frame of the grid. It
changes the support grid when the ground belongs to another grid, and takes
it away a few steps after the character leaves the ground, later when
the grid is tilted and its cells are still close.

### Surface cell

A cell of a [grid body](#grid-body) that the voxels of the terrain or of
another grid can touch: a block with an open side. The collision of the
grid with other voxels tests these cells only, by their collision boxes or
by their corners. See [the nPhysics module
sheet](../../src/nPhysics/README.md#voxel-collision-of-grid-bodies).

### Swapchain

The images shown in the window: the back buffer that a render pass draws to,
presented at the end of each frame. The [graphics device](#graphics-device)
creates it again when the window changes size or gets its surface back. See
[the nGraphics module sheet](../../src/nGraphics/README.md#swapchain).

### Synchronization point

The queue of each context whose callbacks run on its loop thread at the start
of each frame. Code on another thread hands its results to the loop through
it.

### System

Logic that runs on entities with certain components during a tick. Every
system of the entity component system is an [entity system](#entity-system),
and so a tick system.

### Tag

A named group of objects of one registry, such as `#example.wood`, to which
several modules may add members. See [the `.nof` reference](../reference/formats/nof.md#tags).

### Terrain light sample

The light of the terrain around a grid that is not the terrain, such as a
ship, read at the center and the eight corners of the grid. The renderer
scales the light of the grid by it, so that a ship that enters a cave grows
darker, while each grid keeps its own light. See [voxel
lighting](voxel-lighting.md#grids).

### Test capability

A name that a [scenario](#scenario), one of its processes, or one of its
budgets needs from the machine that runs it, such as `gpu`.
`nobara test --without` skips what needs a capability that the machine
lacks. See [the `scenario.nobara`
reference](../reference/formats/scenario-nobara.md#root-element).

### Text focus

The input layer that receives typed text, such as a chat field: while a
layer has it, the keyboard reaches no layer below it and triggers no input
action. See [the nInput module sheet](../../src/nInput/README.md#text-input).

### Texture array

A GPU texture made of layers of the same size, read by layer in the shader.
nRenderer places each texture resource in the array of its size and
settings, one layer per texture, instead of an atlas, so mip levels never
blend two textures; a texture is located by its array and its layer. See
[the `Texture` reference](../reference/formats/texture.md#texture-arrays).

### Tick

One step of the fixed-rate simulation. The core runs ticks with an
accumulator; [nGame](#ngame) runs the stages and tick systems inside each
tick. Ticks are numbered from 1 in each context.

### Tick system

Code that runs once per simulation tick, in a stage, registered with nGame
under a qualified name, with its constraints and its declared accesses. All
the code of the tick is made of tick systems. See [the nGame module
sheet](../../src/nGame/README.md#tick-systems).

### Tonemapping

The conversion of the [HDR](#hdr) colors of a scene to the range of the
target, at the end of a frame. The tonemapper of [UNGP](#ungp) keeps
ordinary colors and compresses bright ones toward white without cutting
them. See [the render pipelines](render-pipelines.md#why-this-tonemapping).

### Transient resource

A texture or a buffer of a [render graph](#render-graph) that lives during
one frame only. The graph creates it, and shares one GPU object between
transient resources that no pass uses at the same time. See [the nRenderer
module sheet](../../src/nRenderer/README.md#render-graph).

### Transport

The way packets travel between a client and a server, behind one interface of
[nNetwork](#nnetwork): UDP on LiteNetLib in nNetwork itself, memory or a relay
in a transport extension. A server may listen with several transports at
once. See [the nNetwork module sheet](../../src/nNetwork/README.md#transports).

### Turning icon

An [item icon](#item-icon) that one module owns and turns around the vertical
axis, such as the one of the selected slot of an inventory: nItems.Renderer
draws it again when its angle changes. See [the nItems module
sheet](../../src/nItems/README.md#turning-icons).

### Typed message

A [serializable struct](#serializable-struct) that a module declares to
[nNetwork](#nnetwork) with a name, a [network channel](#network-channel),
and a direction, then sends to a connection and receives in a handler. A
server checks its size and its rate before decoding it. See [Send a message
between client and server](../guides/send-a-message.md).

### UNGP

The Universal Nobara Graphics Pipeline: the [render
pipeline](#render-pipeline) of the engine, meant to run everywhere. It culls
chunk geometry on the GPU and draws the scene in [HDR](#hdr) at a render
resolution apart from the window, transparent geometry last, with passes
that can be turned off. See [the UNGP module
sheet](../../src/UNGP/README.md).

### Unique identity

A number that a server gives to one item, such as a rare sword, from a
counter of its world distinct from the persistent ids of entities, to trace
it and tell duplicates apart. An item with a unique identity is alone in its
[stack](#item-stack). See [the nStorage module
sheet](../../src/nStorage/README.md#unique-identities).

### Variant

One file of a [sound event](#sound-event), with its weight in the draw and
its own volume and pitch factors. The event draws one variant each time it
plays; the same seed draws the same variant.

### Virtual voice

A [voice](#voice) that has no voice of the audio device: it goes on in time
without being heard, and becomes a [real voice](#real-voice) again when it
matters enough. See [the voices of nAudio](audio-voices.md#real-and-virtual-voices).

### Visibility filter

A function that a module adds on a server to hide replicated entities from
some clients, even inside their [area of interest](#area-of-interest), such
as an invisible player. See [the nNetwork module
sheet](../../src/nNetwork/README.md#entity-replication).

### Visibility graph

The search, from the chunk of the camera, across the faces of chunks: it
crosses a chunk section only between two faces that the section connects,
and never turns back toward the camera. Sections it does not reach are hidden
behind sections that block the view, and are not sent to the GPU. See
[GPU-driven chunk geometry](chunk-geometry.md#occlusion-culling).

### Video mode

A resolution in pixels and a refresh rate that a monitor can show. Exclusive
full screen uses one of the video modes of its monitor.

### View

What nRenderer draws a frame of: a camera, a target (the screen or a
texture), a viewport in that target, and the [render
pipeline](#render-pipeline) that draws it. See [the nRenderer module
sheet](../../src/nRenderer/README.md#views-and-cameras).

### View radius

The radius, in chunks, of the part of an [area of
interest](#area-of-interest) that the server sends to a client, with a
vertical half-height. A loaded server may cap it for a while. See [the
nNetwork module sheet](../../src/nNetwork/README.md#areas-of-interest).

### Voice

One play of a [sound event](#sound-event) in nAudio, from its start to its
end: real when the audio device mixes it, virtual otherwise. A
`SoundInstance` is the handle of one voice.

### Voxel shape

The shape of the body of a grid made of the voxels of that grid: the
collision boxes of its blocks, read where nVoxel keeps them, around the
center of the body. It collides with other bodies, and with the voxels of
the terrain and of other grids once its grid has a voxel collision, through
its [surface cells](#surface-cell). See [the nPhysics module
sheet](../../src/nPhysics/README.md#shapes).

### Window

The surface of the operating system where the game shows its frames and
receives input. [nFrames](#nframes) creates one window per client, through a
[backend](#backend).

### Worker thread

A thread of the pool that the core creates for the job system, shared by
every context of a process. There is about one per processor, minus the loop
thread.

### World position

A position with the same precision everywhere in the world: whole chunk
coordinates on 32 bits and a position in the chunk, in blocks, in single
precision. The core provides it, with the [world transform](#world-transform),
to every module that places things in the world. See [the core module
sheet](../../src/Core/README.md#low-level-foundations).

### World session

The presence of a context in a world, from the entry to the exit. Modules
create their state tied to the world when it starts and free it when it
ends; a context chains several sessions without restarting its modules. See
[the nContext module sheet](../../src/nContext/README.md#world-sessions).

### World state counter

A count of the objects tied to a world that a module holds, such as chunks
or entities, which nContext reads in development mode once a world session
ended: a value other than 0 is an error of the module. See [the nContext
module sheet](../../src/nContext/README.md#world-state-left-behind).

### World transform

A [world position](#world-position), a rotation, and a scale: where
something is in the world. The core provides it to the modules that place
things in the world, such as entities and rendering.

### World UUID

The UUID that names a world for good, stored in its metadata. The server
sends it to clients in the handshake, so that a client tells worlds apart.
See [the save records](../reference/formats/save-records.md#worldrecord).
