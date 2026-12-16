# Grids that move

A grid is a set of voxels with a transform of its own: the terrain, a ship, a
lift, a block that fell off a cliff. nVoxel stores its blocks, nPhysics
writes its transform, and Motion decides that it moves. This page explains
how the three share the work. The modules are described in [the Motion module
sheet](../../src/Motion/README.md) and [the nPhysics module
sheet](../../src/nPhysics/README.md); terms are defined in [the
glossary](glossary.md).

## Who does what

| Module | Holds | Does |
| --- | --- | --- |
| nVoxel | the blocks of each grid, its entity, its transform component | places and breaks blocks, splits and merges grids, notifies every change |
| nPhysics | the bodies and their worlds | simulates, and alone writes the transform of a grid after each step |
| Motion | the mass of each grid body | makes a grid a body, follows its blocks, and gives the commands that move it |

Without Motion, grids stay still: nPhysics simulates only bodies, and no
module makes a grid one. Bodies and characters already collide with every
grid through the voxel layer of nPhysics, which reads the blocks where nVoxel
keeps them.

## A body made of blocks

When a module gives a grid to Motion, Motion counts its blocks: each weighs
the `Weight` of its type, and lies at the middle of its cell. From those
masses it computes the mass of the grid, its [center of
mass](glossary.md#center-of-mass), and its inertia, then makes the grid a
body of nPhysics.

- **Two points.** The transform of a grid is the origin of its blocks, which
  every module uses to find a block. A body turns about its center of mass.
  Motion keeps the second in the frame of the grid and gives it to nPhysics as
  the center of the body; nPhysics turns the pose of the body into the
  transform of the grid after each step.
- **Blocks that change.** Motion keeps sums of the masses and of their
  moments, and adjusts them from the notifications of nVoxel: placing or
  breaking a block costs that block alone, whatever the size of the grid.
  The sums are in double precision, so that ten thousand changes give what
  counting the blocks again would.
- **A center that moves.** Adding blocks on one side moves the center of
  mass. Motion gives the body a shape centered on the new point; nPhysics
  moves the body so that the grid stays where it is, and Motion gives the
  body the velocity that its new center had. Nothing jumps on the screen.

## Two shapes

A grid body collides through one of two shapes:

- **The voxel shape** of nPhysics: the collision boxes of its blocks, read in
  place while the world steps, with nothing to build when a block changes. It
  suits every grid, however large.
- **A compound of boxes**, for a [small grid](glossary.md#small-grid): the
  collision boxes of its few blocks, built again at each change. An explosion
  can throw hundreds of loose blocks; as small compounds, the backend handles
  them as ordinary bodies, and they sleep as soon as they rest.

A grid switches between the two with a margin: it becomes small at the
threshold, and stops being small at twice it, so that a grid that gains and
loses one block does not rebuild its shape each time.

## Dynamic and kinematic

A dynamic grid falls, is pushed, and carries what rests on it by friction. A
kinematic grid follows the velocities or the targets that its module gives,
pushes dynamic bodies, and nothing pushes it back: a lift, a platform on a
path. A grid changes mode at once, for instance when the mechanism that held
a platform breaks.

A character that stands on a grid becomes a child of the grid entity, and the
character controller of nPhysics moves it in the frame of the grid: it turns
and moves with the grid, kinematic or dynamic, with no drift.

A kinematic grid that moves into a character that does not stand on it
pushes the character along with it. When the character has nowhere to go, it
is [crushed](glossary.md#crush), and the game decides what happens through
the crush handlers of Motion: by default, the grid stops where it was before
the step, and goes on once the way is free.

## Joints

A windmill turns its sails on its tower, a ferry carries a crane whose boom
turns, a gate slides along its rail. Motion links a grid to a carrier, another
grid it moves or the terrain, by a hinge, a slider, or a fixed joint of
nPhysics, with an optional motor that drives the grid toward a speed with a
bounded effort.

- **Anchored on the blocks.** A joint is given in the frame of the grid, where
  a game places blocks; Motion finds the same point and axis on the carrier
  where they are when the joint is made. nPhysics anchors joints from the
  center of each body, which moves with the blocks: it shifts the anchors with
  the center, so that a hinge stays on its axis when the grid grows.
- **The terrain carries.** The terrain is not a body, and nPhysics joins
  bodies only: a joint to the terrain holds a static body that Motion places
  at the point of the joint, and that collides with nothing.
- **One region.** Joined bodies are simulated in one physics world, so two
  linked grids never step apart, wherever their centers are.
- **No limits.** The joints of nPhysics have no limits yet: a slider goes on
  until something stops its grid, a wall of the terrain or another grid.

## Grids against voxels

A crate against the terrain is one body against many cells; a grid against
the terrain, or against another grid, is many cells against many cells. A
grid of a thousand blocks resting on the ground already makes thousands of
pairs of boxes: testing them all at each step would spend the tick on a few
large grids. Motion keeps the cost of a grid to its surface, and lets the
cost fall further when the grid is heavy or the tick is late.

- **Surface cells.** Only a block with an open side, a neighbor that does not
  fill its own cell, can touch other voxels. Motion keeps these cells for
  each grid, and follows each placed or broken block: a block broken in the
  middle of a grid opens the cells around it, which become surface cells at
  the next step. nPhysics tests only the surface cells that lie where the
  other voxels are.
- **Blocks or corners.** In the normal mode, each collision box of a surface
  cell is tested against the boxes of the other voxels: a slab rests on a
  slab, a stair on a step. In the cheap mode, only the corners of the box of
  each surface cell are: far fewer and simpler tests, but an edge of a block
  can sink into the voxels between two corners, and a slab behaves as a full
  cube.

| Mode | Tested | Precision | Cost |
| --- | --- | --- | --- |
| Blocks | each collision box of each surface cell | exact to the block | the boxes of the surface where the voxels meet |
| Corners | the eight corners of each surface cell | edges can sink in | a fraction of it |

- **When.** A grid tests corners once its mass reaches a threshold: a large
  ship is heavy, and the eye forgives a rough edge on it more than on a
  crate. Every grid tests corners while the tick is over its share of time:
  Motion measures how long it and the step of nPhysics take in each tick.
  Each switch has a margin: a grid goes back to blocks under four fifths of
  the threshold, and the grids go back when the tick has spent thirty ticks
  in a row well under its share. A grid on the threshold does not switch at
  each tick, and nothing outside Motion sees the mode.
- **Budget.** A pair of a grid and other voxels makes a bounded number of
  tests in a step. The cells that go deepest into the other voxels come first;
  the others, spread over the area, wait for the next step, and come first
  then. A budget too small for the cells a grid rests on keeps changing its
  contacts: the grid stays in place but does not sleep.
- **Impacts.** The body of a grid reports its contacts: an impact faster than
  a threshold is an event of nPhysics, with the grid, the other grid, the
  block hit, the point, and the speed, for the sounds of a crash and, later,
  its damage.

A small grid takes none of this: its compound of boxes meets the voxels as
any body does.

## Over the network

The server is the authority over the grids: Motion runs there only, and a
client never simulates a grid. nNetwork.Voxel replicates every grid other
than a terrain as an entity, with its bounds, and sends a client the blocks
of the grids it sees, then their changes. The transform of a grid travels in
a precise form, so that the far end of a long ship does not shake.

On the client, nPhysics gives each replicated grid a kinematic body of its
voxels, which follows the transform the replication writes: the grid moves
interpolated, a little in the past, as the other entities do. The local
character collides with it, stands on it, and is pushed by it, in the frame
of the grid, so it stays on a deck that moves. As the client predicts its
character ahead of the server, the character meets a grid that moves where
the grid will be at the predicted tick, carried by the velocities the client
sees it move at: it walks a deck that turns, and is pushed by its corners,
as the server has it. A grid that rests sends
nothing. See [the nNetwork module sheet](../../src/nNetwork/README.md) for
the details of the replication.
