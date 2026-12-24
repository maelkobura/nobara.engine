# The `<Noise>` element

A `<Noise>` element describes a [noise](../../explanation/glossary.md#noise)
inside a resource of world generation: an axis of a
[`Generator`](generator.md#selector), or whatever a generator module reads. It
is not a resource of its own. Its schema is
`Schemas/nobara/world/noise.proto` of the module `nobara.world`.

## Example

```xml
<Noise type="Simplex">
  <Frequency>0.01</Frequency>
  <Octaves>4</Octaves>
  <Lacunarity>2</Lacunarity>
  <Persistence>0.5</Persistence>
  <Amplitude>24</Amplitude>
</Noise>
```

## Content

Every field is optional. A short one may be written as an attribute:
`<Noise type="Value" frequency="0.02"/>`.

| Field | Content | Default |
| --- | --- | --- |
| `type` | The algorithm: `Perlin`, `Simplex`, or `Value`. | `Perlin` |
| `Frequency` | The cells of the noise per block in the first octave: 0.01 gives shapes of about 100 blocks. | 0.01 |
| `Octaves` | The number of layers added together, from 1 to 16, each finer than the one before. | 1 |
| `Lacunarity` | The factor from the frequency of an octave to that of the next, above 0. | 2 |
| `Persistence` | The factor from the amplitude of an octave to that of the next, 0 or more. | 0.5 |
| `Amplitude` | The largest distance of the noise from 0. A negative value turns the noise upside down. | 1 |

- The frequency of every octave is from 2⁻³² to 2²⁰.
- The noise stays between minus `Amplitude` and `Amplitude`, whatever the
  number of octaves is.
- The seed is never written: the generator derives it from the seed of the
  world.

The algorithms, and what they cost, are described in [the nWorld module
sheet](../../../src/nWorld/README.md#noises).

## In the schema of a module

A module that depends on `nobara.world` imports the message:

```proto
import "nobara/world/noise.proto";

message HillsBiome {
  option (nobara.resource_type) = "hillsbiome";
  nobara.world.Noise relief = 1;
}
```

Its decoder reads the message with `NoiseSettings.Read`, and its plugin checks
it with `GenerationChecks.Check` of `Nobara.World.Build`, which
`BiomeParametersPlugin` calls already.

## Errors

These errors are reported when the module is built, with the file, the line, and
the column:

| Code | Error |
| --- | --- |
| `NRC309` | The type is unknown, or a value is not a number. |
| `NRC310` | `Octaves` or `Persistence` is out of its range. |
| `NWLD001` | Another setting is out of its range, or an octave has a frequency out of range. |
