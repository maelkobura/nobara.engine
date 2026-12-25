// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;

namespace Nobara.Fluid.Tests;

/// <summary>The <c>FluidReaction</c> resources, those of the code, and the contacts that two of them claim.</summary>
public sealed class ReactionResourceTests
{
    private const string Fluids = FluidHarness.Water + FluidHarness.Oil + FluidWorld.Lava;
    private const string Stone = "<Result block=\"block:example.game.stone\"/>";
    private const string LavaWater = "<Fluid>fluid:example.game.lava</Fluid><WithFluid>fluid:example.game.water</WithFluid>";
    private const string WaterLava = "<Fluid>fluid:example.game.water</Fluid><WithFluid>fluid:example.game.lava</WithFluid>";

    private static string Reaction(string name, string content) => $"<FluidReaction><Name>{name}</Name><Content>{content}</Content></FluidReaction>";

    private static CompilationResult Compile(params string[] contents) =>
        FluidHarness.Compile($"<Nobara version=\"1.0.0\" namespace=\"Example/Game\">{FluidHarness.Blocks}{Fluids}{string.Concat(contents.Select((c, i) => Reaction("R" + i, c)))}</Nobara>");

    private static string FailToStart(string fluids, Action<ModuleContext>? initialize = null, string? addon = null) =>
        Assert.ThrowsAny<Exception>(() => FluidHarness.Start(fluids, initialize: initialize, addon: addon).Dispose()).ToString();

    [Theory]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid>" + Stone, "NFLD004")]
    [InlineData(LavaWater + "<WithTag>#example.wood</WithTag>" + Stone, "NFLD004")]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid><WithFluid>fluid:example.game.lava</WithFluid>" + Stone, "NFLD004")]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid><WithBlock>block:nobara.air</WithBlock>" + Stone, "NFLD004")]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid><WithTag>example.wood</WithTag>" + Stone, "NFLD004")]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid><WithTag>#item:example.wood</WithTag>" + Stone, "NFLD004")]
    [InlineData(LavaWater, "NFLD005")]
    [InlineData(LavaWater + "<Result/>", "NFLD005")]
    [InlineData(LavaWater + "<Result empty=\"true\" block=\"block:example.game.stone\"/>", "NFLD005")]
    [InlineData(LavaWater + "<Result block=\"block:nobara.air\"/>", "NFLD005")]
    [InlineData(LavaWater + "<WithResult block=\"block:example.game.stone\" source=\"true\"/>", "NFLD005")]
    public void AnInvalidReactionIsReportedWhenItIsBuilt(string content, string code)
    {
        CompilationResult result = Compile(content);

        Assert.False(result.Success);
        Assert.Equal(code, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData(LavaWater, LavaWater, true)]
    [InlineData(LavaWater + "<Source>true</Source>", LavaWater + "<Source>false</Source>", false)]
    [InlineData(LavaWater + "<Source>true</Source>", LavaWater, true)]
    [InlineData(LavaWater + "<Above>true</Above>", LavaWater + "<Above>false</Above>", false)]
    [InlineData(LavaWater, WaterLava, true)]
    [InlineData(LavaWater + "<Above>true</Above>", WaterLava + "<Above>true</Above>", false)]
    [InlineData(LavaWater + "<Above>true</Above>", WaterLava + "<Above>false</Above>", true)]
    [InlineData(LavaWater + "<Source>true</Source>", WaterLava + "<Source>false</Source>", true)]
    [InlineData(LavaWater + "<Priority>1</Priority>", LavaWater, false)]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid><WithBlock>block:example.game.slab</WithBlock>", "<Fluid>fluid:example.game.water</Fluid><WithBlock>block:example.game.slab</WithBlock>", false)]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid><WithTag>#example.wood</WithTag>", "<Fluid>fluid:example.game.lava</Fluid><WithTag>#block:example.wood</WithTag>", true)]
    public void TwoReactionsOfOnePriorityForOneContactAreAnError(string first, string second, bool isError)
    {
        CompilationResult result = Compile(first + Stone, second + Stone);

        Assert.Equal(!isError, result.Success);
        if (!isError)
        {
            // The table of the game agrees.
            using FluidHarness harness = FluidHarness.Start(Fluids + Reaction("R0", first + Stone) + Reaction("R1", second + Stone));
            Assert.Equal(2, harness.Context.Resolve<IFluidReactions>().Reactions.Count);
            return;
        }

        Diagnostic error = Assert.Single(result.Diagnostics);
        Assert.Equal("NFLD006", error.Code);
        Assert.Contains("fluidreaction:example.game.r0", error.Message, StringComparison.Ordinal);
        Assert.Contains("fluidreaction:example.game.r1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockOfATagThatHasItsOwnReactionStopsTheStart()
    {
        // The compiler does not know the members of a tag, to which any module adds.
        string planks = "<Block><Name>Planks</Name><Content><Shape>shape:nobara.cube</Shape></Content><Tags><Tag>#example.wood</Tag></Tags></Block>";
        string byTag = Reaction("ByTag", "<Fluid>fluid:example.game.lava</Fluid><WithTag>#example.wood</WithTag><WithResult empty=\"true\"/>");
        string byBlock(int priority) => Reaction("ByBlock", $"<Fluid>fluid:example.game.lava</Fluid><WithBlock>block:example.game.planks</WithBlock><Priority>{priority}</Priority>{Stone}");

        string error = FailToStart(Fluids + planks + byTag + byBlock(0));
        Assert.Contains("fluidreaction:example.game.bytag", error, StringComparison.Ordinal);
        Assert.Contains("fluidreaction:example.game.byblock", error, StringComparison.Ordinal);

        using FluidHarness harness = FluidHarness.Start(Fluids + planks + byTag + byBlock(1));
        Assert.Equal(["fluidreaction:example.game.byblock", "fluidreaction:example.game.bytag"], harness.Context.Resolve<IFluidReactions>().Reactions.Select(r => r.Id));
    }

    [Theory]
    [InlineData("<Fluid>fluid:example.game.oil</Fluid><WithFluid>fluid:example.game.water</WithFluid><Source>true</Source>" + Stone, "never a source")]
    [InlineData(LavaWater + "<Result fluid=\"fluid:example.game.oil\" source=\"true\"/>", "makes a source")]
    [InlineData(LavaWater + "<Result block=\"block:example.game.gate\"/>", "several cells")]
    [InlineData("<Fluid>fluid:example.game.lava</Fluid><WithBlock>block:example.game.gate</WithBlock>" + Stone, "several cells")]
    public void AReactionThatCannotHappenStopsTheStart(string content, string message)
    {
        const string Gate = "<Block><Name>Gate</Name><Content><Shape>shape:nobara.cube</Shape><Footprint><Cell y=\"1\"/></Footprint></Content></Block>";
        Assert.Contains(message, FailToStart(Fluids + Gate + Reaction("Odd", content)), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAddonAddsAReactionAndOverridesAnother()
    {
        string own = Reaction("Cools", LavaWater + Stone);
        const string Addon = """
            <Nobara version="1.0.0" namespace="Example/Game">
              <FluidReaction override="true"><Name>Cools</Name><Content><Priority>-1</Priority>
                <Query type="Result"><Set field="block" value="block:example.game.slab"/></Query></Content></FluidReaction>
            </Nobara>
            """;
        using FluidHarness harness = FluidHarness.Start(Fluids + own, addon: Addon);
        FluidReaction reaction = Assert.Single(harness.Context.Resolve<IFluidReactions>().Reactions);
        Assert.Equal((-1, harness.State("slab")), (reaction.Priority, reaction.Result.BlockState));
        Assert.Equal(FluidReactionResultKind.Unchanged, reaction.WithResult.Kind);

        // An override may also make two reactions meet: the start tells it.
        string raised = Reaction("Boils", LavaWater + "<Priority>1</Priority><WithResult empty=\"true\"/>");
        string error = FailToStart(Fluids + own + raised, addon: Addon.Replace("<Priority>-1", "<Priority>1", StringComparison.Ordinal));
        Assert.Contains("the same contact", error, StringComparison.Ordinal);
    }

    [Fact]
    public void CodeRegistersAReactionUntilNFluidStarts()
    {
        FluidHarness? harness = null;
        void Register(ModuleContext context)
        {
            var reactions = context.Resolve<IFluidReactions>();
            var fluids = context.Resolve<IFluidRegistry>();
            (Fluid oil, Fluid lava) = (fluids.Get("fluid:example.game.oil"), fluids.Get("fluid:example.game.lava"));
            Assert.Throws<InvalidOperationException>(() => reactions.Reactions);
            Assert.Throws<ArgumentException>(() => new FluidReaction("example.game.self", oil, oil));
            Assert.Throws<ArgumentException>(() => reactions.Register(context, new FluidReaction("example.other.burns", oil, lava) { Result = FluidReactionResult.Empty }));
            reactions.Register(context, new FluidReaction("example.game.burns", oil, lava) { Result = FluidReactionResult.Empty });
            Assert.Throws<ArgumentException>(() => reactions.Register(context, new FluidReaction("example.game.burns", oil, lava) { Result = FluidReactionResult.Empty }));
        }

        using (harness = FluidHarness.Start(Fluids, initialize: Register))
        {
            var reactions = harness.Context.Resolve<IFluidReactions>();
            Assert.Equal("example.game.burns", Assert.Single(reactions.Reactions).Id);
            Assert.Throws<InvalidOperationException>(() => reactions.Register(harness.Context, new FluidReaction("example.game.late", harness.Fluid("oil"), harness.Fluid("water")) { Result = FluidReactionResult.Empty }));
        }

        // Those of the code and those of the resources are checked together.
        string error = FailToStart(Fluids + Reaction("Same", "<Fluid>fluid:example.game.oil</Fluid><WithFluid>fluid:example.game.lava</WithFluid>" + Stone), Register);
        Assert.Contains("example.game.burns", error, StringComparison.Ordinal);
    }
}
