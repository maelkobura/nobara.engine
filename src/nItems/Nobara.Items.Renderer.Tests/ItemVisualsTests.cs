// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Debug;
using Nobara.Graphics;
using Nobara.Items;
using Nobara.Items.Renderer.Tests.Samples;
using Nobara.Items.Renderer.Tests.Support;
using Nobara.Renderer;

namespace Nobara.Items.Renderer.Tests;

/// <summary>The look chosen for each item, its mesh, and the cache of icons, on a fake graphics backend.</summary>
public sealed class ItemVisualsTests : IDisposable
{
    private readonly ItemsRendererHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private ItemMesh Mesh(string name) => _harness.Visuals.GetMesh(_harness.Item(name));

    private ItemIcon Icon(string name) => _harness.Visuals.GetIcon(_harness.Item(name));

    [Theory]
    [InlineData("apple", ItemLook.Sprite)]
    [InlineData("hammer", ItemLook.Model)]
    [InlineData("stone", ItemLook.Block)]
    [InlineData("sketchedstone", ItemLook.Block)]
    [InlineData("modeledstone", ItemLook.Model)]
    [InlineData("idea", ItemLook.None)]
    [InlineData("ghost", ItemLook.None)]
    public void AModelWinsOverABlockAndABlockOverASprite(string item, ItemLook expected)
    {
        _harness.Start();

        ItemMesh mesh = Mesh(item);

        Assert.Equal(expected, mesh.Look);
        Assert.Equal(expected == ItemLook.None, mesh.Mesh is null);
        Assert.Same(mesh, Mesh(item));
        Assert.Equal(expected == ItemLook.None ? 1 : 0, _harness.Warnings.Count(w => w.Contains($"'item:example.pack.{item}'", StringComparison.Ordinal) && w.Contains("shows nothing", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("stone", ItemLook.None)]
    [InlineData("sketchedstone", ItemLook.Sprite)]
    [InlineData("apple", ItemLook.Sprite)]
    public void WithoutTheVoxelRendererABlockItemNeedsALookOfItsOwn(string item, ItemLook expected)
    {
        _harness.WithVoxelRenderer = false;
        _harness.Start();

        Assert.Equal(expected, Mesh(item).Look);
        Assert.Equal(expected == ItemLook.None, _harness.Warnings.Any(w => w.Contains("needs nVoxel.Renderer", StringComparison.Ordinal)));
    }

    [Fact]
    public void EveryItemOfThePackHasAnIconAndTheUnknownItemALook()
    {
        _harness.Start();
        IItemRegistry items = _harness.Context.Resolve<IItemRegistry>();
        foreach (ItemType item in items.Items)
        {
            _harness.Visuals.GetIcon(item);
        }

        _harness.Frame(items.Items.Count);

        Assert.All(items.Items, item => Assert.True(_harness.Visuals.GetIcon(item).IsReady, item.ObjectId));
        Assert.Equal(ItemLook.Sprite, _harness.Visuals.GetMesh(items.Placeholder).Look);
        Assert.Equal(new ItemVisualStatistics(items.Items.Count, items.Items.Count, 0, items.Items.Count, 1), _harness.Visuals.Statistics);
        Assert.Equal(items.Items.Count, items.Items.Select(i => _harness.Visuals.GetIcon(i).Layer).Distinct().Count());
    }

    [Fact]
    public void TheMeshOfABlockIsCenteredWithAMaterialForEachTextureAndTint()
    {
        _harness.Start();

        RenderMesh mesh = Mesh("grass").Mesh!;

        Assert.Equal((new Vector3(-0.5f), new Vector3(0.5f)), (mesh.BoundsMin, mesh.BoundsMax));
        Assert.Equal(["texture:example.pack.dirt", "texture:example.pack.white"], mesh.Submeshes.Select(p => p.Material!.Textures["Albedo"].ObjectId).Order());
        Assert.All(mesh.Submeshes, p => Assert.Equal(ItemMaterials.ShaderId, p.Material!.Shader.ObjectId));
        Assert.Equal(MaterialMode.Transparent, Assert.Single(Mesh("glass").Mesh!.Submeshes).Material!.Mode);
        Assert.Equal(MaterialMode.Cutout, Assert.Single(Mesh("leaves").Mesh!.Submeshes).Material!.Mode);
    }

    [Fact]
    public void AModelIsTheMeshOfItsResource()
    {
        _harness.Start();

        Assert.Same(_harness.Resources.GetMesh("mesh:example.pack.hammer"), Mesh("hammer").Mesh);
    }

    [Fact]
    public void ASpriteHasTheThicknessAndTheThresholdOfTheDistribution()
    {
        _harness.Settings[ItemsRendererSettings.SpriteThickness] = "0.5";
        _harness.Settings[ItemsRendererSettings.AlphaThreshold] = "0.01";
        _harness.Start();

        Assert.Equal(0.25f, Mesh("apple").Mesh!.BoundsMax.Z);
        Assert.Equal(ItemLook.Sprite, Mesh("ghost").Look);
    }

    [Fact]
    public void AnIconIsDrawnOnceHoweverOftenItIsAskedFor()
    {
        _harness.Start();
        _harness.Frame(3);

        ItemIcon icon = Icon("stone");
        Assert.False(icon.IsReady);
        Assert.Equal(TextureDimension.Texture2DArray, icon.Texture.Dimension);
        Texture provisional = icon.Texture;
        Assert.Same(icon, Icon("stone"));
        _harness.Frame();

        Assert.True(icon.IsReady);
        Assert.NotSame(provisional, icon.Texture);
        Assert.Equal(1, icon.Version);
        Icon("stone");
        _harness.Frame(5);
        Assert.Equal(1, _harness.Visuals.Statistics.Drawn);
        Assert.Equal(1, icon.Version);
    }

    [Fact]
    public void AFrameDrawsAFewIconsAtMost()
    {
        _harness.Settings[ItemsRendererSettings.IconsPerFrame] = "2";
        _harness.Settings[ItemsRendererSettings.IconSize] = "32";
        _harness.Start();
        foreach (string item in (string[])["apple", "hammer", "stone", "glass", "leaves"])
        {
            Icon(item);
        }

        var ready = new List<int>();
        for (int i = 0; i < 3; i++)
        {
            _harness.Frame();
            ready.Add(_harness.Visuals.Statistics.Icons);
        }

        Assert.Equal([2, 4, 5], ready);
        Assert.Equal(32, _harness.Visuals.IconSize);
        Assert.Equal((32, 32), (Icon("apple").Texture.Width, Icon("apple").Texture.Height));
    }

    [Fact]
    public void AReloadedTextureChangesTheItemsThatShowItOnly()
    {
        _harness.Start();
        ItemIcon apple = _harness.ReadyIcon("apple"), stone = _harness.ReadyIcon("stone"), hammer = _harness.ReadyIcon("hammer");
        ItemMesh mesh = Mesh("apple");
        RenderMesh before = mesh.Mesh!;
        int vertices = before.VertexCount;
        int layer = apple.Layer;

        _harness.Images["apple"] = Png.Solid(8, 8, 0, 0, 255, 255);
        _harness.Reload();
        _harness.Frame();

        Assert.Equal((2, 1, 1), (apple.Version, stone.Version, hammer.Version));
        Assert.Equal(layer, apple.Layer);
        Assert.True(apple.IsReady);
        Assert.Equal(1, mesh.Version);
        Assert.Same(before, mesh.Mesh);
        Assert.True(before.VertexCount < vertices);
    }

    [Fact]
    public void AReloadedBlockAModelAndAnItemAreDrawnAgain()
    {
        _harness.Start();
        ItemIcon stone = _harness.ReadyIcon("stone"), hammer = _harness.ReadyIcon("hammer"), idea = _harness.ReadyIcon("idea"), apple = _harness.ReadyIcon("apple");

        _harness.Hammer = Glb.Box(new Vector3(-0.5f), new Vector3(0.5f));
        _harness.Reload();
        _harness.Frame();
        Assert.Equal((2, 1), (hammer.Version, idea.Version));

        const string Before = "<CreateItem/></Content><Properties><RenderTexture>texture://Example/Pack/Stone";
        _harness.Content = _harness.Content.Replace(Before, Before.Replace("Pack/Stone", "Pack/Dirt", StringComparison.Ordinal), StringComparison.Ordinal);
        int version = stone.Version;
        _harness.Reload();
        _harness.Frame(2);
        Assert.True(stone.Version > version);
        Assert.Equal("texture:example.pack.dirt", Assert.Single(Mesh("stone").Mesh!.Submeshes).Material!.Textures["Albedo"].ObjectId);

        _harness.Content = _harness.Content.Replace("<Item><Name>Idea</Name><Content/></Item>", "<Item><Name>Idea</Name><Content><Visual><Sprite>texture://Example/Pack/Apple</Sprite></Visual></Content></Item>", StringComparison.Ordinal);
        _harness.Reload();
        _harness.Frame(2);
        Assert.Equal((ItemLook.Sprite, 2), (Mesh("idea").Look, idea.Version));
        Assert.Equal(1, apple.Version);
    }

    [Fact]
    public void AskingAgainAllocatesNothing()
    {
        _harness.Start();
        ItemType item = _harness.Item("stone");
        _harness.ReadyIcon("stone");
        IItemVisuals visuals = _harness.Visuals;
        visuals.GetMesh(item);

        // Other threads of the runtime may allocate on this one in a round; one clean round is enough.
        long allocated = long.MaxValue;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                visuals.GetMesh(item);
                visuals.GetIcon(item);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TheShopOfTheGuideShowsItsItems()
    {
        _harness.WithDebug = true;
        _harness.Start();
        IDebugUi ui = _harness.Context.Resolve<IDebugUi>();
        ItemType apple = _harness.Item("apple"), stone = _harness.Item("stone");
        new ShopModule().Start(_harness.Context);
        ui.AddWindow(_harness.Context, new DebugWindowOptions { Title = "Shelf", Kind = DebugWindowKind.Screen }, new ShelfWindow(ui, _harness.Visuals, [apple, stone]));
        _harness.Frame(4);

        Assert.Equal(1, _harness.Render.World.Count);
        Assert.Equal(2, _harness.Visuals.Statistics.Icons);

        // The item becomes a block: the pedestal follows.
        _harness.Content = _harness.Content.Replace("<Item><Name>Apple</Name><Content><Visual><Sprite>texture://Example/Pack/Apple</Sprite></Visual>", "<Item><Name>Apple</Name><Content><Visual><Model>mesh:example.pack.hammer</Model></Visual>", StringComparison.Ordinal);
        _harness.Reload();
        _harness.Frame(2);
        Assert.Equal(ItemLook.Model, Mesh("apple").Look);
        Assert.Same(Mesh("apple").Mesh, _harness.Render.MainView.Items[0].Mesh);
        Assert.DoesNotContain(_harness.Log.Entries, e => e.Level >= Core.Logging.LogLevel.Error);

        // It shows nothing anymore: neither does the pedestal.
        _harness.Content = _harness.Content.Replace("<Item><Name>Apple</Name><Content><Visual><Model>mesh:example.pack.hammer</Model></Visual>", "<Item><Name>Apple</Name><Content>", StringComparison.Ordinal);
        _harness.Reload();
        _harness.Frame(2);
        Assert.Equal(0, _harness.Render.World.Count);
    }

    [Fact]
    public void AnArrayOfLargeIconsHasFewerOfThem()
    {
        _harness.Settings[ItemsRendererSettings.IconSize] = "512";
        _harness.Start();

        Assert.Equal(16, _harness.ReadyIcon("apple").Texture.DepthOrLayers);
    }

    [Fact]
    public void TheIconsOfAFrameThatIsDroppedAreDrawnAgainInTheNext()
    {
        _harness.Policy = Formats.Policy.Log;
        _harness.Start();
        var failing = new FailingPass();
        _harness.Render.Insert(_harness.Context, RenderInsertionPoints.Ui, failing);
        _harness.Frame(2);
        ItemIcon stone = Icon("stone");

        failing.Fails = true;
        _harness.Frame();
        Assert.Equal(1, _harness.Visuals.Statistics.Drawn);

        // The usage validator of the fake device checks the barriers of the second draw.
        failing.Fails = false;
        _harness.Frame(3);
        Assert.Equal(2, _harness.Visuals.Statistics.Drawn);
        Assert.Equal((true, 0), (stone.IsReady, stone.Layer));
        Assert.Equal(1, _harness.Visuals.Statistics.Icons);
        Assert.Single(_harness.Log.Entries, e => e.Level >= Core.Logging.LogLevel.Error);
    }

    [Fact]
    public void AReloadedMaterialAndTheTextureOfABlockAreDrawnAgain()
    {
        _harness.Start();
        ItemIcon stone = _harness.ReadyIcon("stone"), hammer = _harness.ReadyIcon("hammer"), apple = _harness.ReadyIcon("apple");

        _harness.HammerColor = "0 1 0 1";
        _harness.Reload();
        _harness.Frame(2);
        Assert.True(hammer.Version > 1);
        int version = stone.Version;

        _harness.Images["stone"] = Png.Solid(16, 16, 0, 0, 255, 255);
        _harness.Reload();
        _harness.Frame(2);
        Assert.True(stone.Version > version);
        Assert.Equal(1, apple.Version);
    }

    [Fact]
    public void TheDebugWindowAsksForTheIconsItShows()
    {
        _harness.WithDebug = true;
        _harness.Start();
        _harness.Context.Resolve<IDebugUi>().IsOpen = true;
        _harness.Frame(2);
        Assert.Equal(0, _harness.Visuals.Statistics.Pending);

        _harness.Module.Debug!.SetOpen(true);
        _harness.Frame(10);

        Assert.True(_harness.Visuals.Statistics.Icons > 5);
        Assert.DoesNotContain(_harness.Warnings, w => w.Contains("Debug", StringComparison.Ordinal));
    }

    private sealed class FailingPass : IRenderInsertion, IRenderPass
    {
        public bool Fails { get; set; }

        public void Build(RenderGraphBuilder graph, in RenderInsertionPoint point) => graph.AddComputePass("example.failing", this).KeepAlive();

        public void Execute(RenderPassContext context)
        {
            if (Fails)
            {
                throw new InvalidOperationException("The pass of the test fails.");
            }
        }
    }
}
