// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.Fluid;

/// <summary>What a reaction makes of a cell.</summary>
public enum FluidReactionResultKind
{
    /// <summary>The cell stays as it is.</summary>
    Unchanged,

    /// <summary>The fluid, or the block, goes away.</summary>
    Empty,

    /// <summary>The cell holds a block, and no fluid.</summary>
    Block,

    /// <summary>The cell holds a fluid.</summary>
    Fluid,
}

/// <summary>What a reaction makes of a cell. The default value leaves it as it is.</summary>
public readonly record struct FluidReactionResult
{
    private FluidReactionResult(FluidReactionResultKind kind, uint blockState, Fluid? fluid, bool isSource) =>
        (Kind, BlockState, Fluid, IsSource) = (kind, blockState, fluid, isSource);

    /// <summary>Gets the result that takes the fluid, or the block, away.</summary>
    public static FluidReactionResult Empty => new(FluidReactionResultKind.Empty, 0, null, false);

    /// <summary>Gets the kind of the result.</summary>
    public FluidReactionResultKind Kind { [HotPath] get; }

    /// <summary>Gets the state of the block, for <see cref="FluidReactionResultKind.Block"/>.</summary>
    public uint BlockState { [HotPath] get; }

    /// <summary>Gets the fluid, for <see cref="FluidReactionResultKind.Fluid"/>.</summary>
    public Fluid? Fluid { [HotPath] get; }

    /// <summary>Gets whether the cell becomes a source of <see cref="Fluid"/>.</summary>
    public bool IsSource { [HotPath] get; }

    /// <summary>Creates the result that puts a block in the cell.</summary>
    /// <param name="state">The state of the block: not air, nor a block of several cells.</param>
    /// <returns>The result.</returns>
    public static FluidReactionResult OfBlock(uint state) => new(FluidReactionResultKind.Block, state, null, false);

    /// <summary>
    /// Creates the result that puts a fluid in the cell. It takes the place of
    /// the amount that was there, or fills the cell of a block that goes away.
    /// </summary>
    /// <param name="fluid">The fluid.</param>
    /// <param name="isSource">Whether the cell becomes a source, which it fills. A fluid of the mode <see cref="FluidMode.Levels"/> dries up without one.</param>
    /// <returns>The result.</returns>
    public static FluidReactionResult OfFluid(Fluid fluid, bool isSource = false)
    {
        ArgumentNullException.ThrowIfNull(fluid);
        return new FluidReactionResult(FluidReactionResultKind.Fluid, 0, fluid, isSource);
    }
}

/// <summary>
/// What happens where a fluid touches another fluid or a block, from a
/// <c>FluidReaction</c> resource with its overrides, or from the code of a
/// module (<see cref="IFluidReactions.Register"/>).
/// </summary>
public sealed class FluidReaction
{
    /// <summary>Creates a reaction between two fluids.</summary>
    /// <param name="id">The identifier: that of the module, then a name, such as <c>example.world.obsidian</c>.</param>
    /// <param name="fluid">The fluid to which the conditions and <see cref="Result"/> apply.</param>
    /// <param name="with">The other fluid.</param>
    public FluidReaction(string id, Fluid fluid, Fluid with)
        : this(id, fluid)
    {
        ArgumentNullException.ThrowIfNull(with);
        if (with.Index == fluid.Index) throw new ArgumentException("A fluid does not react with itself.", nameof(with));
        WithFluid = with;
    }

    /// <summary>Creates a reaction between a fluid and a block, in every state.</summary>
    /// <param name="id">The identifier: that of the module, then a name.</param>
    /// <param name="fluid">The fluid.</param>
    /// <param name="with">The block: not air, nor a block of several cells.</param>
    public FluidReaction(string id, Fluid fluid, BlockType with)
        : this(id, fluid)
    {
        ArgumentNullException.ThrowIfNull(with);
        WithBlock = with;
    }

    /// <summary>Creates a reaction between a fluid and the blocks of a tag.</summary>
    /// <param name="id">The identifier: that of the module, then a name.</param>
    /// <param name="fluid">The fluid.</param>
    /// <param name="with">The tag; its blocks of several cells do not react.</param>
    public FluidReaction(string id, Fluid fluid, BlockTag with)
        : this(id, fluid)
    {
        ArgumentNullException.ThrowIfNull(with);
        WithTag = with;
    }

    private FluidReaction(string id, Fluid fluid)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(fluid);
        (Id, Fluid) = (id, fluid);
    }

    /// <summary>Gets the identifier: <c>fluidreaction:example.world.obsidian</c> for a resource.</summary>
    public string Id { get; }

    /// <summary>Gets the resource, or <see langword="null"/> for a reaction that the code of a module registered.</summary>
    public ResourceData? Resource { get; internal init; }

    /// <summary>Gets the fluid to which the conditions and <see cref="Result"/> apply.</summary>
    public Fluid Fluid { get; }

    /// <summary>Gets the other fluid, or <see langword="null"/> for a reaction with blocks.</summary>
    public Fluid? WithFluid { get; }

    /// <summary>Gets the block that reacts, or <see langword="null"/>.</summary>
    public BlockType? WithBlock { get; }

    /// <summary>Gets the tag of the blocks that react, or <see langword="null"/>.</summary>
    public BlockTag? WithTag { get; }

    /// <summary>Gets whether the cell of <see cref="Fluid"/> must be a source, or must not; <see langword="null"/> for both.</summary>
    public bool? IsSource { get; init; }

    /// <summary>Gets whether the cell of <see cref="Fluid"/> must be right above the other one, or must not; <see langword="null"/> for any side.</summary>
    public bool? IsAbove { get; init; }

    /// <summary>Gets the priority: among the reactions of a contact, the highest one happens, then the first identifier.</summary>
    public int Priority { get; init; }

    /// <summary>Gets what the cell of <see cref="Fluid"/> becomes.</summary>
    public FluidReactionResult Result { [HotPath] get; init; }

    /// <summary>Gets what the cell of the other fluid, or the block, becomes.</summary>
    public FluidReactionResult WithResult { [HotPath] get; init; }

    /// <summary>Returns the identifier.</summary>
    /// <returns>The identifier.</returns>
    public override string ToString() => Id;
}

/// <summary>
/// The reactions of the fluids of a context. Resolve it with
/// <c>context.Resolve&lt;IFluidReactions&gt;()</c>, on the client and on the
/// server; only a server makes them happen, in the terrain.
/// </summary>
/// <remarks>
/// The <c>FluidReaction</c> resources of every module are there without a call.
/// A module that computes its reactions adds them while it initializes.
/// </remarks>
public interface IFluidReactions
{
    /// <summary>Gets the reactions, the highest priority first, then by identifier.</summary>
    /// <exception cref="InvalidOperationException">nFluid has not started yet.</exception>
    IReadOnlyList<FluidReaction> Reactions { get; }

    /// <summary>Adds a reaction, during the initialization of a module that depends on nFluid.</summary>
    /// <param name="module">The context of the module.</param>
    /// <param name="reaction">The reaction, whose identifier starts with the one of the module.</param>
    /// <exception cref="ArgumentException">The identifier is not one of the module, or is taken.</exception>
    /// <exception cref="InvalidOperationException">nFluid has started: the reactions are fixed.</exception>
    /// <remarks>
    /// nFluid checks the reactions as it starts, those of the resources and
    /// those of the code together. When two of the same priority claim the same
    /// contact, the first identifier wins, and a warning names both. The
    /// identifiers are compared whole: those of the resources start with
    /// <c>fluidreaction:</c>, and those of the code with the module.
    /// </remarks>
    void Register(ModuleContext module, FluidReaction reaction);
}
