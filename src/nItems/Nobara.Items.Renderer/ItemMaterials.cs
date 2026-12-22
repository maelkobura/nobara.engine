// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Nobara.Renderer;

namespace Nobara.Items.Renderer;

/// <summary>The materials of the shader of nItems.Renderer, one for each set of values: items share them.</summary>
internal sealed class ItemMaterials(IRenderResources resources)
{
    /// <summary>The identifier of the shader of items.</summary>
    public const string ShaderId = "shader:nobara.items.renderer.item";

    /// <summary>The variant that a transparent material draws with.</summary>
    public const string TransparentVariant = "Transparent";

    /// <summary>The variant that a cut-out material draws with.</summary>
    public const string CutoutVariant = "Cutout";

    private readonly Dictionary<Key, RenderMaterial> _materials = [];

    /// <summary>Gets the shader.</summary>
    public RenderShader Shader { get; } = resources.GetShader(ShaderId);

    /// <summary>Gets the number of materials made.</summary>
    public int Count => _materials.Count;

    /// <summary>Gets a material.</summary>
    /// <param name="albedo">The texture, or <see langword="null"/> for white.</param>
    /// <param name="mode">The render mode.</param>
    /// <param name="color">The color that multiplies the texture, linear.</param>
    /// <param name="cutoff">The alpha under which a cut-out texel is discarded.</param>
    /// <param name="shaded">Whether the direction of the faces shades them.</param>
    public RenderMaterial Get(RenderTexture? albedo, MaterialMode mode, Vector4 color, float cutoff, bool shaded)
    {
        var key = new Key(albedo, mode, color, cutoff, shaded);
        if (_materials.TryGetValue(key, out RenderMaterial? material))
        {
            return material;
        }

        material = resources.CreateMaterial(new MaterialDescription
        {
            Name = $"nobara.items.renderer/{_materials.Count}",
            Shader = Shader,
            Variant = VariantOf(mode),
            Mode = mode,
            Textures = albedo is null ? [] : new Dictionary<string, RenderTexture> { ["Albedo"] = albedo },
            Parameters = new Dictionary<string, IReadOnlyList<float>>
            {
                ["Color"] = [color.X, color.Y, color.Z, color.W],
                ["AlphaCutoff"] = [cutoff],
                ["Shading"] = [shaded ? 1 : 0],
            },
        });
        _materials.Add(key, material);
        return material;
    }

    /// <summary>
    /// Gets the material that draws a part of a model in an icon. The shader
    /// of the model belongs to a pipeline: an icon keeps its <c>Albedo</c>
    /// texture, its <c>Color</c>, and its <c>AlphaCutoff</c>, by these names.
    /// </summary>
    public RenderMaterial ForIcon(RenderMaterial? source)
    {
        if (source is null)
        {
            return Get(null, MaterialMode.Opaque, Vector4.One, 0.5f, shaded: true);
        }

        Vector4 color = Read(source, "Color", ShaderParameterType.Vec4, Vector4.One);
        float cutoff = Read(source, "AlphaCutoff", ShaderParameterType.Float, 0.5f);
        return Get(source.Textures.GetValueOrDefault("Albedo"), source.Mode, color, cutoff, shaded: true);
    }

    public static string VariantOf(MaterialMode mode) => mode switch
    {
        MaterialMode.Cutout => CutoutVariant,
        MaterialMode.Transparent => TransparentVariant,
        _ => string.Empty,
    };

    private static T Read<T>(RenderMaterial material, string name, ShaderParameterType type, T fallback)
        where T : unmanaged
    {
        ShaderParameterInfo? parameter = material.Shader.Parameters?.Parameters.FirstOrDefault(p => p.Name == name && p.Type == type);
        return parameter is null ? fallback : MemoryMarshal.Read<T>(material.ParameterData.Span[parameter.Offset..]);
    }

    private readonly record struct Key(RenderTexture? Albedo, MaterialMode Mode, Vector4 Color, float Cutoff, bool Shaded);
}
