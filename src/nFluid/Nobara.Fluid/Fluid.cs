// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.Fluid;

/// <summary>How a fluid moves.</summary>
public enum FluidMode
{
    /// <summary>Discrete levels that run down from sources, which never empty.</summary>
    Levels,

    /// <summary>A volume that moves, and is neither made nor lost.</summary>
    Volume,
}

/// <summary>A color of a fluid, in sRGB, 8 bits per channel.</summary>
/// <param name="R">The red channel.</param>
/// <param name="G">The green channel.</param>
/// <param name="B">The blue channel.</param>
public readonly record struct FluidColor(byte R, byte G, byte B)
{
    /// <summary>Gets white, which leaves a texture as it is.</summary>
    public static FluidColor White => new(255, 255, 255);

    /// <summary>Reads a color.</summary>
    /// <param name="text">The text: <c>#3F76E4</c>, in uppercase or lowercase.</param>
    /// <param name="color">The color, or white when the text is not a color.</param>
    /// <returns><see langword="true"/> when the text is a color.</returns>
    public static bool TryParse(string? text, out FluidColor color)
    {
        color = White;
        if (text is not { Length: 7 } || text[0] != '#' || !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
        {
            return false;
        }

        color = new FluidColor((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }

    /// <summary>Returns the color as a resource writes it.</summary>
    /// <returns>For example <c>#3F76E4</c>.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");
}

/// <summary>The fog seen from inside a fluid.</summary>
/// <param name="Color">The color.</param>
/// <param name="Distance">The distance, in blocks, from which only the fog is seen.</param>
public readonly record struct FluidFog(FluidColor Color, float Distance);

/// <summary>
/// A type of fluid, from a <c>Fluid</c> resource with its overrides, or a
/// fluid that a save or a server names and that no module defines.
/// </summary>
/// <remarks>Instances are immutable, and there is one per fluid in a context.</remarks>
public sealed class Fluid
{
    internal Fluid(int index, ResourceData resource, Schemas.Fluid content)
    {
        ObjectId = resource.ObjectId;
        Index = index;
        Resource = resource;
        Mode = content.Mode == Schemas.FluidMode.Volume ? FluidMode.Volume : FluidMode.Levels;
        Viscosity = content.HasViscosity ? content.Viscosity : FluidRules.DefaultViscosity;
        FlowDistance = Mode != FluidMode.Levels ? 0 : content.HasFlowDistance ? content.FlowDistance : FluidRules.DefaultFlowDistance;
        FormsSources = Mode == FluidMode.Levels && (!content.HasFormsSources || content.FormsSources);
        Density = content.HasDensity ? content.Density : FluidRules.DefaultDensity;
        if (content.Appearance is not { } appearance)
        {
            return;
        }

        Texture = appearance.Texture.Length > 0 ? appearance.Texture : null;
        Color = FluidColor.TryParse(appearance.Color, out FluidColor color) ? color : FluidColor.White;
        if (appearance.Fog is { } fog && FluidColor.TryParse(fog.Color, out FluidColor fogColor))
        {
            Fog = new FluidFog(fogColor, fog.HasDistance ? fog.Distance : FluidRules.DefaultFogDistance);
        }
    }

    internal Fluid(int index, string objectId)
    {
        ObjectId = objectId;
        Index = index;
        Viscosity = FluidRules.DefaultViscosity;
        FlowDistance = FluidRules.DefaultFlowDistance;
        Density = FluidRules.DefaultDensity;
    }

    /// <summary>Gets the object identifier: <c>fluid:example.fluids.water</c>.</summary>
    public string ObjectId { get; }

    /// <summary>
    /// Gets the index of the fluid in this context, from 1 on. It changes when
    /// a module adds a fluid: never save it or send it.
    /// </summary>
    public int Index { [HotPath] get; }

    /// <summary>Gets the resource, from which a module reads the free properties it declared; <see langword="null"/> for an unknown fluid.</summary>
    public ResourceData? Resource { get; }

    /// <summary>
    /// Gets whether no module defines the fluid: the module that did was
    /// removed. Its cells stay as they are, and get their fluid back with the
    /// module; the other properties hold their default values.
    /// </summary>
    public bool IsUnknown { [HotPath] get => Resource is null; }

    /// <summary>Gets how the fluid moves.</summary>
    public FluidMode Mode { [HotPath] get; }

    /// <summary>Gets the number of ticks between two updates of a cell.</summary>
    public int Viscosity { [HotPath] get; }

    /// <summary>Gets the number of blocks that the fluid runs from its source on flat ground; 0 in the mode <see cref="FluidMode.Volume"/>.</summary>
    public int FlowDistance { [HotPath] get; }

    /// <summary>
    /// Gets whether a cell between two sources becomes a source, above a floor
    /// or another source; <see langword="false"/> in the mode <see cref="FluidMode.Volume"/>.
    /// </summary>
    public bool FormsSources { [HotPath] get; }

    /// <summary>Gets the mass of a cubic meter, in kilograms.</summary>
    public float Density { [HotPath] get; }

    /// <summary>Gets the texture, such as <c>texture://Example/Textures/Water</c>, or <see langword="null"/>.</summary>
    public string? Texture { get; }

    /// <summary>Gets the color that multiplies the texture; white when the fluid does not give one.</summary>
    public FluidColor Color { get; } = FluidColor.White;

    /// <summary>Gets the fog seen from inside the fluid, or <see langword="null"/>.</summary>
    public FluidFog? Fog { get; }

    /// <summary>Returns the object identifier.</summary>
    /// <returns>The object identifier.</returns>
    public override string ToString() => ObjectId;
}
