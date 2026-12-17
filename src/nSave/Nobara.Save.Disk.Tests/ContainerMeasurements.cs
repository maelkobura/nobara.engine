// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Nobara.Core;
using Nobara.Voxel;
using Nobara.Voxel.Tests;
using Xunit.Abstractions;

namespace Nobara.Save.Disk.Tests;

/// <summary>
/// Measures the layout of the container: the size of a compressed chunk, and,
/// for segments of 1, 4 and 16 KiB and regions of 4³, 8³ and 16³ chunks, the
/// bytes lost, the fragmentation after several save points, and the time to
/// write and read. The chunks are serialized by nVoxel, for flat terrain,
/// varied terrain, and built chunks.
/// </summary>
/// <remarks>
/// The measurement takes minutes, so it runs only when the environment
/// variable <c>NOBARA_SAVE_MEASURE</c> is <c>1</c>; it writes its tables to
/// the test output and to <c>save-container-measurements.md</c> in the output
/// folder of the tests.
/// </remarks>
public sealed class ContainerMeasurements(ITestOutputHelper output) : IDisposable
{
    private const string Variable = "NOBARA_SAVE_MEASURE";
    private const int Width = 32;
    private const int Height = 8;
    private const int Bottom = -4;
    private const int SavePoints = 5;
    private const double ChangedShare = 0.25;

    private static readonly int[] SegmentSizes = [1024, 4096, 16384];
    private static readonly int[] RegionSizes = [4, 8, 16];

    private static readonly string[] Simple = ["Stone", "Dirt", "Grass", "Sand", "Water", "Gravel", "Coal", "Iron", "Gold", "Clay", "Planks", "Glass"];

    private readonly VoxelHarness _harness = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nobara-save-measurements", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _harness.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void MeasuresRegionAndSegmentSizes()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
        {
            return;
        }

        string blocks = string.Concat(Simple.Select(name => $"<Block><Name>{name}</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>"))
            + """<Block><Name>Level</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="level" min="0" max="999"/></States></Content></Block>""";
        _harness.OwnerResources = LoadingTests.Bundle(blocks);
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);

        var compression = new SaveCompression();
        var terrains = new (string Name, Dictionary<ChunkCoordinate, byte[]> Chunks)[]
        {
            ("flat", Build(compression, Flat)),
            ("varied", Build(compression, Varied)),
            ("built", Build(compression, Built)),
        };

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"Chunks per terrain: {Width}x{Height}x{Width}; zstd level {compression.Level}; {SavePoints} save points rewrite {ChangedShare:P0} of the chunks each.");
        report.AppendLine();
        report.AppendLine("| Terrain | Mean chunk | Median | 95th percentile | Largest | Uniform chunks |");
        report.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach ((string name, Dictionary<ChunkCoordinate, byte[]> chunks) in terrains)
        {
            int[] sizes = chunks.Values.Select(blob => blob.Length).Order().ToArray();
            report.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {sizes.Average():F0} B | {sizes[sizes.Length / 2]} B | {sizes[(int)(sizes.Length * 0.95)]} B | {sizes[^1]} B | {sizes.Count(s => s < 32)} of {sizes.Length} |");
        }

        report.AppendLine();
        report.AppendLine("| Terrain | Segment | Region | Files | Payload | On disk | Lost | Free after points | Growth after points | Write | Read |");
        report.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach ((string name, Dictionary<ChunkCoordinate, byte[]> chunks) in terrains)
        {
            foreach (int segment in SegmentSizes)
            {
                foreach (int region in RegionSizes)
                {
                    Result result = Measure(chunks, terrains, segment, region);
                    report.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {segment / 1024} KiB | {region}³ | {result.Files} | {Kib(result.Payload)} | {Kib(result.OnDisk)} | {(double)(result.OnDisk - result.Payload) / result.OnDisk:P1} | {result.FreeShare:P1} | {result.Growth:P1} | {result.Write.TotalMilliseconds:F0} ms | {result.Read.TotalMilliseconds:F0} ms |");
                }
            }
        }

        string text = report.ToString();
        output.WriteLine(text);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "save-container-measurements.md"), text);
    }

    private static string Kib(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F0} KiB");

    private static int Hash(int x, int y, int z)
    {
        unchecked
        {
            int h = (x * 73856093) ^ (y * 19349663) ^ (z * 83492791);
            h ^= h >> 13;
            h *= 0x5bd1e995;
            return (h ^ (h >> 15)) & 0x7FFFFFFF;
        }
    }

    private static int SurfaceHeight(int x, int z) =>
        (int)((40 * Math.Sin(x / 37.0) * Math.Cos(z / 53.0)) + (18 * Math.Sin((x + z) / 17.0)) + (6 * Math.Cos(x / 5.0) * Math.Sin(z / 7.0)));

    private uint State(string block) => _harness.Owner.Blocks.Get($"block:example.loading.{block.ToLowerInvariant()}").FirstState;

    private uint Level(int level) => State("Level") + (uint)level;

    private uint Flat(int x, int y, int z) => y switch
    {
        < -3 => State("Stone"),
        < 0 => State("Dirt"),
        0 => State("Grass"),
        _ => 0,
    };

    private uint Varied(int x, int y, int z)
    {
        int surface = SurfaceHeight(x, z);
        if (y > surface)
        {
            return y <= 0 ? State("Water") : 0;
        }

        if (y < surface - 4 && Math.Sin(x / 9.0) * Math.Sin(y / 7.0) * Math.Sin(z / 11.0) > 0.55)
        {
            return 0;
        }

        int hash = Hash(x, y, z);
        if (y < surface - 4)
        {
            return (hash % 100) switch
            {
                0 => State("Coal"),
                1 => State("Iron"),
                2 when y < -40 => State("Gold"),
                3 or 4 => State("Gravel"),
                _ => State("Stone"),
            };
        }

        return surface < 3 ? State("Sand") : y == surface ? State("Grass") : State("Dirt");
    }

    private uint Built(int x, int y, int z)
    {
        // Buildings of 12 to 20 blocks on a grid of 24, on the surface:
        // walls, floors every 5 blocks, varied materials and oriented states.
        int cellX = (int)Math.Floor(x / 24.0);
        int cellZ = (int)Math.Floor(z / 24.0);
        int localX = x - (cellX * 24);
        int localZ = z - (cellZ * 24);
        int size = 12 + (Hash(cellX, 0, cellZ) % 9);
        int floor = SurfaceHeight((cellX * 24) + 12, (cellZ * 24) + 12);
        int top = floor + 5 + (Hash(cellZ, 1, cellX) % 30);
        bool inside = localX < size && localZ < size && y > floor && y <= top;
        if (!inside)
        {
            return Varied(x, y, z);
        }

        bool wall = localX == 0 || localZ == 0 || localX == size - 1 || localZ == size - 1;
        bool level = (y - floor) % 5 == 0;
        int hash = Hash(x, y, z);
        if (wall || level)
        {
            return (localX + y) % 7 == 0 && !level ? State("Glass") : Level((Hash(cellX, y / 5, cellZ) % 40 * 24) + (hash % 24));
        }

        return hash % 10 == 0 ? Level(960 + (hash % 40)) : 0;
    }

    private Dictionary<ChunkCoordinate, byte[]> Build(SaveCompression compression, Func<int, int, int, uint> block)
    {
        IChunkSerialization serialization = _harness.Owner.Context.Resolve<IChunkSerialization>();
        Grid grid = _harness.Owner.CreatedGrids[0];
        var chunks = new Dictionary<ChunkCoordinate, byte[]>();
        var buffer = new ChunkBuffer();
        var frame = new ArrayBufferWriter<byte>();
        uint[] states = new uint[Chunk.Volume];
        for (int cy = Bottom; cy < Bottom + Height; cy++)
        {
            for (int cz = 0; cz < Width; cz++)
            {
                for (int cx = 0; cx < Width; cx++)
                {
                    for (int y = 0; y < VoxelCoordinates.ChunkSize; y++)
                    {
                        for (int z = 0; z < VoxelCoordinates.ChunkSize; z++)
                        {
                            for (int x = 0; x < VoxelCoordinates.ChunkSize; x++)
                            {
                                states[x + (VoxelCoordinates.ChunkSize * (z + (VoxelCoordinates.ChunkSize * y)))] = block((cx * 32) + x, (cy * 32) + y, (cz * 32) + z);
                            }
                        }
                    }

                    var coordinate = new ChunkCoordinate(cx, cy, cz);
                    using var chunk = new Chunk(coordinate);
                    VoxelHarness.Fill(chunk, states);
                    buffer.Clear();
                    serialization.Write(grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Blocks));
                    frame.ResetWrittenCount();
                    compression.Compress(buffer.WrittenSpan, frame);
                    chunks.Add(coordinate, frame.WrittenSpan.ToArray());
                }
            }
        }

        return chunks;
    }

    private Result Measure(Dictionary<ChunkCoordinate, byte[]> chunks, (string Name, Dictionary<ChunkCoordinate, byte[]> Chunks)[] terrains, int segment, int region)
    {
        string folder = Path.Combine(_folder, $"{segment}-{region}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        int shift = int.Log2(region);
        int mask = region - 1;
        var byRegion = chunks.GroupBy(pair => (pair.Key.X >> shift, pair.Key.Y >> shift, pair.Key.Z >> shift)).ToArray();
        int Slot(ChunkCoordinate c) => (c.X & mask) + (region * ((c.Z & mask) + (region * (c.Y & mask))));
        string FilePath((int X, int Y, int Z) r) => Path.Combine(folder, $"{r.X}.{r.Y}.{r.Z}.nbr");

        // First save point: every chunk, each region file published once.
        var write = Stopwatch.StartNew();
        foreach (var group in byRegion)
        {
            using ContainerFile file = ContainerFile.Create(FilePath(group.Key), ContainerKind.Indexed, region * region * region, segment, 16);
            file.Publish(group.Select(pair => new SlotUpdate(Slot(pair.Key), null, file.Write(pair.Value))).ToArray());
        }

        write.Stop();
        long payload = chunks.Values.Sum(blob => (long)blob.Length);
        long onDisk = byRegion.Sum(group => new FileInfo(FilePath(group.Key)).Length);

        // Later save points: a share of the chunks change, taking the blob of
        // the same chunk in another terrain, so that sizes change too.
        var random = new Random(segment + region);
        ChunkCoordinate[] all = chunks.Keys.ToArray();
        foreach (int point in Enumerable.Range(0, SavePoints))
        {
            var changed = all.Where(_ => random.NextDouble() < ChangedShare).ToArray();
            foreach (var group in changed.GroupBy(c => (c.X >> shift, c.Y >> shift, c.Z >> shift)))
            {
                using ContainerFile file = ContainerFile.Open(FilePath(group.Key), 16);
                file.Publish(group.Select(c => new SlotUpdate(Slot(c), null, file.Write(terrains[random.Next(terrains.Length)].Chunks[c]))).ToArray());
            }
        }

        long used = 0;
        long total = 0;
        long afterPoints = 0;
        var read = Stopwatch.StartNew();
        var destination = new ArrayBufferWriter<byte>(1 << 20);
        foreach (var group in byRegion)
        {
            using ContainerFile file = ContainerFile.Open(FilePath(group.Key), 16);
            foreach (ChunkCoordinate c in group.Select(pair => pair.Key))
            {
                destination.ResetWrittenCount();
                Assert.True(file.Read(Slot(c), null, destination, 0).IsFound);
            }

            used += file.UsedSegments;
            total += file.SegmentCount;
            afterPoints += new FileInfo(file.Path).Length;
        }

        read.Stop();
        return new Result(byRegion.Length, payload, onDisk, 1 - ((double)used / total), ((double)afterPoints / onDisk) - 1, write.Elapsed, read.Elapsed);
    }

    private readonly record struct Result(int Files, long Payload, long OnDisk, double FreeShare, double Growth, TimeSpan Write, TimeSpan Read);
}
