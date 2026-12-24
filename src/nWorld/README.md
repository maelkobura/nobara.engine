# nWorld

nWorld is the framework of world generation. It holds the calculations that a
generator is written with, which give the same bits on every machine, and the
resources that describe generators and biomes.

The reasons for the design are in [deterministic
generation](../../docs/explanation/deterministic-generation.md).

## Purpose

nWorld gives the code that generates a world what it needs to be
[deterministic](../../docs/explanation/glossary.md#deterministic-generation):
`DeterministicMath` replaces the functions of `Math` whose result changes with
the platform, `GenerationSeed` and `DerivedRandom` replace a global random
number generator, and `Noise` gives coherent noises that stay correct a billion
blocks from the origin.

It also defines [biomes](../../docs/explanation/glossary.md#biome) and
[generators](../../docs/explanation/glossary.md#generator) as data, so that a
module adds or changes one of them without touching the others. It generates
nothing itself: a generator module registers a type of generator.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

Biomes exist on both sides: a client needs their colors. Generators exist on the
server only: a client never generates a world nor receives its seed.

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
<!-- nobara:generated:end -->

## Entry points

The module joins no tick step.

| Service | Side | Use |
| --- | --- | --- |
| `IBiomeRegistry` | Both | The biomes and their tags, from the initialization of the modules that depend on nWorld. |
| `IGeneratorRegistry` | Server | Registers a type of generator while modules initialize; gives the generators from their start. |

A generator uses the other types directly:

| Type | Use |
| --- | --- |
| `DeterministicMath` | `Sin`, `Cos`, `Exp`, `Log`, `Pow`, `Lerp`, `SmoothStep`, and `SmootherStep`, in `float` and `double`. |
| `GenerationSeed` | A seed of 64 bits, from which others are derived by a number, an identifier, a column, or a position. |
| `DerivedRandom` | The random number generator of a seed: integers without bias, real numbers, weighted draws, random order. |
| `Noise` | A noise in two or three dimensions, for one point, a block of points, or a chunk. |
| `NoiseSettings`, `NoiseAlgorithm` | The shape of a noise: algorithm, frequency, octaves, lacunarity, persistence, and amplitude. |
| `GeneratorType`, `IBiomeParameters`, `IGeneratorSettings` | What a generator module declares. |
| `Generator`, `GeneratorBiome`, `BiomeTarget` | What nWorld gives it, sorted by identifier. |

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

### Types of generator

A generator module defines a resource type for what it reads in each biome,
and, if it has settings of its own, a second one:

```proto
import "nobara/world/biome_target.proto";
import "nobara/world/noise.proto";

message HillsBiome {
  option (nobara.resource_type) = "hillsbiome";
  string biome = 1 [(nobara.ref) = "biome", (nobara.required) = true];
  string generator = 2 [(nobara.ref) = "generator", (nobara.required) = true];
  nobara.world.BiomeTarget target = 3;
  nobara.world.Noise relief = 4;
}
```

It decodes them into classes that implement `IBiomeParameters` and
`IGeneratorSettings`, then registers its type:

```csharp
public void Register(ModuleContext context)
{
    context.Resources.RegisterDecoder("hillsbiome", data => new HillsBiome(data));
    context.Resources.RegisterDecoder("hillssettings", data => new HillsSettings(data));
}

public void Initialize(ModuleContext context)
{
    if (context.TryResolve(out IGeneratorRegistry? generators))
    {
        _registration = generators.RegisterType(context, new GeneratorType("example.terrain.hills")
            .WithBiomeParameters<HillsBiome>("hillsbiome")
            .WithSettings<HillsSettings>("hillssettings"));
    }
}
```

`Generator.Biomes` then holds every `HillsBiome` that names the generator,
whichever module defines it. Disposing the registration withdraws the type:
`Generator.IsAvailable` becomes `false`.

The build plugin of the module derives from `BiomeParametersPlugin` of
`Nobara.World.Build`, which reports invalid noises and targets, and two biomes
at the same place, with the file and the line.

## Events

None.

## Configuration

None.

## Resources

| Type | Prefix | Content |
| --- | --- | --- |
| [`Biome`](../../docs/reference/formats/biome.md) | `biome:` | Colors, climate, tags, and free properties. |
| [`Generator`](../../docs/reference/formats/generator.md) | `generator:` | Type, band, selector, and stages. |

The schemas of other modules may import
[`<Noise>`](../../docs/reference/formats/noise.md) and
[`<Target>`](../../docs/reference/formats/generator.md#target).

## Constraints

- The assembly is marked `[assembly: DeterministicGeneration]`: the [rules of
  deterministic generation](../../docs/reference/analyzers.md#deterministic-generation-rules)
  apply to all its code. An assembly that implements `IBiomeParameters` or
  `IGeneratorSettings` follows them too.
- The registries never change after they are built, so any thread may read them.
  An open world keeps its generation settings: a reload in development mode is
  refused with a warning.
- `Biome.Index` and `Generator.Index` change when a module is added. Save, send,
  and derive seeds from the identifier instead.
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

- nWorld has no generation pipeline: a type of generator is only a name and the
  resources it reads. The names of the stages are not checked.
- No selector is implemented: the name and the axes of a `<Selector>` are read,
  and nothing places the biomes in the world.
- The colors of a biome are not used in rendering.
- `DeterministicMath` has no tangent, no inverse trigonometric function, and no
  hyperbolic function.
- `Noise.FillChunk` uses no SIMD instructions.
- The tests run on x64 only.
