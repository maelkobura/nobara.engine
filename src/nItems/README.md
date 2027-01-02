# nItems

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="nItems" src="logo-light.png" width="238">
</picture>

This page is the module sheet of nItems, the item registry, and of its client
extension nItems.Renderer, which shows items. It describes what the modules
provide to other modules and the rules they enforce. Terms
are defined in [the glossary](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md).

## Purpose

nItems keeps the types of items of a game: the resource type `Item`, the
item types defined by every module, their tags, the declared look of each
item, the types of item components, and the usage of items (kinds of
interaction, handlers, prolonged uses, and the usage service). It never
holds instances of items: stacks belong to the module that stores them. It
knows nothing of blocks or entities.

nItems.Renderer (`nobara.items.renderer`) turns the declared look of items
into what other modules show: a mesh for an item held or on the ground, and an
icon for a user interface. It draws no inventory, no hand, and no item on the
ground itself.

## Status

`experimental`

## Level

nItems:

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

nItems.Renderer:

<!-- nobara:generated:begin level nobara.items.renderer -->
Platform module, on the client.
<!-- nobara:generated:end -->

## Dependencies

nItems:

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.game` | `^1.0` | Required |
| `nobara.network` | `^1.0` | Optional |
<!-- nobara:generated:end -->

nGame times the prolonged uses: they follow the dimension clock of their
actor, so the pause and a frozen dimension suspend them.

nItems.Renderer:

<!-- nobara:generated:begin dependencies nobara.items.renderer -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.graphics` | `^1.0` | Required |
| `nobara.items` | `^1.0` | Required |
| `nobara.renderer` | `^1.0` | Required |
| `nobara.blocks` | `^1.0` | Optional |
| `nobara.debug` | `^1.0` | Optional |
| `nobara.voxel.renderer` | `^1.0` | Optional |
<!-- nobara:generated:end -->

nVoxel.Renderer, with nBlocks, gives the geometry of the blocks that items
place: without it, a block item needs a `<Visual>` of its own. nDebug shows
the window `Item icons`.

## Entry points

nItems:

| Member | Use |
| --- | --- |
| `IItemRegistry` | The items (`Get`, `TryGet`, `GetByIndex`, `Items`), the tags (`TryGetTag`, `Tags`), the default stack size, and the component types (`RegisterComponent`, `TryGetComponentType`). |
| `ItemType`, `ItemVisual`, `ItemTag` | An item type with its native fields, its look, its resource, and its default components; a tag of the registry. |
| `ItemComponentType<T>`, `ItemComponents`, `ComponentValues` | A type of item component; an immutable set of components and values; the values of a `.nof` file given to the reader of a type. |
| `IItemComponentConverter<T, TMessage>`, `ItemComponentNotSerializableException` | The protobuf message of a component type, for saves and the network; the error of a type without one. |
| `IItemUsage` | The kinds of interaction (`Use`, `UseOnBlock`, `UseOnEntity`, `Attack`, `DeclareInteraction`), the handlers (`AddHandler`), the usage service (`UseItem`, `Interrupt`, `TryGetProlongedUse`), and whether the uses are predictions (`IsPredicting`). |
| `IItemHandler<T>`, `ItemUse<T>`, `UseResult` | The code that runs when an item with a component is used, what it receives, and what it answers. |
| `ItemActor`, `UseTarget`, `ItemStackView` | Who uses the item, on what (for a block, optionally the direction of the ray that hit it), and the item with the components of its stack, in a neutral form. |
| `ItemLoadException`, `ItemProblem` | Why the items cannot be loaded. |
| `Nobara.Items.Build.DerivedItem` | Builds the content of an item that the plugin of another type derives from its resources. |

nItems.Renderer:

| Member | Use |
| --- | --- |
| `IItemVisuals` | The service, resolved with `context.Resolve<IItemVisuals>()`: the mesh (`GetMesh`) and the icon (`GetIcon`) of an item, an icon that turns (`CreateTurningIcon`), the size of icons, and statistics. |
| `ItemMesh`, `ItemLook` | The mesh of an item, with its materials, and what it shows: a model, a block, a sprite, or nothing. |
| `ItemIcon` | The icon of an item: a layer of a texture array, and whether it is ready. |
| `TurningItemIcon` | An icon with an angle that its creator sets, for one item at a time. |
| `ItemVisualStatistics` | The number of looks made, and of icons ready, pending, and drawn. |
| `ItemsRendererSettings` | The names of the configuration keys. |
| `ItemsRendererModule` | The identifier of the module, and the rank of its pass at the insertion point of the user interface. |

The services of nItems are resolved with `context.Resolve<IItemRegistry>()` and
`context.Resolve<IItemUsage>()`; there is one of each per context. Call them
on the loop thread of the context.

<!-- nobara:generated:begin states -->
States provided: none.
<!-- nobara:generated:end -->

### The registry

Items are resources of type `Item`, described in [the `Item`
reference](https://github.com/NobaraEngine/docs/blob/main/reference/formats/item.md). The core decodes them once
per process; each context builds its own item types from them.

1. While modules initialize, they register their component types, declare
   their interaction kinds, and attach their handlers.
2. When nItems starts, after every module has initialized, the registry
   converts the components of every item, resolves the tags, computes the
   handler tables, and freezes. A problem in an item stops the context with
   an `ItemLoadException`.
3. From then on, the items are read, and registering a component type or
   declaring a kind throws. Reading the items before throws too.

Each item has an index, from 0: the position of its identifier among the
identifiers of every item, sorted. The same items give the same indices on
every side. Use the index in tables and hot paths, never on disk.

An item derived from the resource of another type, such as the item of a
block, gives the identifier of its source in `ItemType.DerivedFrom`. nItems
does not know the source type.

The [placeholder item](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#placeholder-item),
`IItemRegistry.Placeholder`, stands for the items that the context lacks.

### Item components

A component holds data that a stack may change for itself, such as the
nourishment of a food or the durability of a tool. Its type is defined in
code and registered by a module, under a name that starts with the
identifier of that module. Items declare their default values in their
`.nof` file, and the registry converts them once, when it freezes:

```csharp
public sealed record Edible(int Food, long Duration);

public void Initialize(ModuleContext context)
{
    IItemRegistry items = context.Resolve<IItemRegistry>();
    _edible = items.RegisterComponent(
        context,
        "example.food.edible",
        values => new Edible(values.GetInt("Food"), values.GetTicks("Duration", fallbackSeconds: 1.6)),
        EqualityComparer<Edible>.Default);
}
```

- The reader receives `ComponentValues`: typed reads by name (`GetInt`,
  `GetFloat`, `GetBool`, `GetString`, `GetObjectId`, `GetVector`,
  `GetElement`), with or without a fallback. A value that the reader never
  reads, of the wrong type, missing, or written twice fails the load with the
  position of the value. `Error` builds the exception of a rule of the
  component.
- `GetTicks` reads a duration in seconds and converts it at the tick rate of
  the distribution: definitions do not depend on it.
- The equality decides whether two stacks merge. Values are immutable:
  `ItemComponents.With` and `Without` return a new set.
- A component marked `optional="true"` is ignored when its module is
  declared by the distribution and not active in the context.

### Persistent item components

A component type that stacks may change for themselves gives a protobuf
message, from a `.proto` file of the `Schemas` folder of its module, and a
converter. The same message carries the value in a save and on the network:

```csharp
_engraving = items.RegisterComponent(
    context,
    "example.arms.engraving",
    values => new Engraving(values.GetString("Text")),
    EqualityComparer<Engraving>.Default,
    new EngravingConverter(),
    version: 1);

public sealed class EngravingConverter : IItemComponentConverter<Engraving, EngravingRecord>
{
    public EngravingRecord Write(Engraving value) => new() { Text = value.Text };

    public Engraving Read(EngravingRecord message, uint version) => new(message.Text);
}
```

- The version, at least 1, is stored with each value; raise it when the
  meaning of the message changes, and `Read` receives the version that wrote
  a value.
- The converter may run in a background job: it reads its arguments only.
- `WriteValue` and `ReadValue` turn a value into the bytes of its message and
  back; the module that stores stacks calls them.
- A type registered without a converter is not serializable
  (`IsSerializable` is false): a stack that changes it cannot be saved or
  sent, and `WriteValue` throws `ItemComponentNotSerializableException`. A
  component that no stack changes needs no converter.
- `ItemComponents.WithValue` and `ItemComponentType.AreEqual` set and compare
  values without knowing their C# type.

The guide [Declare a persistent item
component](https://github.com/NobaraEngine/docs/blob/main/guides/declare-a-persistent-item-component.md) walks
through it.

### Usage

A module attaches a handler to a component type and a kind of interaction.
The handler may come from another module than the one that registered the
type, if it depends on it:

```csharp
usage.AddHandler(context, _edible, usage.Use, new EatHandler(), priority: 0);

public sealed class EatHandler : IItemHandler<Edible>
{
    public UseResult Use(in ItemUse<Edible> use) => UseResult.Prolong(use.Value.Duration);

    public void UseFinished(in ItemUse<Edible> use)
    {
        // Feed the actor; consume the item through the module that stores it.
    }
}
```

The controller of the player, in stage `Intents` of nGame, or an artificial
intelligence calls the service on the server:

```csharp
UseOutcome outcome = usage.UseItem(new ItemActor(entity, dimension), new ItemStackView(item, components), usage.Use, UseTarget.None);
```

- The handlers of the components of the stack for that kind run by
  decreasing priority; at equal priority, in the load order of their
  modules, then by the name of their component, then in the order they were
  added. The first that answers `Handled` or `Prolong` stops the others;
  `Pass` lets the next one run.
- A stack with the default components of its item takes the handlers that
  the registry computed for that item. A stack with its own components goes
  through every handler of the kind, which is slower.
- The service never changes the stack. Which input triggers which kind is
  up to the game.
- A handler added after the registry froze rebuilds the tables at once.
  Disposing its `ItemHandlerHandle` removes it.
- A handler that throws is reported with `ModuleContext.ReportFault` on its
  module: its error policy applies, and the next handler runs.

The four standard kinds are `Use`, `UseOnBlock`, `UseOnEntity`, and `Attack`.
A module declares more, such as `example.bows.reload`, with
`DeclareInteraction` while it initializes.

### Prolonged uses

A handler that answers `UseResult.Prolong(duration, everyTick)` starts a
prolonged use, such as eating or drawing a bow. The tick system
`nobara.items.prolonged_uses`, in stage `Schedule` after the scheduler,
times it on the dimension clock of the actor, and calls the handler:

| Method | When |
| --- | --- |
| `UseTick` | At each tick of the use, when the handler asked for it. |
| `UseFinished` | Once the duration has elapsed on the clock. A jump of the clock ends the use at the next tick. |
| `UseInterrupted` | When `Interrupt` is called, when the actor starts another prolonged use (`Replaced`), when the dimension of the actor loses its clock, or when the handler is removed. |

An actor has one prolonged use at a time. The pause and a frozen dimension
suspend it: its clock does not move.

### Predicted handlers

On a client connected to a server, the server decides the uses. A handler
added with `predicted: true` is replayed by the client too, ahead of the
server, to show the use at once: the start of a prolonged use, the sound of
eating. `IsPredicting` tells that the context is such a client; `UseItem` then
runs the predicted handlers alone, and `ItemUse<T>.IsPredicted` is set in
every call, including the calls of a prolonged use the handler started:

```csharp
usage.AddHandler(context, _edible, usage.Use, new EatHandler(), predicted: true);

public void UseFinished(in ItemUse<Edible> use)
{
    if (use.IsPredicted)
    {
        return;   // the server feeds the actor and consumes the item
    }

    // ...
}
```

- A predicted handler changes nothing the server owns, such as a stack in
  an inventory: what the server decides reaches the client by replication.
- The game sends the use to its server by its own means, such as an input
  that its rules read on the server, where every handler runs. The
  placement of a block item is the exception: nVoxel adds the handler of
  `nobara.blocks.placeable` as predicted, and turns the placement into a
  request to the server ([nVoxel](../nVoxel/README.md#provisional-changes)).
- Without nNetwork, on a server, or on a client without a connection, every
  handler runs, and none is told it predicts.

### Tags

Item tags are resolved by the core and turned into sets of indices.
`TryGetTag` takes `#example.meat` or `#item:example.meat`;
`ItemType.HasTag` and `ItemTag.Contains` allocate nothing.

### Network

When nNetwork is present (an optional dependency), nItems registers the
[session index table](../nNetwork/README.md#session-index-tables) `items.types`: every item type, by its index, written as its object
identifier. A server sends it at each connection, and a client decodes the item
indices of the server with it. nItems also reads from nNetwork whether its
context is a client connected to a server ([predicted handlers](#predicted-handlers)).

### The look of an item

nItems.Renderer shows an item as the first of these that it has:

1. the model of its `<Visual>`: the mesh of the resource, as it is;
2. the block it places, for an item with the component
   `nobara.blocks.placeable`, in the state that the component names: the
   default state of the block unless the item gives another. The mesh is that
   of the block in the world, with its textures, its tint, and its opacity,
   and every face showing;
3. the sprite of its `<Visual>`, as an [extruded
   sprite](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#extruded-sprite).

An item with none of them, or whose resource is missing, has no mesh: a warning
names it the first time it is asked for, and its icon is a magenta and black
checker. The [placeholder item](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#placeholder-item)
is shown as a sprite with this checker.

Blocks and sprites are centered on the origin, and the cell of a block or the
longest side of a sprite measures 1; a sprite stands in the XY plane and faces
+Z. A model keeps the size and the placement of its file:
`RenderMesh.BoundsMin` and `BoundsMax` tell how to place it. The item of a
multi-block shows all its cells, with the cell of its origin centered.

The extrusion draws the image on the front and on the back, cut out by its
alpha, and adds a side along each edge between an opaque texel and a
transparent one, inside holes too. The keys `itemsrenderer.alphaThreshold` and
`itemsrenderer.spriteThickness` set which texels are opaque and how thick the
sprite is; the default thickness is one texel of a sprite of 16 texels.

The materials of blocks and sprites use the shader
`shader:nobara.items.renderer.item`, which any pipeline that draws the
materials of nRenderer can draw. It shades the faces by their direction as the
faces of blocks are, without the light of the world.

### Icons

An [item icon](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#item-icon) is drawn the first
time `GetIcon` asks for it, then kept. `GetIcon` returns at once: until the icon is drawn, it
shows a provisional image, a dim square, and `IsReady` is `false`. At most
`itemsrenderer.iconsPerFrame` icons are drawn in a frame, in a pass of the
render graph at the insertion point of the user interface, before the engines of
user interface.

| Look | Icon |
| --- | --- |
| Block | Seen from above a corner, 45 degrees around and 30 degrees up, without perspective, its front (-Z) on the left. A block smaller than its cell keeps its proportions. |
| Model | Seen from its front (+Z), 30 degrees to the side and 20 degrees up, without perspective, framed on its bounding box. |
| Sprite | Its image, flat, without shading, over the whole icon. |

Icons are layers of texture arrays, `Rgba8UnormSrgb`, one mip level. An array
is allocated whole, with up to 256 layers and 16 MiB: 4 MiB for 256 icons of
64 pixels, and 16 MiB for 16 icons of 512 pixels. The first row of a
layer is the top of the icon. The background is transparent and the colors are
multiplied by alpha: blend them with the factors one and one minus the source
alpha.

[Show an item](https://github.com/NobaraEngine/docs/blob/main/guides/show-an-item.md) walks through both uses.

In development mode, a hot reload of an item, or of the texture, the model, the
material, or the block it shows makes its mesh and its icon again. The icon
keeps its layer and its image until then; `Version` counts the changes.

### Turning icons

`CreateTurningIcon` gives a [turning
icon](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#turning-icon), for an item that a user
interface puts forward, such as the selected slot of an inventory. nItems.Renderer
knows nothing of the selection: the caller sets `Item` and `Angle`, at the
speed it wants, and disposes the icon.

- `Texture` and `Layer` are sampled as those of a still icon. Until the item is
  drawn, after the creation or a change of `Item`, they are those of its still
  icon, and `IsReady` is `false`.
- The angle is in radians around the vertical axis, counterclockwise seen from
  above. At 0, the item is seen from the same side as in its still icon.
- The scale is the same at every angle, and keeps the item whole. A cube has the
  size of its still icon; a model may be smaller.
- The light stays in place while the item turns.
- A sprite turns as an extruded sprite, lit as its image when it faces the
  viewer. An item that shows nothing keeps its checker, which does not turn.
- The image is drawn again in a frame where the item, its angle, or its
  resources changed, and only then, outside the limit of
  `itemsrenderer.iconsPerFrame`. An angle set while the user interface is built
  shows in the next frame.
- Each turning icon has an image and buffers of its own. Create one for each
  item that turns at the same time, and change its `Item` rather than creating
  another.

In development mode, the item under the mouse turns in the window `Item icons`.

## Events

None.

## Configuration

nItems:

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `items.defaultMaxStack` | distribution | int | `64` | 1 to … | both |
<!-- nobara:generated:end -->

nItems.Renderer:

<!-- nobara:generated:begin configuration nobara.items.renderer -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `itemsrenderer.alphaThreshold` | distribution | float | `0.5` | 0.004 to 1 | client |
| `itemsrenderer.iconSize` | distribution | int | `64` | 16 to 512 | client |
| `itemsrenderer.iconsPerFrame` | distribution | int | `4` | 1 to 64 | client |
| `itemsrenderer.spriteThickness` | distribution | float | `0.0625` | 0.001 to 1 | client |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `itemsrenderer.iconSize` | The width and the height of icons, in pixels. Give the size at which the user interface shows them. |
| `itemsrenderer.iconsPerFrame` | The largest number of icons drawn in one frame. |
| `itemsrenderer.spriteThickness` | The thickness of extruded sprites, where their longest side measures 1. |
| `itemsrenderer.alphaThreshold` | The alpha from which a texel of a sprite is opaque in its mesh. An icon keeps every alpha. |

These keys are read when the module starts.

## Resources

The resource type `Item`, described in [its
reference](https://github.com/NobaraEngine/docs/blob/main/reference/formats/item.md), and the placeholder,
`item:nobara.placeholder`, which has no component and no limit to its stacks: an
override cannot change that. The plugin of the type, `Nobara.Items.Build`, checks what the schema cannot: a `<Visual>` without
model or sprite (`NITM001`), and a component declared twice (`NITM002`). The
registry of the type accepts tags.

In development mode, nItems applies reloaded items in place, at the next
frame: native fields, component values, look, and tags. The `ItemType` and
`ItemTag` objects stay the same, and the handler tables are rebuilt before
the next tick. An item added or removed, or a value that fails its checks, is
refused with a warning and needs a restart of the context.

nItems.Renderer provides the shader `shader:nobara.items.renderer.item` and the
texture of the placeholder, `texture:nobara.items.renderer.placeholder`.

## Constraints

- Use the services on the loop thread of the context.
- `UseItem`, `Interrupt`, `TryGetProlongedUse`, `ItemComponents.TryGet`,
  `ItemType.HasTag`, and the timing of the prolonged uses allocate nothing.
  The methods of `IItemHandler<T>` are hot path code, checked by the engine
  analyzers.
- Registering, converting, and rebuilding tables allocate; they happen while
  modules initialize, when nItems starts, and when resources reload.
- nItems keeps no static state: each context has its own registry.
- Use `IItemVisuals` on the loop thread of the client context, from the start
  of nItems.Renderer on. The first request of an item makes its mesh, which
  allocates; the next ones allocate nothing.
- Sample an icon in a pass at the insertion point of the user interface, with
  a rank above `ItemsRendererModule.IconOrder`.

## Known limitations

- Item stacks, their storage, and their transactions are not part of nItems:
  see [nStorage](../nStorage/README.md).
- The mesh and the icon of an item are those of its type: a component that a
  stack changes does not show.
- A block item is shown as its block even when it declares a sprite; a
  `<Model>` replaces the block.
- The icon of a model keeps the parameters `Albedo`, `Color`, and `AlphaCutoff`
  of its materials: the rest of a shader does not show in it.
- A turning icon turns around the vertical axis only, and a sprite loses its
  partial alphas in it.
- Icons are drawn without antialiasing, and an item in the world is not lit.
- The outline of an extruded sprite whose texture is filtered linearly is
  smoothed, while its sides follow the texels.
- A predicted use is not undone when the server refuses it: the handler
  shows it, and the replication corrects what the server owns. The service
  sends no event on the event bus.
- An item added or removed by a reload needs a restart of the context.
- Durations are converted at the tick rate of the time they are loaded: a
  change of the tick rate while the game runs does not convert them again.
- A duration of 0 seconds reads as 0 ticks, which `UseResult.Prolong`
  refuses: a handler answers `Handled` for such a value.
- The items are read from the start of nItems on: a module cannot read them
  while it initializes.
- A handler added or removed after the registry froze rebuilds the tables at
  once, even during the tick.
