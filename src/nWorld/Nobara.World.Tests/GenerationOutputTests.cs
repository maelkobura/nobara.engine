// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>What a module brings into the world with the blocks: values of the stages, put in a channel of the chunk.</summary>
public sealed class GenerationOutputTests
{
    private static readonly GenerationData<ushort> Marks = new("example.play.marks", Chunk.Volume);
    private static readonly GenerationData<byte> Unwritten = new("example.play.unwritten", 1);

    private static void Write(StageList stages) => stages
        .Add("example.terrain.one", new StageOptions { Writes = [GenerationData.Blocks, Marks] }, _ => new ActionStage(static (in StageChunk chunk) => chunk.Write(Marks).Fill(1)))
        .Add("example.terrain.two", new StageOptions { HorizontalRadius = 1, Reads = [Marks], Writes = [Marks] }, _ => new ActionStage(static (in StageChunk chunk) => chunk.Write(Marks)[5] += (ushort)(chunk.Read(Marks, 1, 0, 0)[5] + 6)));

    private static GeneratedWorld Start(Action<ModuleContext, IGeneratorRegistry, DenseChannelDefinition> register, DenseChannelDefinition channel, F.Policy policy = F.Policy.Stop) => new(w =>
    {
        w.Declare = Write;
        w.Harness.PlayPolicy = policy;
        w.Harness.OnPlayInitialize = context =>
        {
            context.Resolve<IChunkSerialization>().Declare(context, channel);
            register(context, context.Resolve<IGeneratorRegistry>(), channel);
        };
    });

    private static DenseChannelDefinition Channel() => new("example.play.marks", DenseChannelBits.Sixteen);

    private static ushort Mark(GeneratedWorld world, DenseChannelDefinition channel, ChunkCoordinate at, int index)
    {
        Assert.True(world.Terrain.Storage.TryGetChunk(at, out Chunk? chunk));
        return (ushort)chunk!.GetChannel(channel, index);
    }

    [Fact]
    public void TheLastValuesEnterTheWorldWithTheBlocks()
    {
        DenseChannelDefinition channel = Channel();
        using GeneratedWorld world = Start(
            (context, generators, definition) =>
            {
                _ = generators.RegisterOutput(context, Marks, (values, content) =>
                {
                    for (int i = 0; i < 8; i++) content.SetChannel(definition, i, values[i]);
                });
                _ = generators.RegisterOutput(context, Unwritten, (_, _) => throw new InvalidOperationException("No stage writes it."));
            },
            channel);
        world.Load(new(0, 0, 0), new(0, 5, 0));

        Assert.Equal((1, 8), (Mark(world, channel, default, 4), Mark(world, channel, default, 5)));

        // No stage runs above the band.
        Assert.Equal(0, Mark(world, channel, new(0, 5, 0), 4));
    }

    [Fact]
    public void AWithdrawnOutputWritesNothing()
    {
        DenseChannelDefinition channel = Channel();
        using GeneratedWorld world = Start((context, generators, unused) => generators.RegisterOutput(context, Marks, (_, _) => throw new InvalidOperationException("Withdrawn.")).Dispose(), channel);
        world.Load(default(ChunkCoordinate));
        Assert.Equal(0, Mark(world, channel, default, 5));
    }

    [Fact]
    public void AModuleWhoseOutputThrowsIsTurnedOffAndTheWorldGoesOn()
    {
        DenseChannelDefinition channel = Channel();
        using GeneratedWorld world = Start((context, generators, unused) => { _ = generators.RegisterOutput(context, Marks, (_, _) => throw new InvalidOperationException("The marks are lost.")); }, channel, F.Policy.Disable);
        world.Hold(default);
        world.RunUntil(() => !world.Harness.PlayContext.IsModuleActive(WorldHarness.PlayId));
        Assert.Contains(world.Harness.Log.Entries, e => e.Message.Contains("The marks are lost.", StringComparison.Ordinal) || e.Exception?.Message.Contains("The marks are lost.", StringComparison.Ordinal) == true);

        world.LetGo();
        world.Tick(5);
        world.Load(new ChunkCoordinate(3, 0, 0));
        Assert.Equal(0, Mark(world, channel, new(3, 0, 0), 5));
    }

    [Fact]
    public void AKindOfValueHasOneHandlerAndNotThoseOfNWorld()
    {
        using GeneratedWorld world = Start(
            (context, generators, unused) =>
            {
                _ = generators.RegisterOutput(context, Marks, static (_, _) => { });
                Assert.Throws<ArgumentException>(() => generators.RegisterOutput(context, Marks, static (_, _) => { }));
                Assert.Throws<ArgumentException>(() => generators.RegisterOutput(context, GenerationData.Blocks, static (_, _) => { }));
                Assert.Throws<ArgumentException>(() => generators.RegisterOutput(context, GenerationData.Biomes, static (_, _) => { }));
            },
            Channel());
        Assert.Throws<InvalidOperationException>(() => world.Context.Resolve<IGeneratorRegistry>().RegisterOutput(world.Context, Unwritten, static (_, _) => { }));
    }
}
