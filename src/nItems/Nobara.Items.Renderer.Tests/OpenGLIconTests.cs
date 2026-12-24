// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Graphics;
using Nobara.Items.Renderer.Tests.Support;
using Nobara.Renderer;
using Nobara.Core.Mathematics;

namespace Nobara.Items.Renderer.Tests;

/// <summary>
/// Draws icons and meshes of items with OpenGL. The icons are compared with
/// the images of <c>References/</c>: a test that fails writes what it drew to
/// the folder <c>Actual</c> of its output, to look at it, or to copy it there
/// when the change is wanted.
/// </summary>
[Trait("Category", "GPU")]
[Collection(nameof(GpuCollection))]
public sealed class OpenGLIconTests : IDisposable
{
    private const int Size = 64;

    private readonly ItemsRendererHarness _harness = new(gpu: true);

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData("apple")]
    [InlineData("hammer")]
    [InlineData("stone")]
    [InlineData("grass")]
    [InlineData("furnace")]
    [InlineData("glass")]
    [InlineData("leaves")]
    [InlineData("idea")]
    public void AnIconMatchesItsReference(string item)
    {
        _harness.Start();

        byte[] pixels = Read(_harness.ReadyIcon(item));

        string actual = Path.Combine(AppContext.BaseDirectory, "Actual", item + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(actual)!);
        File.WriteAllBytes(actual, Png.Image(Size, Size, (x, y) =>
        {
            int i = ((y * Size) + x) * 4;
            return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
        }));
        string reference = Path.Combine(AppContext.BaseDirectory, "References", item + ".png");
        Assert.True(File.Exists(reference), $"No reference; the icon drawn is {actual}.");
        byte[] expected = Png.Read(File.ReadAllBytes(reference));

        // Drivers round colors and place edges differently: 3 levels of difference are ignored, and 1.5 % of the pixels may differ more.
        int different = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (Enumerable.Range(i, 4).Any(c => Math.Abs(pixels[c] - expected[c]) > 3))
            {
                different++;
            }
        }

        Assert.True(different <= Size * Size * 15 / 1000, $"{different} pixels differ from {reference}; the icon drawn is {actual}.");
        Assert.DoesNotContain(_harness.Log.Entries, e => e.Level >= Core.Logging.LogLevel.Error);
    }

    [Fact]
    public void ASpriteIconIsItsImageWithMultipliedColors()
    {
        _harness.Start();

        byte[] pixels = Read(_harness.ReadyIcon("apple"));

        // Eight pixels per texel, the first row of the image in the first row of the layer.
        Assert.Equal([0, 200, 0, 255], Pixel(4, 4));
        Assert.Equal([0, 0, 0, 0], Pixel(60, 4));
        Assert.Equal([0, 0, 0, 0], Pixel(32, 32));
        Assert.Equal([220, 30, 30, 255], Pixel(12, 12));

        // Yellow at the alpha 100/255, multiplied in linear space.
        byte[] corner = Pixel(60, 60);
        Assert.Equal(100, corner[3]);
        Assert.InRange(corner[0], 166, 170);

        byte[] Pixel(int x, int y) => pixels[(((y * Size) + x) * 4)..(((y * Size) + x + 1) * 4)];
    }

    [Theory]
    [InlineData("stone")]
    [InlineData("grass")]
    [InlineData("apple")]
    [InlineData("hammer")]
    public void ATurningIconStartsAsTheStillOneThenShowsTheOtherSides(string item)
    {
        _harness.Start();
        byte[] still = Read(_harness.ReadyIcon(item));
        using TurningItemIcon turning = _harness.Visuals.CreateTurningIcon(_harness.Item(item));
        var shots = new List<byte[]>();
        foreach (float degrees in (float[])[0, 35, 90, 180])
        {
            turning.Angle = float.DegreesToRadians(degrees);
            _harness.Frame();
            Assert.True(turning.IsReady);
            byte[] pixels = Read(turning.Texture, turning.Layer);
            shots.Add(pixels);
            string actual = Path.Combine(AppContext.BaseDirectory, "Actual", $"{item}-{degrees}.png");
            Directory.CreateDirectory(Path.GetDirectoryName(actual)!);
            File.WriteAllBytes(actual, Png.Image(Size, Size, (x, y) =>
            {
                int i = ((y * Size) + x) * 4;
                return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
            }));
        }

        // A model may be smaller, to stay whole at every angle, and a sprite loses its partial alphas: one texel of the apple.
        if (item != "hammer")
        {
            Assert.InRange(Different(still, shots[0]), 0, Size * Size * 4 / 100);
        }

        Assert.True(Different(shots[0], shots[1]) > Size * Size / 50, "The item did not turn.");
        Assert.All(shots, s => Assert.Contains(Enumerable.Range(0, Size * Size), i => s[(i * 4) + 3] == 255));
        Assert.DoesNotContain(_harness.Log.Entries, e => e.Level >= Core.Logging.LogLevel.Error);

        static int Different(byte[] a, byte[] b) =>
            Enumerable.Range(0, a.Length / 4).Count(p => Enumerable.Range(p * 4, 4).Any(c => Math.Abs(a[c] - b[c]) > 6));
    }

    [Fact]
    public void TheMeshOfAnItemIsDrawnInTheWorld()
    {
        _harness.Start();
        GraphicsDevice device = _harness.Device;
        using Texture color = device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Rgba8Unorm, Size, Size, TextureUsage.RenderTarget | TextureUsage.Sampled));
        _harness.Render.MainView.SetTarget(color);
        RenderMesh apple = _harness.Visuals.GetMesh(_harness.Item("apple")).Mesh!;
        _harness.Render.AddExtractor(_harness.Context, new OneObject(apple));
        _harness.Frame(2);

        var pixels = new byte[Size * Size * 4];
        device.ReadTexture(color, TextureRegion.Whole(color), pixels);

        // The apple faces the camera one block away: red around its hole, where the sky shows.
        (byte R, byte G, byte B) ring = Pixel(32 + 16, 32), hole = Pixel(32, 32);
        Assert.True(ring.R > 120 && ring.B < 80, ring.ToString());
        Assert.True(hole.B > hole.R, hole.ToString());

        (byte R, byte G, byte B) Pixel(int x, int y)
        {
            int i = ((y * Size) + x) * 4;
            return (pixels[i], pixels[i + 1], pixels[i + 2]);
        }
    }

    private byte[] Read(ItemIcon icon) => Read(icon.Texture, icon.Layer);

    private byte[] Read(Texture texture, int layer)
    {
        var pixels = new byte[Size * Size * 4];
        _harness.Device.ReadTexture(texture, TextureRegion.Whole(texture, layer: layer), pixels);
        return pixels;
    }

    private sealed class OneObject(RenderMesh mesh) : IRenderExtractor
    {
        private bool _created;

        public void Extract(RenderExtraction extraction)
        {
            if (!_created)
            {
                _created = true;
                extraction.World.Create(new RenderObjectDescription(mesh, WorldTransform.At(WorldPosition.FromBlocks(0, 0, -1))));
            }
        }
    }
}
