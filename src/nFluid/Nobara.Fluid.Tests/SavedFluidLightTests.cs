// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Fluid.Build;
using Nobara.Game;
using Nobara.Lighting;
using Nobara.Save;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>The light of the fluids of a chunk, saved with nSave beside them.</summary>
public sealed class SavedFluidLightTests
{
    private const string Lava = "<Fluid><Name>Lava</Name><Content><Mode>Levels</Mode></Content><Properties><LightEmission>14</LightEmission></Properties></Fluid>";

    private static readonly ChunkCoordinate[] Area = [.. from x in Enumerable.Range(0, 2) from y in Enumerable.Range(0, 2) select new ChunkCoordinate(x, y, 0)];

    private readonly MemoryStorageBackend _backend = new();

    [Fact]
    public void TheLightOfFluidsComesBackWithThemAndFollowsTheirProperties()
    {
        // The light is computed once, then taken back.
        (LightLevel[] saved, long computed) = Play(create: true, filter: 1);
        Assert.Equal((13, 0), (saved[At(10, 39)].Sky, saved[At(10, 30)].Sky));
        Assert.Equal(14, saved[At(40, 8)].Block);
        (LightLevel[] back, long restored) = Play(create: false, filter: 1);
        Assert.Equal(saved, back);
        Assert.True(restored < computed / 10, $"{restored} operations to take light back, and {computed} to compute it.");

        // The same fluid filters more: its light is computed again, as in a new world.
        (LightLevel[] murkier, _) = Play(create: false, filter: 3);
        Assert.Equal(11, murkier[At(10, 39)].Sky);
        Assert.Equal(new SavedFluidLightTests().Play(create: true, filter: 3).Light, murkier);
    }

    private static int At(int x, int y) => Index(x, y, 16);

    private static int Index(int x, int y, int z) => x + (64 * (z + (32 * y)));

    // One session, whose chunks are only loaded: the fluids stay where they are.
    private (LightLevel[] Light, long Operations) Play(bool create, int filter)
    {
        string water = $"<Fluid><Name>Water</Name><Content><Mode>Levels</Mode></Content><Properties><LightFilter>{filter}</LightFilter></Properties></Fluid>";
        using var harness = new SaveHarness { WithSession = true, Resources = SaveHarness.Compile(water + Lava, (typeof(FluidModule), new FluidPlugin())) };
        harness.Backends.Add(_backend);
        harness.Modules.Add(("nobara.lighting", typeof(LightingModule)));
        harness.Modules.Add(("nobara.fluid", typeof(FluidModule)));
        harness.ChooseWorld = saves =>
        {
            if (create) saves.CreateInNextSession("Alpha");
            else saves.OpenInNextSession("Alpha");
        };
        using Engine engine = harness.Start();
        Assert.True(harness.Context.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain));
        ILighting lighting = harness.Context.Resolve<ILighting>();
        IChunkLoading loading = harness.Context.Resolve<IChunkLoading>();
        foreach (ChunkCoordinate chunk in Area) loading.AddTicket(harness.Context, terrain!, chunk, TicketLevel.Loaded);
        long operations = 0;
        Settle();
        if (create)
        {
            Fill("water", 0, 63, 28, 39);
            Fill("lava", 40, 42, 8, 8);
            Settle();
            Task<SavePointResult> point = harness.Context.Resolve<IWorldSaves>().RequestPoint();
            harness.TickUntil(engine, () => point.IsCompleted);
            Assert.True(point.Result.Succeeded);
        }

        var light = new LightLevel[64 * 32 * 64];
        var copy = new LightSnapshot();
        foreach (ChunkCoordinate chunk in Area)
        {
            Assert.True(lighting.CopyFrozen(terrain!, chunk, copy));
            for (int i = 0; i < Chunk.Volume; i++) light[Index((chunk.X * 32) + (i & 31), (chunk.Y * 32) + (i >> 10), (i >> 5) & 31)] = copy.Get(i & 31, i >> 10, (i >> 5) & 31);
        }

        return (light, operations);

        void Settle()
        {
            harness.TickUntil(engine, () =>
            {
                operations += lighting.Backlog.LastTickOperations;
                return Array.TrueForAll(Area, c => terrain!.Storage.TryGetChunk(c, out _));
            });
            for (int i = 0; i < 3 || lighting.Backlog.Chunks > 0; i++)
            {
                harness.Tick(engine);
                operations += lighting.Backlog.LastTickOperations;
            }
        }

        void Fill(string name, int fromX, int toX, int fromY, int toY)
        {
            Assert.True(harness.Context.Resolve<IFluidRegistry>().TryGet($"fluid:example.save.{name}", out Fluid? fluid));
            IFluidLayer layer = harness.Context.Resolve<IFluidLayer>();
            for (int y = fromY; y <= toY; y++)
            {
                for (int z = 0; z < 32; z++)
                {
                    for (int x = fromX; x <= toX; x++) Assert.True(layer.Set(terrain!, new BlockCoordinate(x, y, z), new FluidCell(fluid!, 255, isSource: true)));
                }
            }
        }
    }
}
