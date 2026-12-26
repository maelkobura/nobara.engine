// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Renderer;

namespace Nobara.Fluid.Renderer;

/// <summary>What the mesher draws of one fluid.</summary>
/// <param name="Texture">The texture.</param>
/// <param name="Category">Transparent when a texel of the texture is, else opaque.</param>
/// <param name="Tint">The index of its own color in the palette of tints.</param>
/// <param name="Flow">The rate of its texture where it flows (<see cref="ChunkVertex.Flowing"/>).</param>
/// <param name="FallsFromSources">Whether its mode is <see cref="FluidMode.Levels"/>: a cell under another one falls unless it is a source.</param>
internal readonly record struct FluidVisual(TextureLocation Texture, ChunkCategory Category, int Tint, int Flow, bool FallsFromSources);

/// <summary>What the mesher draws of every fluid, by index. It never changes: a change of the colors makes another one.</summary>
/// <param name="fluids">The visuals by <see cref="Fluid.Index"/>; at 0, the one of a fluid that a server names later and that no module defines.</param>
/// <param name="biomeTints">The colors in the biomes, from <see cref="FluidBiomes.Request"/>.</param>
internal sealed class FluidVisuals(FluidVisual[] fluids, byte[]? biomeTints)
{
    /// <summary>Gets whether a color depends on the biome.</summary>
    public bool HasBiomeTints { [HotPath] get => biomeTints is not null; }

    /// <summary>Gets the visual of a fluid.</summary>
    [HotPath]
    public ref readonly FluidVisual Get(int fluid) => ref fluids[(uint)fluid < (uint)fluids.Length ? fluid : 0];

    /// <summary>Gets the color of a fluid in a biome.</summary>
    [HotPath]
    public int GetTint(int fluid, int biome)
    {
        int index = (biome * fluids.Length) + fluid;
        byte tint = (uint)fluid < (uint)fluids.Length && (uint)index < (uint)biomeTints!.Length ? biomeTints[index] : FluidBiomes.Own;
        return tint == FluidBiomes.Own ? Get(fluid).Tint : tint;
    }

    /// <summary>Gets the rate of the texture of a fluid, near 5 / viscosity times per second: a thick fluid runs slower.</summary>
    /// <param name="viscosity"><see cref="Fluid.Viscosity"/>.</param>
    public static int FlowOf(int viscosity) => Math.Clamp((int)MathF.Round(MathF.Log2(5f / viscosity)) + 4, 1, ChunkVertex.MaxFlow);
}
