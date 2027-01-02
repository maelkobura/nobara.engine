# Motion

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="Motion" src="logo-light.png" width="238">
</picture>

This page is the module sheet of Motion, the module that makes grids move.
It describes what it provides to other modules and the rules it enforces.
Terms are defined in [the glossary](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md).

## Purpose

Motion makes [grids](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#grid) physical
bodies: a [grid body](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#grid-body) is a body
of nPhysics whose mass, [center of mass](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#center-of-mass),
and inertia come from its blocks and follow them as they are placed and
broken. A grid body is dynamic, moved by gravity, forces, and collisions, or
kinematic, moved along the velocities or the targets a module gives it, and
its mode changes at any time. Motion delegates the whole simulation to
nPhysics, which alone writes the transform of a grid; it is the API through
which modules move grids: a ship, a lift, a piston. It links grids to each
other, or to the terrain, by hinges, sliders, and fixed joints with motors,
and lets the game decide what happens when a kinematic grid crushes a
character. In a [medium](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#medium) such as
water, its solid blocks lift it. A grid that no module gives to Motion stays still. How a grid body
fits with nPhysics is described in
[Grids that move](https://github.com/NobaraEngine/docs/blob/main/explanation/moving-grids.md); the guide
[Move a grid](https://github.com/NobaraEngine/docs/blob/main/guides/move-a-grid.md) moves an airship and a lift,
and the guide [Link two grids](https://github.com/NobaraEngine/docs/blob/main/guides/link-two-grids.md) turns the
sails of a windmill and slides a gate.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the server.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.entity` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.physics` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.debug` | `^1.0` | Optional |
| `nobara.save` | `^1.0` | Optional |
<!-- nobara:generated:end -->

Motion runs on the server only, which is the authority over the grids: a
client never simulates one. The server replicates its grids with their
blocks through nNetwork.Voxel, and on a client nPhysics gives each a
kinematic body that follows the transform it receives, interpolated, so that
characters collide with it and ride it. Its code still makes no assumption
about its side and keeps no global state. The optional
dependency on nDebug is used by one isolation class, `MotionDebugWindow`: the
"Motion" tool window, which lists the grids that Motion moves with their
mode, mass, center of mass, blocks, whether they are small grids, and whether
they sleep or are frozen; and, for their collision with other voxels, the
mode of their surface cells, the pairs, tests, and deferred cells of the last
step, the load of the tick, and the switches of mode; the joints, with their
carrier, kind, and motor; and the crushes of the last step, with the response
of the handlers. The one on nSave is used by `SavedMotion`, described in
[Saved motion](#saved-motion).

## Entry points

| Member | Use |
| --- | --- |
| `IMotionSystem` | Grid bodies (`Add`, `Remove`, `Contains`, `GetBody`, `GetState`, `Grids`), their mode (`SetMode`, `Freeze`, `Release`), the commands (`ApplyForce`, `ApplyForceAt`, `ApplyImpulse`, `ApplyImpulseAt`, `ApplyTorque`, `ApplyAngularImpulse`, `SetGravityScale`, `SetVelocity`, `SetTarget`), `Split`, the joints (`Link`, `SetMotor`, `Unlink`, `IsLinked`, `GetJoint`), and the crush handlers (`AddCrushHandler`). |
| `GridMotionMode`, `GridMotionState` | How a grid moves, and what Motion knows of it after the last step. |
| `GridJointDescription`, `GridJointHandle`, `GridJointState` | A joint between a grid and its carrier. |
| `ICrushHandler`, `CrushHandlerHandle` | What happens when a kinematic grid crushes a character. |
| `MotionSettings` | The names of the configuration keys. |
| `MotionModule` | The identifier of the module and the name of its tick system. |

Resolve the service with `context.Resolve<IMotionSystem>()` from the
initialization of a module that depends on `nobara.motion`, and call it on
the loop thread of the context.

<!-- nobara:generated:begin states -->
States provided: none.
<!-- nobara:generated:end -->

### Grid bodies

```csharp
IMotionSystem motion = context.Resolve<IMotionSystem>();
BodyHandle body = motion.Add(airship);                       // dynamic by default
motion.SetMode(airship, GridMotionMode.Kinematic);           // at the next step
GridMotionState state = motion.GetState(airship);            // mass, center of mass, velocities
```

- `Add` makes a grid a body of nPhysics where it is, at rest. The grid is
  not the terrain, not scaled, and not a body yet. `Remove` removes the body:
  the grid stays where it is, still.
- The transform of a grid is the origin of its blocks; its body is centered
  on its center of mass, which Motion keeps in the frame of the grid. When a
  change of blocks moves the center of mass, the body gets a shape centered
  on the new one: the transform of the grid does not jump, and a dynamic grid
  goes on with the velocity that its new center had.
- A grid of `SmallGridBlocks` blocks or fewer is a
  [small grid](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#small-grid): its shape is a
  compound of the collision boxes of its blocks, built again at each change.
  Boxes whose union is a box are merged first: a grid of two blocks is one
  box. The faces between its blocks would otherwise add contacts on the
  joints of its face, which compete with its corners when the contacts are
  reduced, and the grid could rock on the ground without ever sleeping.
  It stops being one past twice that number, and becomes one again at that
  number or fewer, so that a grid on the threshold does not switch at each
  block. A larger grid has the
  [voxel shape](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#voxel-shape) of nPhysics.
- Bodies collide with a grid body, and characters stand on it, through the
  voxels of the grid, as with any grid: nothing is particular to Motion. A
  grid body collides with the terrain and with other grids through its
  surface cells (see [Collision with voxels](#collision-with-voxels)).
- A grid body sleeps at rest, and wakes on a contact, on a command, or when
  its blocks change.
- A grid destroyed, or absorbed by a merge, stops being a body; Motion
  forgets it at the next tick.
- `GetState` gives the transform, the velocities of the center of mass, the
  mass, the center of mass, the number of blocks, and whether the grid sleeps,
  is frozen, or is small.

### Mass

The mass of a grid is the sum of the masses of its blocks, read once when
Motion starts:

| Block | Mass | Center |
| --- | --- | --- |
| A block | `Weight` of its type, or `Motion.Weight` when it has both; 1,000 kilograms without either | The middle of its cell |
| A multi-block | The weight of its type, counted once, at its origin | The middle of its cells |
| A block whose shape depends on its instance | The mass its shape gives for the block data of the cell, or the weight of its type | The middle of the collision boxes of its shape, weighted by their volume |
| Air | None | |

```xml
<Block>
  <Name>Hull</Name>
  <Content><Shape>shape:nobara.cube</Shape></Content>
  <Properties><Weight>800</Weight></Properties>
</Block>
```

- `Weight` is a number of kilograms, 0 or more; a value that is not one
  gets the default, with a warning. A block without collision still weighs.
- Each block is a cube of its mass at its center: the inertia of the grid is
  the one of these cubes about the center of mass.
- Motion keeps sums of the masses and their moments, in double precision,
  and adjusts them from the notifications of nVoxel: placing or breaking a
  block, or changing the block data of a cell whose mass depends on it,
  costs the block alone. A chunk of the grid that enters or leaves memory
  counts the grid again. A grid whose blocks weigh nothing has a mass of
  1 kilogram.

### Buoyancy

A dynamic grid floats, sinks, leans, and drifts in the
[medium](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#medium) that a module describes
to nPhysics, such as the fluids of the terrain with nFluid. There is nothing
to call. A kinematic or frozen grid feels no medium.

- A block displaces the volume of its collision boxes, those that overlap
  counted once; with a shape that says what it leaves to fluids
  (`ShapeEvaluation.FluidCapacity`), the rest of its cell. A block without
  either displaces nothing, and still weighs.
- Only the solid blocks count: the air in a hull is as the water around. A
  hull of a material lighter than the water floats, one of a heavier material
  sinks. A block of the default weight, 1,000 kilograms, has the density of
  water.
- The blocks are gathered in cubic groups, whose size follows the number of
  blocks. A grid takes the smaller size again at half the limit or fewer.

  | Blocks | Side of a group |
  | --- | --- |
  | up to 64 | 1 |
  | up to 512 | 2 |
  | up to 16,384 | 4 |
  | up to 131,072 | 8 |
  | more | 16 |

- Motion gives the groups to nPhysics (`IPhysicsSystem.SetDisplacement`) when
  blocks change, and adds up again only the groups of these blocks. nPhysics
  applies the forces.
- The gravity scale of a grid changes its weight, and not the push of the
  medium.

### Collision with voxels

A dynamic grid body collides with the terrain, with the grids that are not
bodies, and with the other grid bodies; a kinematic one pushes the dynamic
grids it meets. How it works is explained in
[Grids that move](https://github.com/NobaraEngine/docs/blob/main/explanation/moving-grids.md#grids-against-voxels).

- **Surface cells.** Motion keeps the
  [surface cells](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#surface-cell) of each
  grid: the blocks that collide and have a neighbor that does not fill its
  cell (air, a block without collision, a slab, or a chunk not in memory). A
  placed or broken block updates its cell and its six neighbors; a chunk that
  enters or leaves memory, or is generated, has the grid counted again.
  Motion gives them to nPhysics as a `GridVoxelCollision`.
- **Blocks or corners.** A grid tests the collision boxes of its surface
  cells (`VoxelContactMode.Blocks`), or only their corners
  (`VoxelContactMode.Corners`) once its mass reaches `CornerMass`, or while
  the tick is over its `LoadShare`. It tests blocks again under 80 % of
  `CornerMass`, and when the load has stayed under 70 % of `LoadShare` for 30
  ticks in a row; the load goes over after 3 ticks in a row. The load is the
  time from the start of the tick system of Motion to the end of the step of
  nPhysics, as a share of the tick.
- **Budget.** A pair of a grid and a chunk of the terrain, or of two grids,
  makes about `PairBudget` tests in a step; the cells left wait for the next
  step.
- **Impacts.** A grid body reports its contacts with an impact speed of
  `ImpactSpeed`: the impacts of the grid are in `PhysicsStepEnd.Impacts` of
  nPhysics, with the block hit and the speed.
- A [small grid](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#small-grid) collides with
  the voxels as a compound, through the voxel layer of nPhysics: neither
  mode, nor budget.

### Commands

| Command | Grids | Effect |
| --- | --- | --- |
| `ApplyForce`, `ApplyForceAt`, `ApplyTorque` | dynamic | A force or a torque during the next step, at the center of mass or at a point of the grid. |
| `ApplyImpulse`, `ApplyImpulseAt`, `ApplyAngularImpulse` | dynamic | An impulse before the next step. |
| `SetGravityScale` | dynamic | The share of the gravity that pulls the grid: 1 by default, 0 to float. |
| `SetVelocity` | all | The velocities of the center of mass. |
| `SetTarget` | kinematic | The transform the grid reaches at the end of the next step. |
| `SetMode` | all | Dynamic or kinematic, at the next step. |
| `Freeze`, `Release` | all | Holds the grid where it is, then lets it move again from rest. |

- Forces and impulses are along the axes of the world; points are in the
  frame of the grid. A point reads the transform of the grid: a tick system
  that gives one declares the data of `WorldTransform` among its reads.
- Every command goes through nPhysics, which applies it before the next step.
  Forces and impulses given to a kinematic or a frozen grid are ignored, and
  so are velocities and targets given to a frozen grid.
- The gravity scale is a force that Motion applies before each step, in its
  tick system, to the grids that do not sleep.

### Split

`Split` splits blocks of a grid into a new grid through nVoxel, and makes the
new grid a body of the same mode. The new grid takes its blocks at the next
tick; it then gets the velocity that the source had at its new center of
mass. A grid split through nVoxel directly is not a body: its module gives it
to Motion.

### Joints

```csharp
GridJointHandle hinge = motion.Link(sails, terrain, new GridJointDescription(
    JointKind.Hinge,
    Anchor: new Vector3(0.5f, 0.5f, 0.5f),   // in the frame of the sails
    Axis: Vector3.UnitZ,
    Motor: new JointMotor(TargetVelocity: 0.5f, MaxForce: 5e6f)));
motion.SetMotor(hinge, null);   // free, at the next step
```

- `Link` joins a grid that Motion moves to its carrier: another grid that
  Motion moves, of the same dimension, or the terrain. A hinge turns the grid
  about the axis, a slider slides it along the axis without turning, a fixed
  joint keeps it where it is on the carrier.
- The anchor and the axis are in the frame of the grid, the frame of its
  blocks. The joint holds them where they are on the carrier when it is
  made: a grid is linked where it stands.
- The motor drives the grid relative to its carrier: radians per second about
  the axis, counterclockwise seen from its tip, with at most `MaxForce` of
  torque, for a hinge; blocks per second along the axis, with at most
  `MaxForce` of force, for a slider. A fixed joint has no motor.
- A joint goes through nPhysics, as a joint whose first body is the carrier.
  A joint to the terrain holds a static body that Motion places at the point
  of the joint, which collides with nothing and leaves with the joint.
- When blocks move the center of mass of a grid, its joints stay where they
  are on its blocks.
- A joint lasts until `Unlink`, or until one of its grids stops being a body,
  removed or destroyed: `IsLinked` then says `false`, and Motion forgets it
  at the next tick. `GetJoint` gives its grids, its description, and its
  motor.
- A kinematic or a frozen grid ignores its joints: its module moves it. A
  dynamic grid linked to it follows.

### Saved motion

When nSave is active, Motion adds to each [saved
grid](../nSave/README.md#grids) that it moves its mode, whether it is frozen, its
gravity scale, and its velocities. When the grid loads, Motion makes it a body
again with them, before the module that owns the grid hears of it: that module
does not call `Add`. The mass and the shape come from the blocks. A grid that
Motion does not move, and one whose module removed it from Motion, load without a
body.

### Crushes

A kinematic grid that moves into a character pushes it; when the character
has nowhere to go, it is crushed (see the
[crushes of nPhysics](../nPhysics/README.md#crushes)). Motion asks its crush
handlers what happens:

```csharp
CrushHandlerHandle handle = motion.AddCrushHandler(context, new FerryRule(), priority: 10);
```

- `ICrushHandler.TryResolve` receives the grid, the character, and the way
  the grid pushes, and returns `true` with a `CrushResponse` to decide:
  `Block`, `Pass`, or `MoveTo` a position of the world.
- The handlers are asked from the highest priority down, then in the order
  they were added; the first that decides wins. A handler that throws is
  reported as a fault of its module, and the next one is asked.
- When none decides, the grid is blocked: it goes back to where it was
  before the step, keeps its velocities, and goes on once the way is free.
- Handlers run on the loop thread during the step of nPhysics: they may read
  the entities and call the commands of Motion and nPhysics, which apply at
  the next step, and do not change the structure of an entity world.
- Motion is the resolver of crushes of nPhysics: no other module sets one.

### The tick

The tick system `nobara.motion.grids` runs in the stage `Physics`, before
`nobara.physics.step`. For each grid whose blocks changed, it gives nPhysics
the new mass, inertia, shape, and displaced volumes; it applies the forces of the gravity
scales; it destroys the shapes that the last step stopped using; and it
forgets the joints that nPhysics destroyed with one of their bodies, with
their anchor in the terrain. A system that moves grids runs before it.
It declares the structure of the entity worlds among its writes, for the
anchors it removes.

## Events

None.

## Configuration

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `motion.cornerMass` | distribution | float | `500000` | 0 to 1000000000000 | both |
| `motion.impactSpeed` | distribution | float | `2` | 0 to 1000 | both |
| `motion.loadShare` | distribution | float | `0.5` | 0 to 1 | both |
| `motion.pairBudget` | distribution | int | `1024` | 0 to 1000000 | both |
| `motion.smallGridBlocks` | distribution | int | `8` | 0 to 4096 | both |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `motion.smallGridBlocks` | The number of blocks of a grid at or under which it is a small grid; 0 for none. Read at start. |
| `motion.cornerMass` | The mass, in kilograms, from which a grid tests the corners of its surface cells instead of their boxes; 0 for never. Read at start. |
| `motion.loadShare` | The share of the tick that Motion and the step of nPhysics may take before every grid tests corners; 0 for never. Read at start. |
| `motion.pairBudget` | The most tests that a pair of a grid and other voxels makes in a step; 0 for no limit. Read at start. |
| `motion.impactSpeed` | The slowest approach, in blocks per second, that a grid reports as an impact; 0 for none. Read at start. |

## Resources

Motion reads the free property `Weight` of the blocks, and its qualified form
`Motion.Weight`, as a number.

## Constraints

- Call the service on the loop thread of the context, from its start on,
  once a world session runs. `Add`, `Remove`, `Split`, `Link`, and `Unlink`
  change the structure of the entity world: call them outside entity
  systems.
- Motion never writes the transform of a grid: nPhysics does, after each
  step, and updates the spatial index of the grids of nVoxel.
- Once the grids rest, a tick of Motion allocates no managed memory (checked
  by tests with 500 small grids, and with 500 grids of mixed sizes on the
  terrain). A change of blocks allocates when it builds a
  new shape, and the first surface cell of a chunk allocates its words.
- What a medium adds to a tick, with nFluid, in a release build on a desktop
  computer: 1.4 ms for an awake grid of 10,000 blocks (50 × 4 × 50), and
  4.2 ms for 100 awake rafts of 16 blocks. A sleeping grid takes an eighth of
  its share. A grid of 10,000 blocks that floats allocates nothing (checked by
  a test).
- Motorized joints and a grid held by a crush allocate no managed memory per
  tick once they run (checked by tests).
- Grid bodies and joints belong to the world session: Motion forgets them
  when it ends.
- Motion keeps no static state.

## Known limitations

- A grid body goes through meshes.
- A kinematic grid does not collide with the terrain nor with a grid that is
  not a body.
- In `Corners`, an edge of a block can sink into the voxels between two
  corners, and a block that does not fill its cell collides by the box of its
  cell.
- A grid whose pair runs out of budget while it rests changes its contacts
  at each step, and may not sleep.
- The load counts Motion and the step of nPhysics only, not the rest of the
  tick.
- A dynamic grid whose gravity scale is not 1 never sleeps: the backend sees
  the force that makes up for the gravity as a speed at the start of each
  step.
- Each block is a cube for the inertia, a multi-block or a block whose shape
  depends on its instance included.
- The center of mass of a block whose shape depends on its instance is the
  middle of its collision boxes: a shape cannot give one of its own.
- A grid does not push the medium away, and the inside of a hull is not dry:
  a hull of iron sinks, however hollow.
- While the surface crosses a group of blocks, the group counts as filled
  evenly: a raft one block thick leans up to a fifth more than its blocks
  would make it.
- A grid whose blocks weigh next to nothing bobs at the surface instead of
  coming to rest.
- A small grid scans the chunks of its grid in memory each time it changes.
- A client does not predict the grids: the grid a player steers answers after
  a round trip and the interpolation delay of the replicated entities.
- Joints are not saved: the module that links two grids links them again once both
  have loaded, such as from `IGridOwner.OnLoaded`.
- Joints have no limits: a hinge turns all the way round, and a slider goes
  on until something stops its grid. They do not break under a force.
- A joint between grids of two regions takes effect at the next step, once
  nPhysics has moved them to one world; after such a move, a fixed joint
  keeps the pose of that moment.
- Only a kinematic grid pushes and crushes characters: a dynamic grid that
  moves into a character can end up around it.
