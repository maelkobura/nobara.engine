# nWorld

nWorld is the framework of world generation. It holds the calculations that a
generator is written with: mathematical functions, random draws, and noises
that give the same bits on every machine.

The reasons for the design are in [deterministic
generation](../../docs/explanation/deterministic-generation.md).

## Purpose

nWorld gives the code that generates a world what it needs to be
[deterministic](../../docs/explanation/glossary.md#deterministic-generation):
`DeterministicMath` replaces the functions of `Math` whose result changes with
the platform, `GenerationSeed` and `DerivedRandom` replace a global random
number generator, and `Noise` gives coherent noises that stay correct a billion
blocks from the origin. It generates nothing itself.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

The module registers nothing in either context. Its types are plain
calculations, meant for the server: a client never generates a world nor
receives its seed.

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
<!-- nobara:generated:end -->

## Entry points

The module exposes no service and joins no tick step: a generator uses the
types directly.

| Type | Use |
| --- | --- |
| `DeterministicMath` | `Sin`, `Cos`, `Exp`, `Log`, `Pow`, `Lerp`, `SmoothStep`, and `SmootherStep`, in `float` and `double`. |
| `GenerationSeed` | A seed of 64 bits, from which others are derived by a number, an identifier, a column, or a position. |
| `DerivedRandom` | The random number generator of a seed: integers without bias, real numbers, weighted draws, random order. |
| `Noise` | A noise in two or three dimensions, for one point, a block of points, or a chunk. |
| `NoiseSettings`, `NoiseAlgorithm` | The shape of a noise: algorithm, frequency, octaves, lacunarity, persistence, and amplitude. |

### Mathematical functions

The largest errors, in units in the last place, were measured against a
calculation in high precision over at least 200,000 arguments for each
function, most of them chosen where the error is the largest. The bound to rely
on is 1 for all of them:

| Function | Largest error measured |
| --- | --- |
| `Sin`, `Cos`, for an angle of any size | 0.78 |
| `Exp` | 0.61 |
| `Log` | 0.51 |
| `Pow` | 0.58 |

The versions in `float` are the versions in `double`, rounded: at most 0.5001.

### Random draws

A draw starts from the seed of the dimension and derives a seed for each thing
that narrows it down: the stage, the chunk, the feature. Two draws made for
different things are unrelated, and a draw does not depend on those made before
it for other chunks:

```csharp
// Once, when the generator loads: hashing an identifier costs more than hashing a position.
GenerationSeed trees = dimensionSeed.Derive("example.trees");

// For each chunk, on any thread.
DerivedRandom random = trees.Derive(chunk).CreateRandom();
int count = random.NextInt32(2, 6);
```

Derive from the stable identifier of a resource, never from its run-time index,
which changes when a mod is added.

### Noises

```csharp
var settings = new NoiseSettings { Algorithm = NoiseAlgorithm.Perlin, Frequency = 0.01, Octaves = 4, Amplitude = 24 };
var hills = new Noise(settings, dimensionSeed.Derive("example.hills"));

double height = 64 + hills.Evaluate(x, z);
hills.FillChunk(density, chunk); // 32,768 values, in the order of the blocks of the chunk
```

- The octaves are scaled together, so the noise stays between minus `Amplitude`
  and `Amplitude` whatever `Octaves` and `Persistence` are.
- `Fill` and `FillChunk` give the same bits as `Evaluate` at each point. Their
  `spacing` samples one point in several blocks, for a coarse volume that the
  generator interpolates.
- Positions are in blocks. The noise does not repeat between -2⁴⁰ and 2⁴⁰, far
  beyond the coordinates of blocks.

## Events

None.

## Configuration

None.

## Resources

None.

## Constraints

- The assembly is marked `[assembly: DeterministicGeneration]`: the [rules of
  deterministic generation](../../docs/reference/analyzers.md#deterministic-generation-rules)
  apply to all its code.
- **The bits are a contract.** A change to a function, to the derivation of the
  seeds, to a draw, or to a noise changes every world generated afterward, and
  leaves seams in those that exist. The tests freeze reference values: a
  test that fails is a break of compatibility, not a value to update.
- Every function may be called from any thread. A `Noise` is immutable and
  shared; a `DerivedRandom` is a mutable `struct`, local to one calculation.
- Evaluating, deriving, and drawing allocate nothing. Creating a `Noise`
  allocates: create it when the generator loads.
- Time for one chunk of 32,768 blocks with 4 octaves, on one thread of a
  desktop computer:

  | Algorithm | `FillChunk` | `Evaluate` at each block |
  | --- | --- | --- |
  | `Perlin` | 0.6 ms | 5.1 ms |
  | `Value` | 0.6 ms | 4.3 ms |
  | `Simplex` | 5.7 ms | 9.9 ms |

## Known limitations

- nWorld has no generation pipeline, no biome, and no resource type: a noise is
  declared in code only.
- `DeterministicMath` has no tangent, no inverse trigonometric function, and no
  hyperbolic function.
- `Noise.FillChunk` uses no SIMD instructions.
- The tests run on x64 only.
