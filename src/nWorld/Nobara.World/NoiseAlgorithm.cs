// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.World;

/// <summary>The algorithm of a <see cref="Noise"/>: the shape of one octave.</summary>
public enum NoiseAlgorithm
{
    /// <summary>Gradient noise on a square lattice (Perlin): 0 at each point of the lattice, with rounded shapes that follow the axes a little. The fastest over a volume, with <see cref="Value"/>.</summary>
    Perlin,

    /// <summary>Gradient noise on a lattice of triangles or tetrahedra: no visible direction, and a higher cost over a volume.</summary>
    Simplex,

    /// <summary>A random value at each point of a square lattice, and a smooth passage from one to the next: blocky shapes, with flat extremes.</summary>
    Value,
}
