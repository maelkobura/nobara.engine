// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>
/// The names of the stages of the generator and what they leave to the next
/// ones, for a module that inserts stages between them or replaces one.
/// </summary>
public static class HeightmapStages
{
    /// <summary>The stage that finds <see cref="Heights"/> and fills what is under them with the last layer of the biome.</summary>
    public const string Terrain = "nobara.heightmap.terrain";

    /// <summary>The stage that places the other layers, from <see cref="Heights"/> down, where the last layer is still there.</summary>
    public const string Surface = "nobara.heightmap.surface";

    /// <summary>The stage that carves the caves. To replace it, turn it off in the <c>Generator</c> and insert another one after it.</summary>
    public const string Caves = "nobara.heightmap.caves";

    /// <summary>The stage that places the structures, such as ruins and villages, on the ground of <see cref="Heights"/> as this generator makes it.</summary>
    public const string Structures = "nobara.heightmap.structures";

    /// <summary>The stage that places the features: trees, ores, boulders. It reads the chunks around its own when there are some.</summary>
    public const string Features = "nobara.heightmap.features";

    /// <summary>
    /// The stage that fills the sea, up to its level. It exists when the
    /// settings have a sea and the module <c>nobara.fluid.world</c> is there;
    /// otherwise, the name is only an insertion point.
    /// </summary>
    public const string Sea = "nobara.heightmap.sea";

    /// <summary>The stage that fills the lakes and the pockets. It exists under the same conditions as <see cref="Sea"/>, and reads the chunks around its own.</summary>
    public const string Pools = "nobara.heightmap.pools";

    /// <summary>
    /// Gets the height of the highest block of the ground in each of the 1,024
    /// columns of blocks of the chunk, X varying first, then Z, before the caves:
    /// from one block under the band, for a column without ground, to the top of
    /// the band. A stage inserted before <see cref="Surface"/> that changes the
    /// ground writes the new heights.
    /// </summary>
    public static GenerationData<int> Heights { get; } = new("nobara.heightmap.heights", VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize);

    internal static void Declare(StageList stages, ModuleContext context, IBlockRegistry blocks)
    {
        var settings = stages.Generator.Settings as HeightmapSettings;
        stages
            .Add(Terrain, new StageOptions { Writes = [GenerationData.Blocks, Heights] }, context => new TerrainStage(context, blocks))
            .AddInsertionPoint(InsertionPoints.Terrain)
            .Add(Surface, new StageOptions { Reads = [Heights], Writes = [GenerationData.Blocks] }, context => new SurfaceStage(context, blocks))
            .Add(Caves, new StageOptions { HorizontalRadius = CaveStage.AvoidsSea(settings) ? 1 : 0, Reads = [Heights], Writes = [GenerationData.Blocks] }, context => new CaveStage(context))
            .AddInsertionPoint(InsertionPoints.Ground)
            .AddStructures(Structures, context => new SurfaceHeights(context.Dimension, new SurfaceBiomes(context)))
            .AddFeatures(Features, Heights);

        // After the features: the fluids fit the blocks that are there, and what they fill stays closed.
        bool hasSea = settings?.Sea is not null;
        bool hasPools = settings is { Lakes.Length: > 0 } or { Pockets.Length: > 0 };
        if ((hasSea || hasPools) && !context.IsModuleActive(FluidStages.ModuleId))
        {
            context.Logger.Warning($"'{settings!.ObjectId}' has a sea, lakes, or pockets, and they stay dry: the module '{FluidStages.ModuleId}' is not there.");
            hasSea = hasPools = false;
        }

        if (hasSea) FluidStages.AddSea(stages, context, settings!.Sea!);
        else stages.AddInsertionPoint(Sea);
        if (hasPools) FluidStages.AddPools(stages, context, settings!);
        else stages.AddInsertionPoint(Pools);
        stages.AddInsertionPoint(InsertionPoints.Decoration);
    }
}
