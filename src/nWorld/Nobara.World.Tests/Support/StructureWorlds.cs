// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World.Tests.Support;

/// <summary>What a block of the tests remembers: a side, which turns with it, and a number.</summary>
internal readonly record struct Note(int Side, int Number);

/// <summary>A template that a test makes, cell by cell, before any turn.</summary>
/// <param name="X">The blocks along X.</param>
/// <param name="Y">The blocks along Y.</param>
/// <param name="Z">The blocks along Z.</param>
/// <param name="Cell">The identifier of the state of a cell, or <see langword="null"/> for one that leaves the world as it is.</param>
/// <param name="Notes">The notes of the cells.</param>
internal sealed record TestTemplate(int X, int Y, int Z, Func<int, int, int, string?> Cell, params (int X, int Y, int Z, Note Note)[] Notes);

/// <summary>Worlds with structures on a flat ground, whose highest block is at 27.</summary>
internal static class StructureWorlds
{
    public const string Module = "example.buildings";
    public const string Stage = "example.terrain.structures";
    public const string Air = "block:nobara.air";
    public const string Stone = "block:example.worlds.stone";
    public const string Log = "block:example.worlds.log";
    public const string ToHills = FeatureWorlds.ToHills;

    // A block that turns, one of three cells that turns, and two of two cells that do not.
    public const string Blocks = """
        <Block><Name>Stairs</Name><Content><Shape>shape:nobara.cube</Shape><Orientations>horizontal</Orientations></Content></Block>
        <Block><Name>Gate</Name><Content><Shape>shape:nobara.cube</Shape><Orientations>horizontal</Orientations><Footprint><Cell x="1"/><Cell x="1" y="1"/></Footprint></Content></Block>
        <Block><Name>Wide</Name><Content><Shape>shape:nobara.cube</Shape><Footprint><Cell x="1"/></Footprint></Content></Block>
        <Block><Name>Tall</Name><Content><Shape>shape:nobara.cube</Shape><Footprint><Cell y="1"/></Footprint></Content></Block>
        """;

    /// <summary>The notes. Every world declares them.</summary>
    public static BlockDataType<Note> Notes { get; } = new(
        "example.note",
        static (note, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(8), note.Side);
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(8)[4..], note.Number);
            writer.Advance(8);
        },
        static source => new Note(BinaryPrimitives.ReadInt32LittleEndian(source), BinaryPrimitives.ReadInt32LittleEndian(source[4..])),
        static note => note with { Side = (note.Side + 1) & 3 });

    /// <summary>A house of 40 × 12 × 21 blocks, over three chunks at least, in which no two cells next to each other are alike.</summary>
    public static TestTemplate House { get; } = new(40, 12, 21, HouseCell, (0, 0, 0, new Note(1, 100)), (39, 11, 20, new Note(2, 200)), (5, 1, 6, new Note(0, 300)));

    /// <summary>A house twice.</summary>
    public const string Village = """
        <Structure><Name>Village</Name><Content>
          <Placement spacing="192" separation="100"/>
          <Surface offset="-1"/>
          <Piece x="-45" y="0" z="-12"><Template file="house.nbst"/></Piece>
          <Piece x="3" y="0" z="-9" turns="1"><Template file="house.nbst"/></Piece>
          <Generator>generator:example.worlds.hills</Generator>
        </Content></Structure>
        """;

    /// <summary>Makes the content of a file, in a world whose registry has more blocks than those of the tests: no index can be the same.</summary>
    public static byte[] Write(TestTemplate template)
    {
        using GeneratedWorld world = FeatureWorlds.Start(string.Empty, w =>
        {
            w.Mods.Add(WorldHarness.Module("example.also", Wrap("<Block><Name>First</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>", "example.also")));
            w.Mods.Add(Compiled(string.Empty, []));
            w.HasGenerator = false;
            DeclareNotes(w);
        });
        return Write(world, template);
    }

    public static byte[] Write(GeneratedWorld world, TestTemplate template)
    {
        // Written here from the description of the format, and not with the code that the game uses.
        IBlockRegistry blocks = world.Harness.Context.Resolve<IBlockRegistry>();
        var file = new StructureTemplateFile { Format = 1, SizeX = (uint)template.X, SizeY = (uint)template.Y, SizeZ = (uint)template.Z };
        var states = new StateTable();
        for (int partY = 0; partY < template.Y; partY += 32)
        {
            for (int partZ = 0; partZ < template.Z; partZ += 32)
            {
                for (int partX = 0; partX < template.X; partX += 32) file.Parts.Add(WritePart(partX, partY, partZ));
            }
        }

        file.BlockStates.Add(states.States.Select(blocks.Describe));
        return file.ToByteArray();

        StructureTemplatePart WritePart(int partX, int partY, int partZ)
        {
            var chunk = new ChunkContent();
            byte[] unchanged = new byte[4096];
            for (int y = partY; y < Math.Min(partY + 32, template.Y); y++)
            {
                for (int z = partZ; z < Math.Min(partZ + 32, template.Z); z++)
                {
                    for (int x = partX; x < Math.Min(partX + 32, template.X); x++)
                    {
                        int i = x - partX + (32 * (z - partZ + (32 * (y - partY))));
                        if (template.Cell(x, y, z) is { } state) chunk.States[i] = Parse(blocks, state);
                        else unchanged[i / 8] |= (byte)(1 << (i % 8));
                    }
                }
            }

            foreach ((int x, int y, int z, Note note) in template.Notes.Where(n => n.X / 32 == partX / 32 && n.Y / 32 == partY / 32 && n.Z / 32 == partZ / 32))
            {
                chunk.AddBlockData(Notes, x - partX + (32 * (z - partZ + (32 * (y - partY)))), note);
            }

            var buffer = new ChunkBuffer();
            world.Context.Resolve<IChunkSerialization>().Write(chunk, buffer, new ChunkWriteOptions(ChunkSections.BlockData, States: states));
            return new StructureTemplatePart { Blocks = ByteString.CopyFrom(buffer.WrittenSpan), Unchanged = ByteString.CopyFrom(unchanged) };
        }
    }

    /// <summary>Starts a server with structures and the files that they name.</summary>
    public static GeneratedWorld Start(string nof, IReadOnlyDictionary<string, byte[]> files, Action<GeneratedWorld>? configure = null, bool hasGround = true, string id = Module) => FeatureWorlds.Start(string.Empty, world =>
    {
        world.Mods.Add(Compiled(nof, files.Keys, id));
        foreach ((string path, byte[] file) in files) world.Harness.Files[path] = file;
        world.Declare = stages => FeatureWorlds.Declare(
            stages,
            world,
            hasSteps: true,
            before: s => s.AddStructures(Stage, hasGround ? _ => new Steps() : null));
        configure?.Invoke(world);
        DeclareNotes(world);
    });

    public static CompilationResult Compile(string nof, IEnumerable<string> files, string id = Module) =>
        WorldHarness.Compile(id, Wrap(Blocks + nof, id), files, [GeneratedWorld.Worlds("<Band min=\"-64\" max=\"63\"/>")]);

    public static CompiledModule Compiled(string nof, IEnumerable<string> files, string id = Module)
    {
        CompilationResult result = Compile(nof, files, id);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return new CompiledModule(new Nobara.Formats.ModuleManifest { Format = 1, Id = id, Version = "1.0.0" }, null, result.Bundle!);
    }

    public static uint Parse(IBlockRegistry blocks, string state) => blocks.TryParseState(state, out uint found) ? found : throw new ArgumentException($"No state is '{state}'.", nameof(state));

    public static IStructures Structures(this GeneratedWorld world) => world.Context.Resolve<IStructures>();

    /// <summary>Finds every structure with a piece in a square.</summary>
    public static StructureLocation[] FindAll(this GeneratedWorld world, DimensionId dimension, int fromX, int fromZ, int size) =>
        [.. world.Structures().FindIn(dimension, new BlockCoordinate(fromX, -64, fromZ), new BlockCoordinate(fromX + size - 1, 63, fromZ + size - 1))];

    /// <summary>Tells whether the boxes around two structures share a block.</summary>
    public static bool Meets(this StructureLocation one, StructureLocation other) =>
        one.Min.X <= other.Max.X && one.Max.X >= other.Min.X && one.Min.Y <= other.Max.Y && one.Max.Y >= other.Min.Y && one.Min.Z <= other.Max.Z && one.Max.Z >= other.Min.Z;

    /// <summary>Checks each cell of a template at its place, turned one quarter at a time.</summary>
    /// <param name="world">The world, whose chunks are loaded.</param>
    /// <param name="template">The template.</param>
    /// <param name="corner">The lowest corner, once turned.</param>
    /// <param name="turns">The quarter turns.</param>
    public static void AssertPlaced(GeneratedWorld world, TestTemplate template, BlockCoordinate corner, int turns)
    {
        IBlockRegistry blocks = world.Harness.Context.Resolve<IBlockRegistry>();
        var notes = template.Notes.ToDictionary(n => (n.X, n.Y, n.Z), n => n.Note);
        for (int y = 0; y < template.Y; y++)
        {
            for (int z = 0; z < template.Z; z++)
            {
                for (int x = 0; x < template.X; x++)
                {
                    (int turnedX, int turnedZ, int depth, int width) = (x, z, template.Z, template.X);
                    uint? state = template.Cell(x, y, z) is { } id ? Parse(blocks, id) : null;
                    bool hasNote = notes.TryGetValue((x, y, z), out Note note);
                    for (int i = 0; i < turns; i++)
                    {
                        (turnedX, turnedZ, depth, width) = (depth - 1 - turnedZ, turnedX, width, depth);
                        if (state is { } s) state = blocks.Rotate(s);
                        note = note with { Side = (note.Side + 1) % 4 };
                    }

                    var block = new BlockCoordinate(corner.X + turnedX, corner.Y + y, corner.Z + turnedZ);
                    uint expected = state ?? Untouched(world, block);
                    Assert.True(world.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(block), out Chunk? chunk));
                    int index = VoxelCoordinates.ToIndex(block);
                    if (expected != chunk!.GetState(index)) Assert.Fail($"{x}, {y}, {z}, {turns} turns: {blocks.Describe(expected)} is {blocks.Describe(chunk.GetState(index))}");
                    Assert.Equal(hasNote, chunk.TryGetBlockDataValue(Notes, index, out object? value));
                    if (hasNote) Assert.Equal(note, value);
                }
            }
        }
    }

    /// <summary>Loads the chunks that a structure reaches.</summary>
    public static void Load(GeneratedWorld world, StructureLocation structure)
    {
        (ChunkCoordinate min, ChunkCoordinate max) = (VoxelCoordinates.ToChunk(structure.Min), VoxelCoordinates.ToChunk(structure.Max));
        var chunks = new List<ChunkCoordinate>();
        for (int y = min.Y; y <= max.Y; y++)
        {
            for (int z = min.Z; z <= max.Z; z++)
            {
                for (int x = min.X; x <= max.X; x++) chunks.Add(new ChunkCoordinate(x, y, z));
            }
        }

        world.Load([.. chunks]);
    }

    /// <summary>The block of the ground where no structure is.</summary>
    public static uint Untouched(GeneratedWorld world, BlockCoordinate block)
    {
        int ground = new Steps().GetHeight(block.X, block.Z);
        return block.Y > ground ? 0 : world.Block(block.Y == ground ? "grass" : "stone");
    }

    private static void DeclareNotes(GeneratedWorld world)
    {
        Action<ModuleContext>? also = world.Harness.OnPlayInitialize;
        world.Harness.OnPlayInitialize = context =>
        {
            context.Resolve<IChunkSerialization>().Declare(context, Notes);
            also?.Invoke(context);
        };
    }

    private static string? HouseCell(int x, int y, int z)
    {
        if (x == 10 && z == 10 && y == 3) return "block:example.buildings.gate[orientation=north,part=0]";
        if (x == 11 && z == 10 && y == 3) return "block:example.buildings.gate[orientation=north,part=1]";
        if (x == 11 && z == 10 && y == 4) return "block:example.buildings.gate[orientation=north,part=2]";
        if ((x, y, z) is (0, 0, 0) or (39, 11, 20)) return Stone;
        return (((x * 7) + (y * 13) + (z * 3) + (x * z)) % 11) switch
        {
            0 or 1 => null,
            2 or 3 => Air,
            4 => Stone,
            5 => Log,
            6 => "block:example.buildings.stairs[orientation=north]",
            7 => "block:example.buildings.stairs[orientation=east]",
            8 => "block:example.buildings.stairs[orientation=south]",
            9 => "block:example.buildings.stairs[orientation=west]",
            _ => "block:example.worlds.ore",
        };
    }

    private static string Wrap(string nof, string id) =>
        $"<Nobara version=\"1.0.0\" namespace=\"{string.Join('/', id.Split('.').Select(p => char.ToUpperInvariant(p[0]) + p[1..]))}\">\n{nof}</Nobara>";

    private sealed class StateTable : IChunkStateMap
    {
        public List<uint> States { get; } = [];

        [HotPath]
        public uint ToStored(uint state)
        {
            if (!States.Contains(state)) States.Add(state);
            return (uint)States.IndexOf(state);
        }

        public bool TryToLocal(uint stored, out uint state) => throw new NotSupportedException();
    }

    // As the flat stage makes them: four blocks out of eight along X are one block lower.
    private sealed class Steps : IGroundHeight
    {
        public int GetHeight(int x, int z) => FeatureWorlds.Ground - ((x & 4) == 0 ? 0 : 1);
    }
}
