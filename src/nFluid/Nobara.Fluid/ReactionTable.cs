// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;

namespace Nobara.Fluid;

/// <summary>Where a fluid is, seen from the cell that it touches.</summary>
internal enum ContactPlace
{
    Above,
    Beside,
    Below,
}

/// <summary>
/// The reaction of each contact, compiled when nFluid starts: a contact is
/// looked up in two reads, and one read tells a fluid, a pair, or a block
/// without a reaction.
/// </summary>
internal sealed class ReactionTable
{
    private const int Places = 3;
    private const int Indices = 1 << FluidCell.TypeBits;

    private readonly FluidReaction[] _reactions;

    // By index of fluid: whether it reacts with a fluid or with a block.
    private readonly bool[] _reacts = new bool[Indices];

    // By pair of indices: the first slot of the pair, plus one; 0 for a pair without a reaction. Both orders are there.
    private readonly int[] _pairs = new int[Indices * Indices];

    // By state: the number of its type among those that react, from 1; empty without a reaction with blocks.
    private readonly ushort[] _classes = [];
    private readonly int[] _blockPairs = [];

    // The rank of the reaction twice, plus two, plus one when the reader is the other fluid; 0 for none.
    private readonly List<int> _slots = [];

    public ReactionTable(FluidReaction[] reactions, IBlockRegistry blocks, List<FluidProblem> problems, List<FluidProblem> warnings)
    {
        _reactions = reactions;
        var reported = new HashSet<(int, int)>();
        var classes = new Dictionary<BlockType, ushort>();
        var blockPairs = new Dictionary<(ushort Class, int Fluid), int>();
        for (int rank = 0; rank < reactions.Length; rank++)
        {
            FluidReaction reaction = reactions[rank];
            Check(reaction, blocks, problems);
            _reacts[reaction.Fluid.Index] = true;
            if (reaction.WithFluid is { } with)
            {
                _reacts[with.Index] = true;
                AddFluids(rank, reaction, with, reported, warnings);
                continue;
            }

            foreach (BlockType type in reaction.WithTag?.Members ?? [reaction.WithBlock!])
            {
                if (type.IsAir || type.Footprint.Count > 1) continue;
                if (!classes.TryGetValue(type, out ushort number)) classes.Add(type, number = (ushort)(classes.Count + 1));
                AddBlock(rank, reaction, (number, reaction.Fluid.Index), blockPairs, reported, warnings);
            }
        }

        HasFluids = reactions.Any(r => r.WithFluid is not null);
        if (classes.Count == 0) return;
        _classes = new ushort[blocks.StateCount];
        foreach ((BlockType type, ushort number) in classes) Array.Fill(_classes, number, (int)type.FirstState, type.StateCount);
        _blockPairs = new int[(classes.Count + 1) * Indices];
        foreach (((ushort number, int fluid), int start) in blockPairs) _blockPairs[(number * Indices) + fluid] = start + 1;
    }

    /// <summary>Gets whether the context has a reaction.</summary>
    public bool IsAny { [HotPath] get => _reactions.Length > 0; }

    /// <summary>Gets whether a fluid reacts with another one.</summary>
    public bool HasFluids { [HotPath] get; }

    /// <summary>Gets whether a fluid reacts with a block.</summary>
    public bool HasBlocks { [HotPath] get => _classes.Length > 0; }

    /// <summary>Gets a reaction by its rank: 0 is the first to win a cell.</summary>
    [HotPath]
    public FluidReaction Get(int rank) => _reactions[rank];

    /// <summary>Tells whether the fluid of a cell reacts with anything.</summary>
    [HotPath]
    public bool Reacts(FluidCell cell) => _reacts[cell.FluidIndex];

    /// <summary>Gets the number of the type of a state among those that react, or 0.</summary>
    [HotPath]
    public int ClassOf(uint state) => HasBlocks ? _classes[state] : 0;

    /// <summary>Tells whether two fluids react with each other, conditions apart.</summary>
    [HotPath]
    public bool MayReact(FluidCell first, FluidCell second) => _pairs[(first.FluidIndex * Indices) + second.FluidIndex] != 0;

    /// <summary>Tells whether a fluid reacts with a block, conditions apart.</summary>
    [HotPath]
    public bool MayReact(FluidCell fluid, int blockClass) => blockClass != 0 && _blockPairs[(blockClass * Indices) + fluid.FluidIndex] != 0;

    /// <summary>Finds the reaction of two fluids that touch.</summary>
    /// <param name="cell">A cell.</param>
    /// <param name="other">The cell that it touches.</param>
    /// <param name="place">Where the first cell is, seen from the other one.</param>
    /// <param name="isWith">Whether the first cell holds <see cref="FluidReaction.WithFluid"/>.</param>
    /// <returns>The rank of the reaction, or -1.</returns>
    [HotPath]
    public int Find(FluidCell cell, FluidCell other, ContactPlace place, out bool isWith)
    {
        isWith = false;
        int start = _pairs[(cell.FluidIndex * Indices) + other.FluidIndex];
        if (start == 0) return -1;
        int slot = _slots[start - 1 + FluidSlot(place, cell.IsSource, other.IsSource)];
        isWith = (slot & 1) != 0;
        return (slot >> 1) - 1;
    }

    /// <summary>Finds the reaction of a fluid that touches a block.</summary>
    /// <param name="cell">The cell of the fluid.</param>
    /// <param name="blockClass">What <see cref="ClassOf"/> gives for the block.</param>
    /// <param name="place">Where the fluid is, seen from the block.</param>
    /// <returns>The rank of the reaction, or -1.</returns>
    [HotPath]
    public int Find(FluidCell cell, int blockClass, ContactPlace place)
    {
        int start = blockClass == 0 ? 0 : _blockPairs[(blockClass * Indices) + cell.FluidIndex];
        return start == 0 ? -1 : (_slots[start - 1 + BlockSlot(place, cell.IsSource)] >> 1) - 1;
    }

    [HotPath]
    private static int FluidSlot(ContactPlace place, bool isSource, bool isOtherSource) => ((int)place * 4) + (isSource ? 2 : 0) + (isOtherSource ? 1 : 0);

    [HotPath]
    private static int BlockSlot(ContactPlace place, bool isSource) => ((int)place * 2) + (isSource ? 1 : 0);

    private static bool Matches(FluidReaction reaction, ContactPlace place, bool isSource) =>
        (reaction.IsAbove is null || reaction.IsAbove == (place == ContactPlace.Above)) && (reaction.IsSource is null || reaction.IsSource == isSource);

    private static void Check(FluidReaction reaction, IBlockRegistry blocks, List<FluidProblem> problems)
    {
        if (reaction.IsSource == true && reaction.Fluid.Mode == FluidMode.Volume) Report($"'{reaction.Fluid}' is never a source: its mode is 'Volume'");
        if (reaction.WithBlock is { } with && (with.IsAir || with.Footprint.Count > 1)) Report($"a fluid does not react with '{with}': it is air, or a block of several cells");
        if (reaction.Result.Kind == FluidReactionResultKind.Unchanged && reaction.WithResult.Kind == FluidReactionResultKind.Unchanged) Report("the reaction changes nothing");
        foreach (FluidReactionResult result in new[] { reaction.Result, reaction.WithResult })
        {
            if (result.IsSource && result.Fluid!.Mode == FluidMode.Volume) Report($"a result makes a source of '{result.Fluid}', whose mode is 'Volume'");
            if (result.Kind != FluidReactionResultKind.Block) continue;
            if (result.BlockState >= (uint)blocks.StateCount) Report($"no block has the state {result.BlockState}");
            else if (blocks.TypeOf(result.BlockState) is { } type && (type.IsAir || type.Footprint.Count > 1)) Report($"'{type}' cannot be a result: it is air, or a block of several cells");
        }

        void Report(string message) => problems.Add(Problem(reaction, message));
    }

    private static FluidProblem Problem(FluidReaction reaction, string message) => new(reaction.Id, message, reaction.Resource?.Source ?? default);

    private void AddFluids(int rank, FluidReaction reaction, Fluid with, HashSet<(int, int)> reported, List<FluidProblem> warnings)
    {
        (int first, int second) = (reaction.Fluid.Index, with.Index);
        int start = StartOf(first, second);
        int turned = StartOf(second, first);
        for (ContactPlace place = 0; (int)place < Places; place++)
        {
            for (int sources = 0; sources < 4; sources++)
            {
                (bool isSource, bool isOtherSource) = ((sources & 1) != 0, (sources & 2) != 0);
                if (!Matches(reaction, place, isSource)) continue;
                if (!Claim(start + FluidSlot(place, isSource, isOtherSource), rank, reported, warnings)) continue;
                _slots[turned + FluidSlot(ContactPlace.Below - (int)place, isOtherSource, isSource)] = ((rank + 1) << 1) | 1;
            }
        }

        int StartOf(int a, int b)
        {
            ref int pair = ref _pairs[(a * Indices) + b];
            if (pair == 0) pair = AddSlots(Places * 4) + 1;
            return pair - 1;
        }
    }

    private void AddBlock(int rank, FluidReaction reaction, (ushort, int) pair, Dictionary<(ushort, int), int> starts, HashSet<(int, int)> reported, List<FluidProblem> warnings)
    {
        if (!starts.TryGetValue(pair, out int start)) starts.Add(pair, start = AddSlots(Places * 2));
        for (ContactPlace place = 0; (int)place < Places; place++)
        {
            foreach (bool isSource in new[] { false, true })
            {
                if (Matches(reaction, place, isSource)) Claim(start + BlockSlot(place, isSource), rank, reported, warnings);
            }
        }
    }

    // The reactions come by priority, then by identifier: one that finds a contact taken loses it, which may surprise when both have the same priority.
    private bool Claim(int slot, int rank, HashSet<(int, int)> reported, List<FluidProblem> warnings)
    {
        if (_slots[slot] == 0)
        {
            _slots[slot] = (rank + 1) << 1;
            return true;
        }

        int other = (_slots[slot] >> 1) - 1;
        if (_reactions[other].Priority == _reactions[rank].Priority && reported.Add((other, rank)))
        {
            warnings.Add(Problem(_reactions[rank], $"'{_reactions[other]}' has the same priority and wins the contacts that both claim, by its identifier: give one of them a higher priority"));
        }

        return false;
    }

    private int AddSlots(int count)
    {
        int start = _slots.Count;
        for (int i = 0; i < count; i++) _slots.Add(0);
        return start;
    }
}
