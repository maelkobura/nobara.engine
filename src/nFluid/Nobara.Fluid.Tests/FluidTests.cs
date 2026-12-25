// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;

namespace Nobara.Fluid.Tests;

/// <summary>The <c>Fluid</c> resources, from their text to the registry, and the value of a cell.</summary>
public sealed class FluidTests
{
    private static CompilationResult Compile(string content) =>
        FluidHarness.Compile($"<Nobara version=\"1.0.0\" namespace=\"Example\">\n<Fluid><Name>Water</Name>\n<Content>{content}</Content></Fluid></Nobara>");

    [Theory]
    [InlineData("", "NRC308")]
    [InlineData("<Mode>Gas</Mode>", "NRC309")]
    [InlineData("<Mode>Levels</Mode><Viscosity>0</Viscosity>", "NRC310")]
    [InlineData("<Mode>Volume</Mode><FlowDistance>3</FlowDistance>", "NFLD002")]
    [InlineData("<Mode>Volume</Mode><FormsSources>true</FormsSources>", "NFLD002")]
    [InlineData("<Mode>Levels</Mode><Density>0</Density>", "NFLD003")]
    [InlineData("<Mode>Levels</Mode><Appearance color=\"blue\"/>", "NFLD001")]
    [InlineData("<Mode>Levels</Mode><Appearance><Fog color=\"#12345\"/></Appearance>", "NFLD001")]
    [InlineData("<Mode>Levels</Mode><Appearance><Fog color=\"#123456\" distance=\"0\"/></Appearance>", "NFLD003")]
    [InlineData("<Mode>Levels</Mode><Appearance><Fog/></Appearance>", "NRC308")]
    public void AnInvalidFluidIsReportedAtItsLine(string content, string code)
    {
        CompilationResult result = Compile(content);

        Assert.False(result.Success);
        Diagnostic error = Assert.Single(result.Diagnostics);
        Assert.Equal(code, error.Code);
        Assert.Equal(3, error.Line);
    }

    [Fact]
    public void TheRegistryHoldsTheSettingsOfEachFluid()
    {
        const string Lava = """
            <Fluid><Name>Lava</Name><Content><Mode>Levels</Mode><Viscosity>30</Viscosity><FlowDistance>3</FlowDistance><Density>3100</Density>
            <Appearance color="#FF8000"><Fog color="#401000" distance="2"/></Appearance></Content></Fluid>
            """;
        using FluidHarness harness = FluidHarness.Start(FluidHarness.Water + Lava + FluidHarness.Oil);

        Assert.Equal(["fluid:example.game.lava", "fluid:example.game.oil", "fluid:example.game.water"], harness.Fluids.Fluids.Select(f => f.ObjectId));
        Assert.Equal([1, 2, 3], harness.Fluids.Fluids.Select(f => f.Index));
        Fluid lava = harness.Fluid("lava");
        Assert.Equal((FluidMode.Levels, 30, 3, 3100f), (lava.Mode, lava.Viscosity, lava.FlowDistance, lava.Density));
        Assert.Equal((new FluidColor(255, 128, 0), new FluidFog(new FluidColor(64, 16, 0), 2)), (lava.Color, lava.Fog));
        Fluid oil = harness.Fluid("oil");
        Assert.Equal((FluidMode.Volume, 5, 0, 1000f), (oil.Mode, oil.Viscosity, oil.FlowDistance, oil.Density));
        Assert.Equal((FluidColor.White, null, null), (oil.Color, oil.Fog, oil.Texture));
        Assert.Equal(7, harness.Fluid("water").FlowDistance);
        Assert.Equal((true, false), (harness.Fluid("water").FormsSources, oil.FormsSources));
        Assert.False(harness.Fluids.TryGet("fluid:example.game.acid", out _));
        Assert.Throws<KeyNotFoundException>(() => harness.Fluids.Get("fluid:example.game.acid"));
    }

    [Fact]
    public void MoreFluidsThanACellCanNameStopTheStart()
    {
        static string Fluids(int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"<Fluid><Name>F{i}</Name><Content><Mode>Volume</Mode></Content></Fluid>"));
        using (FluidHarness harness = FluidHarness.Start(Fluids(IFluidRegistry.MaxFluids)))
        {
            Assert.Equal(63, harness.Fluids.Fluids[^1].Index);
        }

        Exception error = Assert.ThrowsAny<Exception>(() => FluidHarness.Start(Fluids(IFluidRegistry.MaxFluids + 1)).Dispose());
        Assert.Contains("63 at most", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACellHoldsItsFluidItsAmountAndItsMarks()
    {
        using FluidHarness harness = FluidHarness.Start();
        (Fluid water, Fluid oil) = (harness.Fluid("water"), harness.Fluid("oil"));
        foreach (Fluid fluid in new[] { water, oil })
        {
            for (int amount = 1; amount <= FluidCell.Full; amount++)
            {
                foreach (bool reservoir in new[] { false, true })
                {
                    bool source = fluid == water && amount % 2 == 0;
                    var cell = new FluidCell(fluid, amount, source, reservoir);
                    Assert.Equal((fluid.Index, amount, source, reservoir, false), (cell.FluidIndex, cell.Amount, cell.IsSource, cell.IsReservoir, cell.IsEmpty));
                    Assert.Equal(cell, FluidCell.FromRaw(cell.Raw));
                    Assert.Same(fluid, harness.Fluids.Get(cell));
                }
            }
        }

        var full = new FluidCell(water, FluidCell.Full, isSource: true, isReservoir: true);
        Assert.Equal((10, true, true), (full.WithAmount(10).Amount, full.WithAmount(10).IsSource, full.WithAmount(10).IsReservoir));
        Assert.True(full.WithAmount(0).IsEmpty);
        Assert.False(full.WithoutSource().IsSource);
        Assert.False(full.WithReservoir(false).IsReservoir);
        Assert.True(FluidCell.Empty.WithReservoir(true).IsEmpty);
        Assert.Null(harness.Fluids.Get(FluidCell.Empty));
        Assert.True(FluidCell.FromRaw(1).IsEmpty);
        Assert.True(FluidCell.FromRaw(1u << 15).IsEmpty);
        Assert.Throws<ArgumentOutOfRangeException>(() => new FluidCell(water, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FluidCell(water, 256));
        Assert.Throws<ArgumentException>(() => new FluidCell(oil, 1, isSource: true));
    }
}
