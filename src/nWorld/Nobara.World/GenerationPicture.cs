// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>What a picture of the generation shows: the same place gives the same picture, whatever the world became.</summary>
/// <param name="Generation">The dimension.</param>
/// <param name="IsVertical">Whether it is a cut along X and Y.</param>
/// <param name="Step">The blocks between two points.</param>
/// <param name="Layer">0 for the biomes, or the number of an axis, from 1.</param>
/// <param name="Corner">The block of the first point.</param>
internal sealed record PictureKey(DimensionGeneration Generation, bool IsVertical, int Step, int Layer, BlockCoordinate Corner);

/// <summary>Draws a picture of the biomes or of an axis, with the structures, in a job: it reads the selector and the plans, never a chunk.</summary>
internal sealed class GenerationPicture(PictureKey key)
{
    /// <summary>The points on each side.</summary>
    public const int Size = 96;

    /// <summary>A point that shows nothing.</summary>
    public const byte Nothing = byte.MaxValue;

    /// <summary>The largest step, for a side of about 25,000 blocks.</summary>
    public const int MaxStep = 256;

    /// <summary>The largest step with structures: farther, there are too many to plan.</summary>
    public const int MaxStructureStep = 32;

    private const int MaxBoxes = 512;

    private GenerationViewPicture? _drawn;

    public PictureKey Key { get; } = key;

    /// <summary>Gets the picture, once its job is done; <see langword="null"/> if the job failed.</summary>
    public GenerationViewPicture? Result { get; private set; }

    /// <summary>Finds the corner of the picture that shows a block near its middle, and that stays while the block moves a little.</summary>
    public static BlockCoordinate CornerAround(BlockCoordinate middle, bool isVertical, int step)
    {
        // An eighth of the half: a player who walks does not change the picture at each block.
        long grid = 8L * step, half = Size / 2 * (long)step;
        long x = Snap(middle.X, grid) - half;
        return isVertical
            ? new BlockCoordinate(Clamp(x), Clamp(Snap(middle.Y, grid) + half), Clamp(Snap(middle.Z, 4)))
            : new BlockCoordinate(Clamp(x), Clamp(Snap(middle.Y, 4)), Clamp(Snap(middle.Z, grid) - half));

        static long Snap(long value, long grid) => (long)Math.Floor((double)value / grid) * grid;
        static int Clamp(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);
    }

    /// <summary>Draws in two jobs, each of the module whose code it runs: the engine waits for it before it releases that module.</summary>
    public JobHandle Schedule(ModuleContext module)
    {
        Generator generator = Key.Generation.Generator;
        JobHandle points = (generator.SelectorModule ?? module).Jobs.Schedule(new DrawJob(this, false), default, JobPriority.Background);
        return (generator.Module ?? module).Jobs.Schedule(new DrawJob(this, true), points, JobPriority.Background);
    }

    private void DrawPoints()
    {
        var picture = new GenerationViewPicture
        {
            Vertical = Key.IsVertical,
            Step = (uint)Key.Step,
            Layer = (uint)Key.Layer,
            Corner = new GenerationViewBlock { X = Key.Corner.X, Y = Key.Corner.Y, Z = Key.Corner.Z },
        };
        try
        {
            if (Key.Generation.Biomes is not { } sampler) picture.Problem = "The generator has no biome selector.";
            else if (Key.Layer == 0) DrawBiomes(picture, sampler);
            else if (Key.Layer <= sampler.Axes.Length) DrawAxis(picture, sampler, Key.Layer - 1);
            else picture.Problem = "The selector has no such axis.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The code of a module, which throws in its stage too: the failure is reported there.
            picture.Problem = $"It cannot be drawn: {exception.Message}";
        }

        _drawn = picture;
    }

    private void DrawStructures()
    {
        if (_drawn is not { } picture) return;
        try
        {
            AddStructures(picture);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            picture.Problem = $"The structures cannot be drawn: {exception.Message}";
        }

        Result = picture;
    }

    private void DrawBiomes(GenerationViewPicture picture, BiomeSampler sampler)
    {
        byte[] points = new byte[Size * Size];
        byte[] places = new byte[sampler.Generator.Biomes.Length];
        Array.Fill(places, Nothing);
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = Nothing;
            if (!TryGetBlock(i, out BlockCoordinate block)) continue;
            int biome = sampler.Select(block);
            if (places[biome] == Nothing && picture.Biomes.Count < Nothing)
            {
                places[biome] = (byte)picture.Biomes.Count;
                picture.Biomes.Add(sampler.Generator.Biomes[biome].Biome.ObjectId);
            }

            points[i] = places[biome];
        }

        picture.Points = UnsafeByteOperations.UnsafeWrap(points);
    }

    private void DrawAxis(GenerationViewPicture picture, BiomeSampler sampler, int axis)
    {
        double[] values = new double[Size * Size];
        (double min, double max) = (double.PositiveInfinity, double.NegativeInfinity);
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = double.NaN;
            if (!TryGetBlock(i, out BlockCoordinate block)) continue;
            values[i] = sampler.GetValue(axis, block);
            (min, max) = (Math.Min(min, values[i]), Math.Max(max, values[i]));
        }

        byte[] points = new byte[values.Length];
        double scale = max > min ? 254 / (max - min) : 0;
        for (int i = 0; i < points.Length; i++) points[i] = double.IsNaN(values[i]) ? Nothing : (byte)((values[i] - min) * scale);
        (picture.Points, picture.Min, picture.Max) = (UnsafeByteOperations.UnsafeWrap(points), min, max);
    }

    private bool TryGetBlock(int index, out BlockCoordinate block)
    {
        long along = (long)(index / Size) * Key.Step;
        long x = Key.Corner.X + ((long)(index % Size) * Key.Step);
        long y = Key.IsVertical ? Key.Corner.Y - along : Key.Corner.Y;
        long z = Key.IsVertical ? Key.Corner.Z : Key.Corner.Z + along;
        block = new BlockCoordinate((int)x, (int)y, (int)z);

        // The middle of the cell of the block has coordinates too.
        return x <= int.MaxValue - 4 && y >= int.MinValue && z <= int.MaxValue - 4;
    }

    private void AddStructures(GenerationViewPicture picture)
    {
        if (Key.Generation.Structures is not { IsEmpty: false } planner) return;
        if (Key.Step > MaxStructureStep)
        {
            if (picture.Problem.Length == 0) picture.Problem = $"The structures show up to {MaxStructureStep} blocks for each point.";
            return;
        }

        long side = ((long)Size * Key.Step) - 1;
        BlockCoordinate corner = Key.Corner;
        BlockBox seen = Key.IsVertical
            ? new BlockBox(corner.X, corner.Y - side, corner.Z, corner.X + side, corner.Y, corner.Z)
            : new BlockBox(corner.X, Key.Generation.MinY, corner.Z, corner.X + side, Key.Generation.MaxY, corner.Z + side);
        foreach (StructurePlan plan in planner.Find(seen))
        {
            if (picture.Boxes.Count + 1 + plan.Pieces.Length > MaxBoxes)
            {
                picture.Problem = "There are too many structures to show them all.";
                return;
            }

            int name = picture.Structures.IndexOf(plan.Structure.ObjectId);
            if (name < 0)
            {
                name = picture.Structures.Count;
                picture.Structures.Add(plan.Structure.ObjectId);
            }

            Add(plan.Box, name, isPiece: false);
            foreach (PlannedPiece piece in plan.Pieces)
            {
                if (piece.Box.Meets(seen)) Add(piece.Box, name, isPiece: true);
            }
        }

        void Add(in BlockBox box, int name, bool isPiece) => picture.Boxes.Add(new GenerationViewBox
        {
            Structure = (uint)name,
            IsPiece = isPiece,
            MinX = (int)box.MinX,
            MaxX = (int)box.MaxX,
            MinV = (int)(Key.IsVertical ? box.MinY : box.MinZ),
            MaxV = (int)(Key.IsVertical ? box.MaxY : box.MaxZ),
        });
    }

    private readonly struct DrawJob(GenerationPicture picture, bool drawsStructures) : IJob
    {
        [HotPath]
        public void Execute() => Draw();

        [AllocatingWork("Runs once for each picture that a debug window asks for.")]
        private void Draw()
        {
            if (drawsStructures) picture.DrawStructures();
            else picture.DrawPoints();
        }
    }
}
