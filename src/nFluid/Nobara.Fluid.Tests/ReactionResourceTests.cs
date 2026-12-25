// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;

namespace Nobara.Fluid.Tests;

/// <summary>The <c>FluidReaction</c> resources, those of the code, and the contacts that two of them claim.</summary>
public sealed class ReactionResourceTests
{
    private const string Fluids = FluidHarness.Water + FluidHarness.Oil + FluidWorld.Lava;
    private const string Stone = "<Result block=\"block:example.game.stone\"/>";
    private const string Planks = "<Block><Name>Planks</Name><Content><Shape>shape:nobara.cube</Shape></Content><Tags><Tag>#example.wood</Tag></Tags></Block>";
    private const string LavaWater = "<Fluid>fluid:example.game.lava</Fluid><WithFluid>fluid:example.game.water</WithFluid>";
    private const string WaterLava = "<Fluid>fluid:example.game.water</Fluid><WithFluid>fluid:example.game.lava</WithFluid>";

    private static string Reaction(string name, string content) => $"<FluidReaction><Name>{name}</Name><Content>{content}</Content></FluidReaction>";

    private static CompilationResult Compile(params string[] contents) =>
        FluidHarness.Compile($"<Nobara version=\"1.0.0\" namespace=\"Example/Game\">{FluidHarness.Blocks}{Fluids}{string.Concat(contents.Select((c, i) => Reaction("R" + i, c)))}</Nobara>");

    private static string FailToStart(string fluids, Action<ModuleContext>? initialize = null, string? addon = null) =>
        Assert.ThrowsAny<Exception>(() => FluidHarness.Start(fluids, initialize: initialize, addon: addon).Dispose()).ToString();

    private static List<string> Warnings(FluidHarness harness) =>
        [.. harness.Log.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.Contains("has the same priority", StringComparison.Ordinal)).Select(e => e.Message)];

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
    public void TwoReactionsOfOnePriorityForOneContactGiveAWarning(string first, string second, bool isWarned)
    {
        CompilationResult result = Compile(first + Stone, second + Stone);

        // The table of the game agrees with the compiler.
        Assert.True(result.Success);
        using FluidHarness harness = FluidHarness.Start(Fluids + Planks + Reaction("R0", first + Stone) + Reaction("R1", second + Stone));
        Assert.Equal(2, harness.Context.Resolve<IFluidReactions>().Reactions.Count);
        Assert.Equal(isWarned ? 1 : 0, Warnings(harness).Count);
        if (!isWarned)
        {
            Assert.Empty(result.Diagnostics);
            return;
        }

        Diagnostic warning = Assert.Single(result.Diagnostics);
        Assert.Equal(("NFLD006", DiagnosticSeverity.Warning), (warning.Code, warning.Severity));
        Assert.Contains("fluidreaction:example.game.r1", warning.Message, StringComparison.Ordinal);
        Assert.Contains("'fluidreaction:example.game.r0' wins", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockOfATagThatHasItsOwnReactionIsToldWhenTheGameStarts()
    {
        // The compiler does not know the members of a tag, to which any module adds.
        string byTag = Reaction("ByTag", "<Fluid>fluid:example.game.lava</Fluid><WithTag>#example.wood</WithTag><WithResult empty=\"true\"/>");
        string byBlock(int priority) => Reaction("ByBlock", $"<Fluid>fluid:example.game.lava</Fluid><WithBlock>block:example.game.planks</WithBlock><Priority>{priority}</Priority>{Stone}");

        using (FluidHarness same = FluidHarness.Start(Fluids + Planks + byTag + byBlock(0)))
        {
            string warning = Assert.Single(Warnings(same));
            Assert.Contains("fluidreaction:example.game.bytag: 'fluidreaction:example.game.byblock' has the same priority", warning, StringComparison.Ordinal);
        }

        using FluidHarness harness = FluidHarness.Start(Fluids + Planks + byTag + byBlock(1));
        Assert.Empty(Warnings(harness));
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
        using FluidHarness met = FluidHarness.Start(Fluids + own + raised, addon: Addon.Replace("<Priority>-1", "<Priority>1", StringComparison.Ordinal));
        Assert.Single(Warnings(met));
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
        using FluidHarness met = FluidHarness.Start(Fluids + Reaction("Same", "<Fluid>fluid:example.game.oil</Fluid><WithFluid>fluid:example.game.lava</WithFluid>" + Stone), initialize: Register);
        Assert.Contains("example.game.burns", Assert.Single(Warnings(met)), StringComparison.Ordinal);
    }
}
