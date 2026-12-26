// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Fluid.Build;
using Nobara.Renderer;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;
using Nobara.Voxel.Renderer.Tests.Support;

namespace Nobara.Fluid.Renderer.Tests.Support;

/// <summary>A client without nWorld that draws fluids: stone below Y = 0, air above, and the fluid that a test pours as a server would.</summary>
internal sealed class FluidScene : IDisposable
{
    public const string Resources = MeshingHarness.StandardBlocks + """
        <Block><Name>Slab</Name><Content><Shape>shape:example.world.slab</Shape></Content><Properties><RenderTexture>texture://Example/World/Stone</RenderTexture></Properties></Block>
        <Block><Name>Fence</Name><Content><Shape>shape:example.world.fence</Shape></Content><Properties><RenderTexture>texture://Example/World/Stone</RenderTexture></Properties></Block>
        <Block><Name>Ceiling</Name><Content><Shape>shape:example.world.ceiling</Shape></Content><Properties><RenderTexture>texture://Example/World/Stone</RenderTexture></Properties></Block>
        <Fluid><Name>Water</Name><Content><Mode>Levels</Mode><Appearance texture="texture://Example/World/Glass" color="#3F76E4"/></Content></Fluid>
        <Fluid><Name>Oil</Name><Content><Mode>Volume</Mode><Appearance texture="texture://Example/World/Glass" color="#202020"/></Content></Fluid>
        <Fluid><Name>Lava</Name><Content><Mode>Levels</Mode><Viscosity>30</Viscosity><Appearance texture="texture://Example/World/Dirt"/></Content></Fluid>
        <Fluid><Name>Plain</Name><Content><Mode>Levels</Mode></Content></Fluid>
        """;

    private readonly Dictionary<ChunkCoordinate, Geometry> _geometry = [];

    public FluidScene(bool flatTerrain = true, bool lighting = false)
    {
        Harness = new MeshingHarness { Blocks = Resources, FlatTerrain = flatTerrain, Lighting = lighting };
        Harness.Modules.Add((FluidModule.ModuleId, typeof(FluidModule), () => new FluidModule()));
        Harness.Modules.Add((FluidRendererModule.ModuleId, typeof(FluidRendererModule), () => new FluidRendererModule()));
        Harness.Plugins.Add(new FluidPlugin());
        Harness.Configure = probe =>
        {
            probe.Shapes.Register(probe.Context, new BoxShape("slab", new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1))));
            probe.Shapes.Register(probe.Context, new BoxShape("fence", new CollisionBox(new Vector3(0.375f, 0, 0.375f), new Vector3(0.625f, 1, 0.625f))));
            probe.Shapes.Register(probe.Context, new BoxShape("ceiling", new CollisionBox(new Vector3(0, 0.5f, 0), Vector3.One)));
        };
        Harness.Start();
        Harness.Remesher.Applied = (_, chunk, output) =>
        {
            Remeshes++;
            _geometry[chunk] = new Geometry(chunk, output);
        };
        Harness.Settle();
        _geometry.Clear();
        Remeshes = 0;
    }

    public MeshingHarness Harness { get; }

    /// <summary>Gets the number of remeshes since the scene started.</summary>
    public int Remeshes { get; set; }

    public FluidLayer Layer => (FluidLayer)Harness.Probe.Context.Resolve<IFluidLayer>();

    public Fluid Fluid(string name) => Harness.Probe.Context.Resolve<IFluidRegistry>().Get("fluid:example.world." + name);

    /// <summary>Gives cells their fluid, as an update of the server does, without waiting for the remesh.</summary>
    public void Send(params (BlockCoordinate Position, FluidCell Cell)[] cells)
    {
        foreach (IGrouping<ChunkCoordinate, (BlockCoordinate Position, FluidCell Cell)> chunk in cells.GroupBy(c => VoxelCoordinates.ToChunk(c.Position)))
        {
            Assert.True(Harness.Terrain.Storage.TryGetChunk(chunk.Key, out Chunk? found));
            Layer.Adopt(Harness.Terrain, found!, [.. chunk.Select(c => new DenseChannelWrite(VoxelCoordinates.ToIndex(c.Position), c.Cell.Raw))]);
        }
    }

    /// <summary>Gives cells their fluid, and waits until it is drawn.</summary>
    public void Pour(params (BlockCoordinate Position, FluidCell Cell)[] cells)
    {
        Send(cells);

        // nFluid tells the changes at the end of the tick.
        Harness.Frame();
        Harness.Settle();
    }

    public void Place(string block, params BlockCoordinate[] positions)
    {
        uint state = Harness.State("block:example.world." + block);
        Harness.Place(Harness.Terrain, [.. positions.Select(p => (p, state))]);
        Harness.Frame(2);
        Harness.Settle();
    }

    /// <summary>Gets what is drawn in a chunk.</summary>
    public Geometry Drawn(int x = 0, int y = 0, int z = 0) => _geometry.TryGetValue(new ChunkCoordinate(x, y, z), out Geometry? geometry) ? geometry : Geometry.Empty;

    public TextureLocation Texture(string id) => Harness.Probe.Context.Resolve<IRenderResources>().GetTexture(id).Location;

    public void Dispose() => Harness.Dispose();

    private sealed class BoxShape(string name, CollisionBox box) : IBlockShape
    {
        public string Id => "shape:example.world." + name;

        public bool IsInstanceDependent => false;

        public ShapeEvaluation Evaluate(in BlockShapeRequest request)
        {
            var collision = new CollisionShape([box]);
            return new ShapeEvaluation(collision, FaceMask.Empty, ContactMasks.FromCollision(collision));
        }
    }
}

/// <summary>A triangle that is drawn, in the coordinates of the grid.</summary>
internal sealed record Triangle(ChunkCategory Category, ChunkVertex A, ChunkVertex B, ChunkVertex C, Vector3 Origin)
{
    public Vector3[] Corners => [A.Position + Origin, B.Position + Origin, C.Position + Origin];

    public ChunkNormal Normal => A.Normal;

    /// <summary>Gets the direction from which it is seen.</summary>
    public Vector3 Front => Vector3.Normalize(Vector3.Cross(B.Position - A.Position, C.Position - A.Position));
}

/// <summary>What a remesh gave to a chunk.</summary>
internal sealed class Geometry
{
    public static readonly Geometry Empty = new();

    private Geometry()
    {
    }

    public Geometry(ChunkCoordinate chunk, MeshOutput output)
    {
        Vertices = output.Vertices.ToArray();
        var origin = new Vector3(chunk.X * 32, chunk.Y * 32, chunk.Z * 32);
        foreach (ChunkCategory category in Enum.GetValues<ChunkCategory>())
        {
            ReadOnlySpan<uint> indices = output.Indices(category);
            for (int i = 0; i < indices.Length; i += 3)
            {
                Triangles.Add(new Triangle(category, output.Vertices[(int)indices[i]], output.Vertices[(int)indices[i + 1]], output.Vertices[(int)indices[i + 2]], origin));
            }
        }
    }

    public ChunkVertex[] Vertices { get; } = [];

    public List<Triangle> Triangles { get; } = [];

    /// <summary>Gets the triangles of a face, seen from outside the fluid.</summary>
    public List<Triangle> Outside(ChunkNormal normal) => [.. Triangles.Where(t => t.Normal == normal && Vector3.Dot(t.Front, Direction(normal)) > 0)];

    /// <summary>Gets the triangles of a face, seen from inside the fluid.</summary>
    public List<Triangle> Inside(ChunkNormal normal) => [.. Triangles.Where(t => t.Normal == normal && Vector3.Dot(t.Front, Direction(normal)) < 0)];

    /// <summary>Gets the heights of the surface at each of its corners, by X and Z.</summary>
    public ILookup<(float X, float Z), float> Surface => Outside(ChunkNormal.PositiveY).SelectMany(t => t.Corners).ToLookup(c => (c.X, c.Z), c => c.Y);

    private static Vector3 Direction(ChunkNormal normal) => normal switch
    {
        ChunkNormal.NegativeX => -Vector3.UnitX,
        ChunkNormal.PositiveX => Vector3.UnitX,
        ChunkNormal.NegativeY => -Vector3.UnitY,
        ChunkNormal.PositiveY => Vector3.UnitY,
        ChunkNormal.NegativeZ => -Vector3.UnitZ,
        _ => Vector3.UnitZ,
    };
}
