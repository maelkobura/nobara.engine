// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;
using Nobara.Items.Tests.Support;
using static Nobara.Items.Tests.Support.ItemsHarness;

namespace Nobara.Items.Tests;

public sealed class PredictionTests : IDisposable
{
    private static readonly ItemActor Player = new(42, DimensionId.Default);

    private readonly ItemsHarness _harness = new();
    private readonly List<string> _calls = [];
    private Probe _probe = null!;

    public PredictionTests()
    {
        // Eating lasts 0.1 second, 3 ticks: a sound that a client plays at once, and a consumption the server alone makes.
        _harness.Module(
            "example.food",
            Nof("Example/Food", """
                <Item><Name>Steak</Name><Content>
                  <Component ref="example.food.edible"><Duration>0.1</Duration></Component>
                </Content></Item>
                """),
            p => p.OnInitialize = probe =>
            {
                _probe = probe;
                ItemComponentType<long> edible = probe.Registry.RegisterComponent(probe.Context, "example.food.edible", v => v.GetTicks("Duration"), EqualityComparer<long>.Default);
                probe.Usage.AddHandler(probe.Context, edible, probe.Usage.Use, new Logged(_calls, "consume", UseResult.Pass), priority: 10);
                probe.Usage.AddHandler(probe.Context, edible, probe.Usage.Use, new Logged(_calls, "eat", UseResult.Prolong(3)), predicted: true);
            });
    }

    public void Dispose() => _harness.Dispose();

    private ItemStackView Steak => new(_probe.Registry.Get("item:example.food.steak"));

    /// <summary>Makes the service believe its context is a client connected to a server, as nNetwork tells it in a game.</summary>
    private static void Connect(IItemUsage usage) =>
        usage.GetType().GetProperty("Connected")!.SetValue(usage, new Func<bool>(() => true));

    [Fact]
    public void WithoutAConnectionEveryHandlerRunsForReal()
    {
        using Engine engine = _harness.Start();

        Assert.False(_probe.Usage.IsPredicting);
        Assert.Equal(UseOutcome.Started, _probe.Usage.UseItem(Player, Steak, _probe.Usage.Use, UseTarget.None));

        Assert.Equal(["consume:False", "eat:False"], _calls);
    }

    [Fact]
    public void AConnectedClientReplaysThePredictedHandlersAloneAndTellsThem()
    {
        using Engine engine = _harness.Start();
        Connect(_probe.Usage);

        Assert.True(_probe.Usage.IsPredicting);
        Assert.Equal(UseOutcome.Started, _probe.Usage.UseItem(Player, Steak, _probe.Usage.Use, UseTarget.None));
        _harness.Tick(engine, 4);

        // The prolonged use is shown and timed on the client, as a prediction to its end.
        Assert.Equal(["eat:True", "finished:True"], _calls);
        Assert.False(_probe.Usage.TryGetProlongedUse(42, out _));
    }

    [Fact]
    public void AnInterruptedPredictedUseIsStillAPrediction()
    {
        using Engine engine = _harness.Start();
        Connect(_probe.Usage);

        _probe.Usage.UseItem(Player, Steak, _probe.Usage.Use, UseTarget.None);
        Assert.True(_probe.Usage.Interrupt(42));

        Assert.Equal(["eat:True", "interrupted:True"], _calls);
    }

    [Fact]
    public void TheHandleTellsWhetherAHandlerIsPredicted()
    {
        ItemHandlerHandle? predicted = null;
        ItemHandlerHandle? authoritative = null;
        _harness.Module("example.drink", behavior: p => p.OnInitialize = probe =>
        {
            ItemComponentType<bool> drinkable = probe.Registry.RegisterComponent(probe.Context, "example.drink.drinkable", _ => true, EqualityComparer<bool>.Default);
            predicted = probe.Usage.AddHandler(probe.Context, drinkable, probe.Usage.Use, new Recorder<bool>(_calls, "sip", UseResult.Handled), predicted: true);
            authoritative = probe.Usage.AddHandler(probe.Context, drinkable, probe.Usage.Use, new Recorder<bool>(_calls, "empty", UseResult.Handled));
        });
        using Engine engine = _harness.Start();

        Assert.True(predicted!.IsPredicted);
        Assert.False(authoritative!.IsPredicted);
    }

    /// <summary>A handler that writes whether each of its calls is a prediction.</summary>
    private sealed class Logged(List<string> calls, string name, UseResult result) : IItemHandler<long>
    {
        public UseResult Use(in ItemUse<long> use)
        {
            calls.Add($"{name}:{use.IsPredicted}");
            return result;
        }

        public void UseFinished(in ItemUse<long> use) => calls.Add($"finished:{use.IsPredicted}");

        public void UseInterrupted(in ItemUse<long> use, UseInterruption reason) => calls.Add($"interrupted:{use.IsPredicted}");
    }
}
