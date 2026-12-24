# Show an item

This guide shows the items of a fictional shop: one on a pedestal in the
world, and the others as icons in a window. nItems.Renderer makes the mesh and
the icon; your module decides where they go. The code excerpts come from
`src/nItems/Nobara.Items.Renderer.Tests/Samples/Shop.cs`, which the tests of
nItems.Renderer run.

Prerequisites:

- a client module with dependencies on `nobara.items`,
  `nobara.items.renderer`, and `nobara.renderer`;
- items with a look: a `<Visual>` in [the `Item`
  resource](../reference/formats/item.md#visual), or the item of a block;
- for the items of blocks, a distribution with nVoxel.Renderer.

## Show the mesh in the world

`IItemVisuals.GetMesh` gives a mesh with its materials. Create an object of the
render world with it, in an extractor:

```csharp
internal sealed class Pedestal(IItemVisuals visuals, ItemType item, WorldTransform place) : IRenderExtractor
{
    private RenderObjectId _object;
    private int _version;

    public void Extract(RenderExtraction extraction)
    {
        ItemMesh look = visuals.GetMesh(item);
        if (look.Mesh is not { } mesh)
        {
            if (_object.IsValid)
            {
                extraction.World.Destroy(_object);
                _object = default;
            }

            return;
        }

        if (!_object.IsValid)
        {
            _object = extraction.World.Create(new RenderObjectDescription(mesh, place));
        }
        else if (_version != look.Version)
        {
            extraction.World.SetMesh(_object, mesh);
        }

        _version = look.Version;
    }
}
```

The mesh is `null` when the item shows nothing. In development mode, a hot
reload may give the item another mesh, or none: compare `Version`, as above.

Register the extractor when the module starts:

```csharp
    public void Start(ModuleContext context)
    {
        ItemType item = context.Resolve<IItemRegistry>().Get("item:example.pack.apple");
        IItemVisuals visuals = context.Resolve<IItemVisuals>();
        var place = WorldTransform.At(WorldPosition.FromBlocks(0, 0, -2));
        _registration = context.Resolve<IRenderer>().AddExtractor(context, new Pedestal(visuals, item, place));
    }
```

The cell of a block and the longest side of a sprite measure 1, and are
centered on the origin of the object. Scale the transform to show a smaller
item. Use the bounds of the mesh to place a model, or the item of a multi-block,
which shows all its cells.

## Show the icon in a user interface

`IItemVisuals.GetIcon` gives a layer of a texture array. With nDebug, a window
shows it with `ImGui.Image`:

```csharp
internal sealed class ShelfWindow(IDebugUi ui, IItemVisuals visuals, IReadOnlyList<ItemType> items) : IDebugWindow
{
    public void Draw(DebugWindow window)
    {
        foreach (ItemType item in items)
        {
            ItemIcon icon = visuals.GetIcon(item);
            ImGui.Image(ui.GetImage(icon.Texture, icon.Layer, premultiplied: true), new Vector2(visuals.IconSize));
            ImGui.SameLine();
            ImGui.Text(item.DisplayName);
        }
    }
}
```

Ask for the icon at each frame: until it is drawn, it gives the texture and
the layer of a provisional image. Ask only for the icons that the interface
shows, since each one is drawn at its first request.

Another engine of user interface samples the layer in its own pass:

- insert the pass at the insertion point of the user interface, with a rank
  above `ItemsRendererModule.IconOrder`;
- the first row of the layer is the top of the icon;
- blend with the factors one and one minus the source alpha: the colors are
  multiplied by alpha.

## Turn the icon of the selected item

`GetIcon` gives one image that everything shares. For the item that the player
selects, `IItemVisuals.CreateTurningIcon` gives an icon of its own, whose angle
your module sets at each frame:

```csharp
internal sealed class CounterWindow(IDebugUi ui, IItemVisuals visuals, IReadOnlyList<ItemType> items) : IDebugWindow, IDisposable
{
    private const float RadiansPerSecond = 1.5f;
    private TurningItemIcon? _selected;

    public void Select(ItemType item)
    {
        _selected ??= visuals.CreateTurningIcon(item);
        _selected.Item = item;
        _selected.Angle = 0;
    }

    public void Draw(DebugWindow window)
    {
        foreach (ItemType item in items)
        {
            nint image;
            if (_selected?.Item == item)
            {
                _selected.Angle = (_selected.Angle + (RadiansPerSecond * ImGui.GetIO().DeltaTime)) % MathF.Tau;
                image = ui.GetImage(_selected.Texture, _selected.Layer, premultiplied: true);
            }
            else
            {
                ItemIcon icon = visuals.GetIcon(item);
                image = ui.GetImage(icon.Texture, icon.Layer, premultiplied: true);
            }

            ImGui.Image(image, new Vector2(visuals.IconSize));
            if (ImGui.IsItemClicked())
            {
                Select(item);
            }
        }
    }

    public void Dispose() => _selected?.Dispose();
}
```

Keep one turning icon and change its `Item` when the selection changes: the
still icon shows until the new item is drawn. Read `Texture` and `Layer` at each
frame, and dispose the icon when your module stops, after its window.

## Choose the size of icons

The distribution sets the size of icons, in pixels, in `engine.nobara`. Give
the size at which the interface shows them:

```xml
<Set key="itemsrenderer.iconSize" value="96" />
```

## Check the result

Start the game in development mode, press F1, and open the window `Item icons`:
it shows every item, and how many icons are ready. The item under the mouse turns. A magenta and black checker
marks an item that shows nothing; the log says why.
