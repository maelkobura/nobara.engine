// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests.Samples;

public sealed class DunesTests
{
    [Fact]
    public void TheGeneratorOfTheGuideMakesTheSameWorldInAnyOrder()
    {
        ChunkCoordinate[] chunks = GeneratedWorld.Box(1, 0, 1);
        using GeneratedWorld first = Start();
        Dictionary<ChunkCoordinate, string> expected = first.Load(chunks);
        foreach (string block in new[] { "stone", "grass", "ore" }) Assert.Contains(chunks, c => first.States(c).Contains(first.Block(block)));

        using GeneratedWorld second = Start();
        foreach (ChunkCoordinate chunk in chunks.Reverse()) Assert.Equal(expected[chunk], second.Load(chunk)[chunk]);
    }

    private static GeneratedWorld Start() => new(w =>
    {
        w.TypeName = "example.terrain.dunes";
        w.Harness.OnInitialize = context => context.Resolve<IGeneratorRegistry>().RegisterType(context, Dunes.CreateType(context.Resolve<IBlockRegistry>()));
        w.Harness.OnPlayInitialize = context => Ores.Insert(context, w.Harness.Context.Resolve<IBlockRegistry>());
        w.Harness.OnEnter = context =>
        {
            w.Generation = context.Resolve<IWorldGeneration>();
            DuneWorld.Start(context, w.Sessions, GeneratedWorld.Seed);
        };
    });
}
