// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using Nobara.Core.Mathematics;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using Xunit.Abstractions;

namespace Nobara.Save.Disk.Tests;

/// <summary>
/// Measures save points on the disk: how long the simulation freezes, how
/// long the point takes, and what it writes, for 100, 1,000 and 5,000 changed
/// chunks of hilly terrain with a persistent entity in each, all of them in
/// memory.
/// </summary>
/// <remarks>
/// It runs only when the environment variable <c>NOBARA_SAVE_MEASURE</c> is
/// <c>1</c>, in release, and writes its table to the test output and to
/// <c>save-point-measurements.md</c> in the output folder of the tests.
/// </remarks>
public sealed class SavePointMeasurements(ITestOutputHelper output) : IDisposable
{
    private const int Rounds = 7;
    private const int Height = 4;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-save-point-measurements", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void MeasuresTheFreezeAndTheWriting()
    {
        if (Environment.GetEnvironmentVariable("NOBARA_SAVE_MEASURE") != "1") return;

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"{Environment.ProcessorCount} logical processors; median and worst of {Rounds} points per line.");
        report.AppendLine();
        report.AppendLine("| Chunks in memory | Chunks changed | Entities copied | Freeze | Worst freeze | Whole point | Written |");
        report.AppendLine("| ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (int count in new[] { 100, 1000, 5000 }) Measure(count, report);
        string text = report.ToString();
        output.WriteLine(text);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "save-point-measurements.md"), text);
    }

    private void Measure(int count, StringBuilder report)
    {
        using SaveGame game = SaveGame.Start(new DiskStorageBackend(_root), $"World {count}", create: true);
        int width = (int)Math.Ceiling(Math.Sqrt(count / (double)Height));
        var coordinates = new List<ChunkCoordinate>(count);
        for (int i = 0; i < count; i++) coordinates.Add(new ChunkCoordinate(i / Height % width, (i % Height) - (Height / 2), i / Height / width));
        List<Chunk> chunks = game.Load(coordinates);
        foreach (Chunk chunk in chunks)
        {
            game.Fill(chunk, Terrain);
            game.SpawnPig(new WorldPosition(chunk.Coordinate.X, chunk.Coordinate.Y, chunk.Coordinate.Z, new(16)), 5);
        }

        Assert.True(game.Save().Succeeded);
        foreach (int changed in new[] { 0, count })
        {
            var points = new List<SavePointResult>();
            for (int round = 0; round < Rounds; round++)
            {
                for (int i = 0; i < changed; i++) game.SetLamp(chunks[i], round, (round + i) % 15 + 1);
                SavePointResult point = game.Save();
                Assert.Equal((true, changed), (point.Succeeded, point.Chunks));
                points.Add(point);
            }

            TimeSpan[] freezes = points.Select(p => p.FreezeDuration).Order().ToArray();
            report.AppendLine(CultureInfo.InvariantCulture, $"| {count} | {changed} | {points[0].Entities} | {freezes[Rounds / 2].TotalMilliseconds:F1} ms | {freezes[^1].TotalMilliseconds:F1} ms | {points.Select(p => p.Duration).Order().ElementAt(Rounds / 2).TotalMilliseconds:F0} ms | {points[0].BytesWritten / 1024.0:F0} KiB |");
        }
    }

    // Hills of layered lamps: 16 states, air above the surface.
    private static int Terrain(int x, int y, int z)
    {
        int surface = (int)((40 * Math.Sin(x / 37.0) * Math.Cos(z / 53.0)) + (18 * Math.Sin((x + z) / 17.0)) + (6 * Math.Cos(x / 5.0) * Math.Sin(z / 7.0)));
        return y > surface ? -1 : y == surface ? 0 : y > surface - 4 ? 1 : 2 + (((x * 7) ^ (y * 13) ^ (z * 5)) & 31) switch { 0 => 1, 1 => 2, 2 => 3, 3 => 4, _ => 0 };
    }
}
