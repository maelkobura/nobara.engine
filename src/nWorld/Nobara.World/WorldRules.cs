// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>A problem in the content of a resource of world generation.</summary>
/// <param name="Code">The diagnostic code.</param>
/// <param name="Message">What is wrong, without a final period.</param>
/// <param name="Path">
/// Where: the elements from <c>&lt;Content&gt;</c>, separated by slashes, each
/// followed by its position among those of the same name when it repeats, then
/// the field after an at sign: <c>Selector/Axis[1]/Noise@frequency</c>.
/// </param>
internal sealed record WorldRuleProblem(string Code, string Message, string Path);

/// <summary>
/// The rules of the resources of world generation that their schemas cannot
/// declare. The plugins apply them when a resource is built, and the module
/// when it is loaded, since an override may break them.
/// </summary>
internal static class WorldRules
{
    public const string InvalidNoise = "NWLD001";
    public const string InvalidTint = "NWLD002";
    public const string InvalidClimate = "NWLD003";
    public const string InvalidBand = "NWLD004";
    public const string InvalidName = "NWLD005";
    public const string InvalidSelector = "NWLD006";
    public const string InvalidTarget = "NWLD007";
    public const string SameTarget = "NWLD008";
    public const string UnknownAxis = "NWLD009";
    public const string InvalidFeature = "NWLD010";
    public const string InvalidPlacement = "NWLD011";
    public const string MissingPlace = "NWLD012";
    public const string InvalidStructure = "NWLD013";

    /// <summary>Why a hot reload of a resource of world generation is refused.</summary>
    public const string KeptSettings = "an open world keeps its generation settings; restart the context to use the new ones";

    public static void CheckBiome(Schemas.Biome content, List<WorldRuleProblem> problems)
    {
        if (content.Tints is { } tints)
        {
            CheckColor(tints.Grass, "Tints@grass", optional: true, problems);
            CheckColor(tints.Foliage, "Tints@foliage", optional: true, problems);
            CheckColor(tints.Water, "Tints@water", optional: true, problems);
            var blocks = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < tints.Block.Count; i++)
            {
                CheckColor(tints.Block[i].Color, $"Tints/Block[{i}]@color", optional: false, problems);
                if (!blocks.Add(tints.Block[i].Block))
                {
                    problems.Add(new WorldRuleProblem(InvalidTint, $"the biome gives two colors to '{tints.Block[i].Block}'", $"Tints/Block[{i}]@block"));
                }
            }
        }

        if (content.Climate is { } climate)
        {
            CheckClimate(climate.HasTemperature, climate.Temperature, "temperature", problems);
            CheckClimate(climate.HasHumidity, climate.Humidity, "humidity", problems);
        }
    }

    public static void CheckGenerator(Schemas.Generator content, List<WorldRuleProblem> problems)
    {
        if (!IsQualifiedName(content.Type))
        {
            problems.Add(new WorldRuleProblem(InvalidName, $"'{content.Type}' is not the name of a type of generator, such as 'example.terrain.hills'", "@type"));
        }

        if (content.Band is not { } band)
        {
            problems.Add(new WorldRuleProblem(InvalidBand, "a generator needs a <Band>", string.Empty));
        }
        else if (band.Min > band.Max)
        {
            problems.Add(new WorldRuleProblem(InvalidBand, $"the band goes from {band.Min} to {band.Max}, so it holds no block; 'min' is the lowest block and 'max' the highest, both included", "Band"));
        }

        if (content.Selector is { } selector)
        {
            CheckSelector(selector, problems);
        }

        var stages = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < content.Stage.Count; i++)
        {
            string name = content.Stage[i].Name;
            if (!IsQualifiedName(name))
            {
                problems.Add(new WorldRuleProblem(InvalidName, $"'{name}' is not the name of a stage, such as 'example.terrain.caves'", $"Stage[{i}]@name"));
            }
            else if (!stages.Add(name))
            {
                problems.Add(new WorldRuleProblem(InvalidName, $"the stage '{name}' is written twice", $"Stage[{i}]@name"));
            }
        }
    }

    public static void CheckFeature(Schemas.Feature content, List<WorldRuleProblem> problems)
    {
        CheckShape(content, problems);
        if (content.Biome.Count == 0 && content.BiomeTag.Count == 0 && content.Generator.Count == 0)
        {
            problems.Add(new WorldRuleProblem(MissingPlace, "a feature needs a <Biome>, a <BiomeTag>, or a <Generator>: it is placed nowhere", string.Empty));
        }

        for (int i = 0; i < content.BiomeTag.Count; i++) CheckTag(content.BiomeTag[i], WorldModule.BiomeType, MissingPlace, $"BiomeTag[{i}]", problems);
        if (content.Placement is not { } placement)
        {
            problems.Add(new WorldRuleProblem(InvalidPlacement, "a feature needs a <Placement>", string.Empty));
            return;
        }

        if (placement.Count is not (>= 0 and <= 256))
        {
            problems.Add(new WorldRuleProblem(InvalidPlacement, "the count of a feature is from 0 to 256", "Placement@count"));
        }

        if (placement.HasMin && placement.HasMax && placement.Min > placement.Max)
        {
            problems.Add(new WorldRuleProblem(InvalidPlacement, $"the placement goes from {placement.Min} to {placement.Max}, so it holds no block", "Placement"));
        }

        CheckBlocks(placement.Support, "Placement/Support", problems);
        CheckBlocks(placement.Replace, "Placement/Replace", problems);
    }

    /// <summary>Checks a structure, apart from its templates, which only the game reads.</summary>
    public static void CheckStructure(Schemas.Structure content, List<WorldRuleProblem> problems)
    {
        if (content.Biome.Count == 0 && content.BiomeTag.Count == 0 && content.Generator.Count == 0)
        {
            problems.Add(new WorldRuleProblem(MissingPlace, "a structure needs a <Biome>, a <BiomeTag>, or a <Generator>: it is placed nowhere", string.Empty));
        }

        for (int i = 0; i < content.BiomeTag.Count; i++) CheckTag(content.BiomeTag[i], WorldModule.BiomeType, MissingPlace, $"BiomeTag[{i}]", problems);
        if (content.HeightCase == Schemas.Structure.HeightOneofCase.None)
        {
            problems.Add(new WorldRuleProblem(InvalidStructure, "a structure needs a <Surface>, a <Buried>, or a <Fixed>, which decides its height", string.Empty));
        }

        if (content.Buried is { } buried && !(buried.MinDepth >= 1 && buried.MinDepth <= buried.MaxDepth && buried.MaxDepth <= 4096))
        {
            problems.Add(new WorldRuleProblem(InvalidStructure, "'minDepth' is from 1 to 'maxDepth', which is 4,096 at most", "Buried"));
        }

        CheckPlacement(content.Placement, problems);
        if (content.Piece.Count == 0) problems.Add(new WorldRuleProblem(InvalidStructure, "a structure needs a <Piece>", string.Empty));
        for (int i = 0; i < content.Piece.Count; i++) CheckPiece(content.Piece[i], $"Piece[{i}]", problems);
    }

    private static void CheckPlacement(StructurePlacement? placement, List<WorldRuleProblem> problems)
    {
        if (placement is null)
        {
            problems.Add(new WorldRuleProblem(InvalidPlacement, "a structure needs a <Placement>", string.Empty));
            return;
        }

        if (placement.Spacing is not (>= 16 and <= 65536) || placement.Separation < 0 || placement.Separation >= placement.Spacing)
        {
            problems.Add(new WorldRuleProblem(InvalidPlacement, "'spacing' is from 16 to 65,536, and 'separation' from 0 to less than it", "Placement"));
        }

        if (placement.HasChance && placement.Chance is not (>= 0 and <= 1))
        {
            problems.Add(new WorldRuleProblem(InvalidPlacement, "the chance of a structure is from 0 to 1", "Placement@chance"));
        }

        if (placement.HasMin && placement.HasMax && placement.Min > placement.Max)
        {
            problems.Add(new WorldRuleProblem(InvalidPlacement, $"the placement goes from {placement.Min} to {placement.Max}, so it holds no block", "Placement"));
        }

        if (placement.Seed.Length > 0 && !IsQualifiedName(placement.Seed))
        {
            problems.Add(new WorldRuleProblem(InvalidName, $"'{placement.Seed}' is not the name of a draw, such as 'example.worlds.gates'", "Placement@seed"));
        }
    }

    private static void CheckPiece(Schemas.StructurePiece piece, string path, List<WorldRuleProblem> problems)
    {
        const int Farthest = 2048;
        if (Math.Abs((long)piece.X) > Farthest || Math.Abs((long)piece.Y) > Farthest || Math.Abs((long)piece.Z) > Farthest || piece.Turns is not (>= 0 and <= 3))
        {
            problems.Add(new WorldRuleProblem(InvalidStructure, "a piece is at 2,048 blocks from the origin at most along each axis, and has 0 to 3 quarter 'turns'", path));
        }

        if (piece.Template.Count == 0) problems.Add(new WorldRuleProblem(InvalidStructure, "a piece needs a <Template>", path));
        for (int i = 0; i < piece.Template.Count; i++)
        {
            Schemas.StructureVariant variant = piece.Template[i];
            string at = $"{path}/Template[{i}]";
            if (variant.HasWeight && !(variant.Weight > 0 && float.IsFinite(variant.Weight)))
            {
                problems.Add(new WorldRuleProblem(InvalidStructure, "the weight of a template must be finite and above 0", at + "@weight"));
            }

            for (int m = 0; m < variant.Marker.Count; m++)
            {
                Schemas.StructureMarker marker = variant.Marker[m];
                if (!IsQualifiedName(marker.Name))
                {
                    problems.Add(new WorldRuleProblem(InvalidName, $"'{marker.Name}' is not the name of a marker, such as 'example.loot.chest'", $"{at}/Marker[{m}]@name"));
                }

                if (marker.X < 0 || marker.Y < 0 || marker.Z < 0)
                {
                    problems.Add(new WorldRuleProblem(InvalidStructure, "the cell of a marker is counted from 0", $"{at}/Marker[{m}]"));
                }
            }
        }
    }

    public static void CheckTarget(Schemas.BiomeTarget content, string path, List<WorldRuleProblem> problems)
    {
        if (content.Axis.Count == 0)
        {
            problems.Add(new WorldRuleProblem(InvalidTarget, "a target names one axis at least", path));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < content.Axis.Count; i++)
        {
            TargetAxis axis = content.Axis[i];
            string at = $"{path}/Axis[{i}]";
            CheckAxisName(axis.Name, names, InvalidTarget, at, problems);
            if (axis.HasValue == (axis.HasMin || axis.HasMax))
            {
                problems.Add(new WorldRuleProblem(InvalidTarget, $"the axis '{axis.Name}' takes either 'value', or 'min', 'max', or both", at));
            }
            else if (!double.IsFinite(axis.Value) || !double.IsFinite(axis.Min) || !double.IsFinite(axis.Max))
            {
                problems.Add(new WorldRuleProblem(InvalidTarget, $"the axis '{axis.Name}' takes finite numbers", at));
            }
            else if (axis.HasMin && axis.HasMax && axis.Min > axis.Max)
            {
                problems.Add(new WorldRuleProblem(InvalidTarget, $"the range of the axis '{axis.Name}' holds no value: its 'min' is above its 'max'", at));
            }
        }
    }

    public static void CheckNoise(Schemas.Noise content, string path, List<WorldRuleProblem> problems)
    {
        if (NoiseSettings.Convert(content).FindProblem() is { } problem)
        {
            problems.Add(new WorldRuleProblem(InvalidNoise, $"the {problem.Setting.ToLowerInvariant()} of the noise {problem.Message}", $"{path}@{problem.Setting.ToLowerInvariant()}"));
        }
    }

    /// <summary>Tells whether a text is a name that code registers: that of a module, then a name of its own.</summary>
    public static bool IsQualifiedName(string name)
    {
        string[] parts = name.Split('.');
        return parts.Length > 1 && parts.All(IsSimpleName);
    }

    /// <summary>Tells whether a text is a single name in lowercase.</summary>
    public static bool IsSimpleName(string name) =>
        name.Length > 0 && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    private static void CheckShape(Schemas.Feature content, List<WorldRuleProblem> problems)
    {
        switch (content.ShapeCase)
        {
            case Schemas.Feature.ShapeOneofCase.None:
                problems.Add(new WorldRuleProblem(InvalidFeature, "a feature needs a <Tree>, a <Vein>, a <Boulder>, a <Plant>, or a <Custom>", string.Empty));
                break;
            case Schemas.Feature.ShapeOneofCase.Tree when content.Tree is var tree:
                if (tree.MinHeight < 1 || tree.MaxHeight > 24 || tree.MinHeight > tree.MaxHeight || (tree.HasRadius && tree.Radius is not (>= 1 and <= 8)))
                {
                    problems.Add(new WorldRuleProblem(InvalidFeature, $"a trunk of {tree.MinHeight} to {tree.MaxHeight} logs is not possible: 'minHeight' is from 1 to 'maxHeight', which is 24 at most, and 'radius' from 1 to 8", "Tree"));
                }

                break;
            case Schemas.Feature.ShapeOneofCase.Vein:
                if (content.Vein.Size is not (>= 1 and <= 512))
                {
                    problems.Add(new WorldRuleProblem(InvalidFeature, "the size of a vein is from 1 to 512", "Vein@size"));
                }

                if (content.Placement is { Replace.Count: 0 })
                {
                    problems.Add(new WorldRuleProblem(InvalidFeature, "a vein needs a <Replace>, the rock where it is: without one, it would only fill the air", "Vein"));
                }

                break;
            case Schemas.Feature.ShapeOneofCase.Boulder when content.Boulder is var boulder:
                if (!(boulder.MinRadius >= 0.5 && boulder.MinRadius <= boulder.MaxRadius && boulder.MaxRadius <= 16))
                {
                    problems.Add(new WorldRuleProblem(InvalidFeature, "'minRadius' is from 0.5 to 'maxRadius', which is 16 at most", "Boulder"));
                }

                break;
            case Schemas.Feature.ShapeOneofCase.Custom when !IsQualifiedName(content.Custom.Type):
                problems.Add(new WorldRuleProblem(InvalidName, $"'{content.Custom.Type}' is not the name of a type of feature, such as 'example.terrain.crystal'", "Custom@type"));
                break;
        }
    }

    private static void CheckBlocks(IReadOnlyList<FeatureBlocks> filters, string path, List<WorldRuleProblem> problems)
    {
        for (int i = 0; i < filters.Count; i++)
        {
            string at = $"{path}[{i}]";
            if (filters[i].Block.Length > 0 == filters[i].Tag.Length > 0)
            {
                problems.Add(new WorldRuleProblem(InvalidPlacement, "name either a 'block' or a 'tag'", at));
            }
            else if (filters[i].Tag.Length > 0)
            {
                CheckTag(filters[i].Tag, "block", InvalidPlacement, at + "@tag", problems);
            }
        }
    }

    // Whether the tag has members is known when the game loads: any module may add some.
    private static void CheckTag(string tag, string registry, string code, string path, List<WorldRuleProblem> problems)
    {
        string name = tag.StartsWith($"#{registry}:", StringComparison.Ordinal) ? tag[(registry.Length + 2)..] : tag.StartsWith('#') ? tag[1..] : string.Empty;
        if (!IsQualifiedName(name))
        {
            problems.Add(new WorldRuleProblem(code, $"'{tag}' is not a tag, such as '#example.cold'", path));
        }
    }

    private static void CheckSelector(BiomeSelector selector, List<WorldRuleProblem> problems)
    {
        if (selector.Type.Length > 0 && !IsQualifiedName(selector.Type))
        {
            problems.Add(new WorldRuleProblem(InvalidName, $"'{selector.Type}' is not the name of a selector, such as '{BiomeSelectorSettings.DefaultType}'", "Selector@type"));
        }

        if (selector.Axis.Count == 0)
        {
            problems.Add(new WorldRuleProblem(InvalidSelector, "a selector has one <Axis> at least", "Selector"));
        }
        else if (selector.Axis.Count > BiomeSelectorSettings.MaxAxes)
        {
            problems.Add(new WorldRuleProblem(InvalidSelector, $"a selector has {BiomeSelectorSettings.MaxAxes} axes at most", "Selector"));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < selector.Axis.Count; i++)
        {
            SelectorAxis axis = selector.Axis[i];
            string at = $"Selector/Axis[{i}]";
            CheckAxisName(axis.Name, names, InvalidSelector, at, problems);
            if (axis.SourceCase == SelectorAxis.SourceOneofCase.None)
            {
                problems.Add(new WorldRuleProblem(InvalidSelector, $"the axis '{axis.Name}' needs a <Noise> or a <Depth>", at));
            }
            else if (axis.Noise is { } noise)
            {
                CheckNoise(noise, at + "/Noise", problems);
            }

            if (axis.HasWeight && !(axis.Weight > 0 && double.IsFinite(axis.Weight)))
            {
                problems.Add(new WorldRuleProblem(InvalidSelector, $"the weight of the axis '{axis.Name}' must be finite and above 0", at + "@weight"));
            }
        }
    }

    private static void CheckAxisName(string name, HashSet<string> names, string code, string at, List<WorldRuleProblem> problems)
    {
        if (!IsSimpleName(name))
        {
            problems.Add(new WorldRuleProblem(code, $"'{name}' is not the name of an axis: lowercase letters, digits, and underscores, such as 'temperature'", at + "@name"));
        }
        else if (!names.Add(name))
        {
            problems.Add(new WorldRuleProblem(code, $"the axis '{name}' is written twice", at + "@name"));
        }
    }

    private static void CheckColor(string color, string path, bool optional, List<WorldRuleProblem> problems)
    {
        if (!(optional && color.Length == 0) && !BiomeColor.TryParse(color, out _))
        {
            problems.Add(new WorldRuleProblem(InvalidTint, $"'{color}' is not a color, such as '#79C05A'", path));
        }
    }

    // The schema declares these bounds: only an override breaks them.
    private static void CheckClimate(bool present, float value, string name, List<WorldRuleProblem> problems)
    {
        if (present && value is not (>= 0 and <= 1))
        {
            problems.Add(new WorldRuleProblem(InvalidClimate, $"the {name} is from 0 to 1", $"Climate@{name}"));
        }
    }
}
