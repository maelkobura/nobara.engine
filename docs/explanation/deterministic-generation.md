# Deterministic generation

This page explains why the generation of a world must give the same bits on
every machine, and how nWorld calculates its functions, its random draws, and
its noises to make this true. The API is in [the nWorld module
sheet](../../src/nWorld/README.md), and the rules that the analyzers check are
in [the analyzer
reference](../reference/analyzers.md#deterministic-generation-rules).

## Why the same bits

A world is generated chunk by chunk, over months, on whatever machine runs it.
Two chunks generated far apart in time must still fit together. A small
difference is enough to break this: a height of 63.999999 on one processor and
64.0 on another is one block of difference, a tree on one side of a border and
half a trunk on the other. "Almost equal" does not exist here, so generation is
held to equality to the bit.

Two things break it: calculations that depend on the machine, and draws that
depend on the order in which chunks are generated.

## Mathematical functions

IEEE 754 defines the result of an addition, a multiplication, a division, and a
square root to the last bit. It does not define that of a sine or an
exponential: .NET takes those from the C library of the platform, and each
library rounds in its own way.

`DeterministicMath` calculates them with the basic operations only. A
calculation made of operations whose bits are defined has defined bits. The
functions follow the classic scheme: reduce the argument to a small interval,
where a short polynomial is precise, then rebuild the result.

- **Sine and cosine** subtract the nearest multiple of π/2. For a large
  angle, this loses all precision when done with ordinary numbers. The
  reduction is made on integers of 192 bits, with as many digits of 2/π as the
  largest `double` requires, so the sine of a billion is as precise as the sine
  of one.
- **The logarithm** is calculated as the sum of two numbers, with more than 64
  significant bits instead of 53. The power needs them: it is the exponential of
  a multiple of the logarithm, which reaches several hundred, and there a small
  relative error becomes a large one in the result.

The `float` versions calculate in `double` and round once.

## Random draws

A global generator gives its numbers in the order in which they are asked for.
Chunks are generated in the order in which players move, on several threads, so
such numbers would change from one session to the next.

nWorld draws from the position instead. A `GenerationSeed` is hashed with what
the draw is for: the stage, the chunk, the identifier of a feature. The result
is a new seed, unrelated to that of the next chunk. Any chunk can calculate the
draws of any other, which is what lets a tree at a border be drawn the same by
the two chunks that it covers.

The hash is the finalizer of SplitMix64, a fixed sequence of multiplications
and shifts in which each bit of the input changes half of the output. Numbers,
columns, positions, and identifiers are mixed with different constants, so the
chunk (0, 0, 0) and the attempt number 0 give different seeds. Identifiers are
hashed from their characters: the hash code of a .NET string changes at each
run, and the index of a resource changes with the mods installed.

The generator that draws from a seed is SplitMix64 too. It holds 8 bytes, so
one can be created for every feature of every chunk. Its quality is enough for
this use, in which a seed serves for a few draws.

## Things that cross a border

A tree that starts near the border of a chunk has leaves in the next one. The simplest
way is to write them there, but that chunk may be generated already, or be under way on
another thread: the result would depend on the order. nWorld never writes in another
chunk. Each one looks for the [features](glossary.md#feature) that start around it, with
the same draws as its neighbors, and places its own part.

Two chunks must then agree on more than the draws. Both decide whether the tree has room
from the blocks that the previous stage left, and both check the whole tree, not only
their part. A tree refused on one side is refused on the other.

This is also why no feature sees another one. If a tree needed that no other tree be
near, a chunk would need to know whether that one is there, which may depend on a third,
farther away, and so on without an end. Where two features meet, an order that the
resources fix decides, block by block. Only the blocks of several cells need more: the
second of two is refused if the first one alone would have room, even when a third takes
that room. Some places stay empty, and the distance to look at stays bounded.

## Noises far from the origin

A [noise](glossary.md#noise) divides space into cells, draws a random gradient
or value at each corner, and passes smoothly from one corner to the next. It
must know two things about a position: the cell, and the place in the cell.

The usual calculation multiplies the position by the frequency, then takes the
whole part. In `float`, a billion blocks from the origin, neighboring numbers
are 64 apart: the noise turns into flat steps. With a cell number cut to 32
bits, or a table of 256 entries, the noise also repeats.

nWorld stores positions in the lattice as fixed-point integers: 40 bits for the
place in the cell, and 64 bits for the number of the cell. The whole blocks of a
position are multiplied by the frequency as integers, without any rounding, and
only the fraction of a block, if there is one, is rounded. Hence:

- the place in the cell has the same precision everywhere, so two neighboring
  blocks are as close at a billion blocks as at the origin;
- the number of the cell enters the hash whole, one axis after the other, so no
  distance exists after which the noise repeats;
- moving by one block is one exact addition, so a whole chunk, calculated step
  by step, has the same bits as each of its points calculated alone.

The frequency itself is rounded to a multiple of 2⁻⁴⁰. The rounding is the same
everywhere and only stretches the noise by an invisible amount.

Each octave has its own seed and its own offset. Without the offset, the
corners of all the octaves would meet at the origin, where a gradient noise is
0: every world would have the same height there.

### One formula for a point and a block

Along a line of blocks, the corners of a cell stay the same for many blocks.
Perlin and value noises are then calculated once per cell and per line: the
corners are reduced to two straight lines, and each block only passes smoothly
from one to the other. A single point goes through the same steps, in the same
order. This matters as much as the speed: two formulas equal on paper round
differently, and a structure that asks for the height of one point must find
the ground that the chunk was filled with.

Simplex noise has no such line of cells, since its cells are tetrahedra. Each
point is calculated apart, which is why it costs more over a volume.
