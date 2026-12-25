// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>A <c>Structure</c> resource before its templates are read.</summary>
internal sealed record StructureDefinition(ResourceData Resource, Schemas.Structure Content)
{
    public static StructureDefinition Decode(ResourceData resource) => new(resource, Schemas.Structure.Parser.ParseFrom(resource.Content.Span));
}

/// <summary>Reads the structures and their templates.</summary>
internal sealed class StructureRegistry
{
    /// <summary>Gets the structures, in the order in which they win over each other: by priority, then by identifier.</summary>
    public ImmutableArray<Structure> Structures { get; private set; } = [];

    /// <summary>Builds the structures, before the generators that place them.</summary>
    /// <param name="context">The context of nWorld.</param>
    /// <param name="definitions">The resources.</param>
    /// <param name="biomes">The biomes.</param>
    /// <param name="blocks">The blocks.</param>
    /// <param name="multiBlocks">The cells of the blocks that occupy several.</param>
    /// <param name="serialization">The form of the blocks in the templates.</param>
    /// <param name="problems">Receives what is wrong.</param>
    public void Build(ModuleContext context, IReadOnlyList<StructureDefinition> definitions, IBiomeRegistry biomes, IBlockRegistry blocks, IMultiBlockRegistry multiBlocks, IChunkSerialization serialization, List<WorldProblem> problems)
    {
        // Several structures may use the same file.
        var templates = new Dictionary<(string Module, string File), StructureTemplate?>();
        var structures = new List<Structure>(definitions.Count);
        foreach ((ResourceData resource, Schemas.Structure content) in definitions.OrderByDescending(d => d.Content.Priority).ThenBy(d => d.Resource.ObjectId, StringComparer.Ordinal))
        {
            int before = problems.Count;
            var broken = new List<WorldRuleProblem>();
            WorldRules.CheckStructure(content, broken);
            foreach (WorldRuleProblem problem in broken) Report(problem.Message);
            if (broken.Count > 0) continue;

            foreach (string id in content.Biome.Where(b => !biomes.TryGet(b, out _))) Report($"it names the biome '{id}', which does not exist");
            foreach (string file in content.Piece.SelectMany(p => p.Template).Select(t => t.File).Distinct(StringComparer.Ordinal))
            {
                if (Find(file) is null && problems.Count == before) Report($"its template '{file}' cannot be used, as another structure tells");
            }

            if (problems.Count > before) continue;
            ImmutableArray<StructurePiece> pieces =
            [
                .. content.Piece.Select(p => new StructurePiece(
                    p.X,
                    p.Y,
                    p.Z,
                    p.Turns,
                    [.. p.Template.Select(t => new StructureVariant(Find(t.File)!, t.HasWeight ? t.Weight : 1, [.. t.Marker]))])),
            ];
            CheckPieces(content, pieces, Report);
            if (problems.Count > before) continue;

            var tags = new SortedDictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
            bool[] places = BiomeFilter.Read(context, resource, content.Biome, content.BiomeTag, biomes, tags);
            structures.Add(new Structure(resource, content, pieces, structures.Count)
            {
                Biomes = places,
                Tags = [.. tags.Select(t => (t.Key, t.Value))],
                Reach = (int)pieces.Max(p => ReachOf(p.Box)),
            });

            void Report(string message) => problems.Add(new WorldProblem(resource.ObjectId, message, resource.Source));

            StructureTemplate? Find(string file)
            {
                if (templates.TryGetValue((resource.ModuleId, file), out StructureTemplate? known)) return known;
                var wrong = new List<string>();
                StructureTemplate? template = null;
                try
                {
                    using Stream stream = context.Resources.OpenFile(resource, file);
                    using var bytes = new MemoryStream();
                    stream.CopyTo(bytes);
                    template = StructureTemplate.Read(file, bytes.ToArray(), blocks, multiBlocks, serialization, wrong);
                }
                catch (FileNotFoundException exception)
                {
                    wrong.Add($"cannot be opened: {exception.Message}");
                }

                foreach (string message in wrong) Report($"its template '{file}' {message}");
                return templates[(resource.ModuleId, file)] = template;
            }
        }

        Structures = [.. structures];
    }

    private static long ReachOf(in BlockBox box) => Math.Max(Math.Max(Math.Abs(box.MinX), Math.Abs(box.MaxX)), Math.Max(Math.Abs(box.MinZ), Math.Abs(box.MaxZ)));

    // What the sizes of the templates decide.
    private static void CheckPieces(Schemas.Structure content, ImmutableArray<StructurePiece> pieces, Action<string> report)
    {
        for (int i = 0; i < pieces.Length; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (pieces[i].Box.Meets(pieces[j].Box)) report($"its pieces {j + 1} and {i + 1} overlap: put what overlaps in a single template");
            }

            foreach (StructureVariant variant in pieces[i].Variants)
            {
                StructureTemplate template = variant.Template;
                foreach (Schemas.StructureMarker marker in variant.Markers)
                {
                    if (marker.X >= template.SizeX || marker.Y >= template.SizeY || marker.Z >= template.SizeZ)
                    {
                        report($"its marker '{marker.Name}' at {marker.X}, {marker.Y}, {marker.Z} is out of the template '{template.File}', which is {template.SizeX} × {template.SizeY} × {template.SizeZ}");
                    }
                }
            }
        }

        // A block of several cells without orientations keeps its cells in place, and is broken by a turn.
        bool isRotated = !content.Placement.HasRotate || content.Placement.Rotate;
        foreach (StructurePiece piece in pieces)
        {
            foreach (StructureTemplate template in piece.Variants.Select(v => v.Template).Distinct())
            {
                string? cut = Enumerable.Range(0, 4).Where(t => isRotated || t == piece.Turns).Select(template.FindCutBlock).FirstOrDefault(c => c is not null);
                if (cut is not null) report($"its template '{template.File}', once turned, {cut}: a block of several cells without <Orientations> does not turn");
            }
        }

        // Two neighbors, each turned as it goes farthest toward the other.
        long needed = isRotated
            ? 2 * pieces.Max(p => ReachOf(p.Box))
            : Math.Max(pieces.Max(p => p.Box.MaxX) - pieces.Min(p => p.Box.MinX), pieces.Max(p => p.Box.MaxZ) - pieces.Min(p => p.Box.MinZ));
        if (content.Placement.Separation < needed)
        {
            report($"its separation, {content.Placement.Separation}, lets two neighbors meet: it takes {needed} at least, twice the distance from the origin to the farthest block, so that an origin in the middle needs the least");
        }
    }
}

/// <summary>Reads the biomes that a feature or a structure names.</summary>
internal static class BiomeFilter
{
    /// <summary>Finds the biomes, which exist, and those of the tags.</summary>
    /// <returns>Whether each biome is named, by <see cref="Biome.Index"/>.</returns>
    public static bool[] Read(ModuleContext context, ResourceData resource, IEnumerable<string> ids, IEnumerable<string> tagIds, IBiomeRegistry biomes, IDictionary<string, ImmutableArray<string>> tags)
    {
        bool[] places = new bool[biomes.Biomes.Count];
        foreach (string id in ids) places[biomes.Get(id).Index] = true;
        foreach (string id in tagIds)
        {
            if (!biomes.TryGetTag(id, out BiomeTag? tag))
            {
                context.Logger.Warning($"'{resource.ObjectId}' names the tag of biomes '{id}', which has no member.");
                continue;
            }

            foreach (Biome biome in tag.Members) places[biome.Index] = true;
            tags[tag.Id] = [.. tag.Members.Select(b => b.ObjectId)];
        }

        return places;
    }
}
