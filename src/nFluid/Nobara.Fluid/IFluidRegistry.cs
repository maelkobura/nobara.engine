// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;

namespace Nobara.Fluid;

/// <summary>
/// The fluids that the <c>Fluid</c> resources of every module define, on the
/// client and on the server. Resolve it with
/// <c>context.Resolve&lt;IFluidRegistry&gt;()</c>.
/// </summary>
/// <remarks>
/// nFluid builds the registry while it initializes, before the modules that
/// depend on it; a reload of the resources in development mode applies to the
/// next start. A chunk that names a fluid that no module defines adds an
/// unknown fluid, which only <see cref="Get(FluidCell)"/> gives. Any thread
/// may read the registry.
/// </remarks>
public interface IFluidRegistry
{
    /// <summary>The largest number of fluids of a context, unknown ones included.</summary>
    const int MaxFluids = (1 << FluidCell.TypeBits) - 1;

    /// <summary>Gets the fluids that the modules define, sorted by identifier.</summary>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    IReadOnlyList<Fluid> Fluids { get; }

    /// <summary>Gets a fluid by its object identifier.</summary>
    /// <param name="objectId">The identifier: <c>fluid:example.fluids.water</c>.</param>
    /// <returns>The fluid.</returns>
    /// <exception cref="KeyNotFoundException">No module defines that fluid.</exception>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    Fluid Get(string objectId);

    /// <summary>Finds a fluid by its object identifier.</summary>
    /// <param name="objectId">The identifier.</param>
    /// <param name="fluid">The fluid, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when a module defines the fluid.</returns>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    bool TryGet(string objectId, [NotNullWhen(true)] out Fluid? fluid);

    /// <summary>Gets the fluid of a cell, which may be unknown (<see cref="Fluid.IsUnknown"/>).</summary>
    /// <param name="cell">The cell.</param>
    /// <returns>The fluid, or <see langword="null"/> when the cell is empty.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The cell comes from another context.</exception>
    [HotPath]
    Fluid? Get(FluidCell cell);
}
