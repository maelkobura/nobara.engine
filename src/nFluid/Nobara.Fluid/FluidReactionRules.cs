// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Fluid.Schemas;

namespace Nobara.Fluid;

/// <summary>
/// The rules of the <c>FluidReaction</c> resources that the schema cannot
/// declare, applied when a resource is built, and again when it is loaded.
/// </summary>
internal static class FluidReactionRules
{
    public const string InvalidPartner = "NFLD004";
    public const string InvalidResult = "NFLD005";
    public const string SameContact = "NFLD006";

    private const string AirBlock = "block:nobara.air";

    // Where the first fluid is, seen from the other side of the contact.
    private const int Above = 1;
    private const int Beside = 2;
    private const int Below = 4;

    public static void Check(Schemas.FluidReaction content, List<FluidRuleProblem> problems)
    {
        int partners = (content.WithFluid.Length > 0 ? 1 : 0) + (content.WithBlock.Length > 0 ? 1 : 0) + (content.WithTag.Length > 0 ? 1 : 0);
        if (partners != 1)
        {
            problems.Add(new FluidRuleProblem(InvalidPartner, "a reaction is with a fluid, a block, or a tag of blocks: write one of <WithFluid>, <WithBlock>, and <WithTag>", "Fluid"));
        }
        else if (content.WithFluid == content.Fluid)
        {
            problems.Add(new FluidRuleProblem(InvalidPartner, "a fluid does not react with itself", "WithFluid"));
        }
        else if (content.WithBlock == AirBlock)
        {
            problems.Add(new FluidRuleProblem(InvalidPartner, "a fluid does not react with air", "WithBlock"));
        }
        else if (content.WithTag.Length > 0 && TagName(content.WithTag) is null)
        {
            problems.Add(new FluidRuleProblem(InvalidPartner, $"'{content.WithTag}' is not a tag of blocks, such as '#example.wood'", "WithTag"));
        }

        if (content.Result is null && content.WithResult is null)
        {
            problems.Add(new FluidRuleProblem(InvalidResult, "a reaction changes something: write <Result>, <WithResult>, or both", "Fluid"));
        }

        CheckResult(content.Result, "Result", problems);
        CheckResult(content.WithResult, "WithResult", problems);
    }

    /// <summary>Gets the name of a tag of blocks without its registry, or <see langword="null"/> for another text.</summary>
    public static string? TagName(string tag)
    {
        const string Registry = "block:";
        if (!tag.StartsWith('#')) return null;
        string name = tag.StartsWith("#" + Registry, StringComparison.Ordinal) ? tag[(Registry.Length + 1)..] : tag[1..];
        return name.Length > 0 && !name.Contains(':', StringComparison.Ordinal) ? name : null;
    }

    /// <summary>
    /// Tells whether two reactions of the same priority claim a contact. It
    /// compares names: that a block is a member of a tag is known when the
    /// game loads only.
    /// </summary>
    public static bool Overlap(Schemas.FluidReaction first, Schemas.FluidReaction second)
    {
        if (first.Priority != second.Priority) return false;
        if (first.Fluid == second.Fluid && first.WithFluid == second.WithFluid && first.WithBlock == second.WithBlock && TagName(first.WithTag) == TagName(second.WithTag))
        {
            return (!first.HasSource || !second.HasSource || first.Source == second.Source) && (Places(first) & Places(second)) != 0;
        }

        // The same two fluids, written the other way: each condition on a source is then about another cell.
        return first.WithFluid.Length > 0 && first.Fluid == second.WithFluid && first.WithFluid == second.Fluid && (Places(first) & Turned(Places(second))) != 0;
    }

    private static int Places(Schemas.FluidReaction content) => !content.HasAbove ? Above | Beside | Below : content.Above ? Above : Beside | Below;

    private static int Turned(int places) => (places & Beside) | ((places & Above) != 0 ? Below : 0) | ((places & Below) != 0 ? Above : 0);

    private static void CheckResult(ReactionResult? result, string path, List<FluidRuleProblem> problems)
    {
        if (result is null) return;
        int kinds = (result.Block.Length > 0 ? 1 : 0) + (result.Fluid.Length > 0 ? 1 : 0) + (result.Empty ? 1 : 0);
        if (kinds != 1) problems.Add(new FluidRuleProblem(InvalidResult, "a result is a block, a fluid, or empty=\"true\"", path));
        if (result.Block == AirBlock) problems.Add(new FluidRuleProblem(InvalidResult, "write empty=\"true\" for a cell that is left with nothing", path));
        if (result.Source && result.Fluid.Length == 0) problems.Add(new FluidRuleProblem(InvalidResult, "only a fluid is a source", path));
    }
}
