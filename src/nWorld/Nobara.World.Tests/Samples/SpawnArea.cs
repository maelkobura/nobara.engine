// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World.Tests.Samples;

// The code of the guide "Generate an area before anyone goes there".
public static class SpawnArea
{
    public static Pregeneration Start(ModuleContext context) =>
        context.Resolve<IPregeneration>().Start(context, DimensionId.Default, new PregenerationArea { CenterX = 0, CenterZ = 0, Radius = 4, ChunksPerSecond = 500 });

    public static void FollowPlayers(ModuleContext context, bool areAllAway) =>
        context.Resolve<IPregeneration>().SetMode(areAllAway ? PregenerationMode.WithPlayers : null);

    public static void Report(ModuleContext context, Pregeneration area)
    {
        long percent = area.Total == 0 ? 100 : area.Done * 100 / area.Total;
        context.Logger.Info($"{area.State}: {percent} %, {area.Generated} chunks generated, {area.Skipped} already saved, {area.Failed} failed.");
        if (area.Problem is { } problem) context.Logger.Warning(problem);
    }

    public static async Task CheckAsync(ModuleContext context, ChunkCoordinate chunk)
    {
        ChunkRegeneration result = await context.Resolve<IWorldGeneration>().RegenerateAsync(DimensionId.Default, chunk);
        if (!result.IsIdentical) context.Logger.Warning($"The chunk {chunk} differs: {result.Problem ?? result.DivergentStage ?? $"{result.DifferentBlocks} blocks"}.");
    }
}
