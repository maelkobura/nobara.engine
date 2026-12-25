# Make two fluids react

This guide makes lava cool where it touches water, and burn wood, in a module that adds
to a game, without a line of code. The resources come from
`src/nFluid/Nobara.Fluid.Tests/Samples/volcano.nof`, which the tests of nFluid compile
and load.

Prerequisites:

- a module that defines the [fluids](../reference/formats/fluid.md): here
  `example.game`, with `fluid:example.game.lava` and `fluid:example.game.water`;
- another module, here `example.volcano`, with a dependency on `example.game`,
  `nobara.fluid`, and `nobara.blocks`.

## 1. Turn the source and the flow into two blocks

A [`FluidReaction`](../reference/formats/fluid-reaction.md) names a fluid, what it
touches, and what its cell becomes. `<Source>` tells the source of the lava from its
flow:

```xml
  <FluidReaction>
    <Name>LavaSourceCools</Name>
    <Content>
      <Fluid>fluid:example.game.lava</Fluid>
      <WithFluid>fluid:example.game.water</WithFluid>
      <Source>true</Source>
      <Result block="block:example.volcano.obsidian"/>
    </Content>
  </FluidReaction>

  <FluidReaction>
    <Name>LavaFlowCools</Name>
    <Content>
      <Fluid>fluid:example.game.lava</Fluid>
      <WithFluid>fluid:example.game.water</WithFluid>
      <Source>false</Source>
      <Result block="block:example.volcano.basalt"/>
    </Content>
  </FluidReaction>
```

The water has no `<WithResult>`: it stays as it is. One reaction is enough for a pair,
whichever of the two fluids comes to the other.

## 2. Treat lava that falls on water apart

With `<Above>`, a reaction needs the lava right above the water. Here the water becomes
the block, and the lava stays:

```xml
  <FluidReaction>
    <Name>LavaFallsOnWater</Name>
    <Content>
      <Fluid>fluid:example.game.lava</Fluid>
      <WithFluid>fluid:example.game.water</WithFluid>
      <Above>true</Above>
      <Priority>1</Priority>
      <WithResult block="block:example.volcano.basalt"/>
    </Content>
  </FluidReaction>
```

The two first reactions also apply to lava above water. The `<Priority>` says that this
one happens instead. Without it, the first identifier in alphabetical order wins, and the
build gives the warning `NFLD006`, which names the reactions.

## 3. Make blocks react

`<WithTag>` takes every block of a tag, and `<WithBlock>` a single one. The lava
takes away the blocks with the tag `#example.burns`:

```xml
  <FluidReaction>
    <Name>LavaBurnsWood</Name>
    <Content>
      <Fluid>fluid:example.game.lava</Fluid>
      <WithTag>#example.burns</WithTag>
      <WithResult empty="true"/>
    </Content>
  </FluidReaction>
```

The block does not break: no hook runs, and no item drops. For a block that a flow
sweeps away and that drops its item, such as a torch, give the block the property
[`<DestroyedByFluids>`](../../src/nFluid/README.md#blocks-that-fluids-destroy).

## 4. Check the result

Pour lava and water next to each other, in the game or in a test. The blocks appear at
the tick that follows the contact.

A reaction that a module computes, instead of writing it, goes through
[`IFluidReactions.Register`](../../src/nFluid/README.md#reactions).
