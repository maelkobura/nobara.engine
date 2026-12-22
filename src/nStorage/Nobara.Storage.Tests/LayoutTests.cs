// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.ResourceCompiler;
using Nobara.Storage.Build;
using Nobara.Storage.Tests.Samples;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>The resource type <c>Inventory</c>, from the <c>.nof</c> file to the layout.</summary>
public sealed class LayoutTests
{
    private const string Tags = """
        <Tag registry="item"><Name>Weapons</Name><Content><Member>item:example.arms.blade</Member><Member>item:example.arms.relic</Member></Content></Tag>
        <Tag registry="item"><Name>Relics</Name><Content><Member>item:example.arms.relic</Member></Content></Tag>
        """;

    private const string Rack = """
        <Inventory><Name>Rack</Name><Content>
          <Section name="main" layout="list" size="9" maxStack="4">
            <Accept tag="#example.arms.weapons"/>
            <Refuse tag="#item:example.arms.relics"/>
            <Slot index="8" maxStack="2" insert="false"/>
          </Section>
          <Section name="bag" layout="grid" width="6" height="4" extract="false"/>
        </Content></Inventory>
        """;

    private const string RackId = "inventory:example.arms.rack";

    private static StorageHarness Start(string nof, bool development = false) =>
        new StorageHarness { Nof = ItemsNof + Tags + nof, DevelopmentMode = development }.Start();

    [Fact]
    public void ALayoutDeclaredInDataGivesTheInventory()
    {
        using StorageHarness harness = Start(Rack);

        InventoryLayout layout = harness.Inventories.GetLayout(RackId);
        Inventory rack = harness.Inventories.Create(layout);

        Assert.Same(layout, Assert.Single(harness.Inventories.Layouts));
        Assert.Equal(RackId, layout.ObjectId);
        Assert.Same(layout, rack.Layout);
        Assert.Equal(["main", "bag"], rack.Sections.Select(s => s.Name));
        SectionLayout main = rack["main"].Layout;
        Assert.Equal((SectionKind.List, 9), (main.Kind, main.Size));
        Assert.Equal(4, main.Rules.MaxStack);
        Assert.Equal("#item:example.arms.weapons", Assert.Single(main.Rules.Accept).Id);
        Assert.Equal("#item:example.arms.relics", Assert.Single(main.Rules.Refuse).Id);
        Assert.Null(main.Rules.CanInsert);
        Assert.Equal((2, false), (main.RulesOf(8).MaxStack, main.RulesOf(8).CanInsert));
        Assert.Same(SlotRules.None, main.RulesOf(0));
        SectionLayout bag = rack["bag"].Layout;
        Assert.Equal((SectionKind.Grid, 6, 4, 24), (bag.Kind, bag.Width, bag.Height, bag.Size));
        Assert.False(bag.Rules.CanExtract);
        Assert.False(harness.Inventories.TryGetLayout("inventory:example.arms.missing", out _));
        Assert.Throws<KeyNotFoundException>(() => harness.Inventories.GetLayout("inventory:example.arms.missing"));
        Assert.Throws<KeyNotFoundException>(() => rack["missing"]);
    }

    [Fact]
    public void AnOverrideChangesTheLayoutOfEveryInventoryThatUsesIt()
    {
        using StorageHarness harness = Start(Rack + """
            <Inventory override="true"><Name>Rack</Name><Content>
              <Query field="name" value="main">
                <Set field="size" value="18"/>
                <Query type="Accept"><Remove/></Query>
              </Query>
              <Query field="name" value="bag">
                <InsertAfter><Section name="belt" layout="list" size="2"/></InsertAfter>
              </Query>
            </Content></Inventory>
            """);

        Inventory first = harness.Inventories.Create(harness.Inventories.GetLayout(RackId));
        Inventory second = harness.Inventories.Create(harness.Inventories.GetLayout(RackId));

        foreach (Inventory rack in new[] { first, second })
        {
            Assert.Equal(18, rack["main"].Size);
            Assert.Empty(rack["main"].Layout.Rules.Accept);
            Assert.Equal(2, rack["belt"].Size);
        }
    }

    [Theory]
    [InlineData("<Section name=\"main\" layout=\"stack\" size=\"9\"/>", InventoryPlugin.InvalidShape)]
    [InlineData("<Section name=\"main\" layout=\"list\"/>", InventoryPlugin.InvalidShape)]
    [InlineData("<Section name=\"main\" layout=\"list\" size=\"9\" width=\"3\"/>", InventoryPlugin.InvalidShape)]
    [InlineData("<Section name=\"main\" layout=\"grid\" width=\"3\"/>", InventoryPlugin.InvalidShape)]
    [InlineData("<Section name=\"Main bag\" layout=\"list\" size=\"9\"/>", InventoryPlugin.InvalidName)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\"/><Section name=\"a\" layout=\"list\" size=\"9\"/>", InventoryPlugin.InvalidName)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\"><Slot index=\"9\"/></Section>", InventoryPlugin.InvalidSlot)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\"><Slot index=\"1\"/><Slot index=\"1\"/></Section>", InventoryPlugin.InvalidSlot)]
    [InlineData("<Section name=\"a\" layout=\"grid\" width=\"2\" height=\"2\"><Slot index=\"1\"/></Section>", InventoryPlugin.InvalidSlot)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\"><Accept tag=\"example.arms.weapons\"/></Section>", InventoryPlugin.InvalidFilter)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\"><Refuse tag=\"#block:example.arms.wood\"/></Section>", InventoryPlugin.InvalidFilter)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\" predicate=\"Wearable\"/>", InventoryPlugin.InvalidFilter)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"4000\"/><Section name=\"b\" layout=\"grid\" width=\"10\" height=\"10\"/>", InventoryPlugin.TooManySlots)]
    [InlineData("<Section name=\"a\" layout=\"grid\" width=\"2147483647\" height=\"2147483647\"/>", InventoryPlugin.TooManySlots)]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"0\"/>", "NRC310")]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\" maxStack=\"0\"/>", "NRC310")]
    public void AnInvalidLayoutFailsTheBuildAtItsPosition(string sections, string code)
    {
        CompilationResult result = Compile($"<Inventory><Name>Rack</Name>\n<Content>{sections}</Content></Inventory>");

        Assert.False(result.Success);
        Diagnostic diagnostic = Assert.Contains(code, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToLookup(d => d.Code).ToDictionary(g => g.Key, g => g.First()));
        Assert.Equal(3, diagnostic.Line);
        Assert.True(diagnostic.Column > 0);
    }

    [Theory]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\"><Accept tag=\"#example.arms.missing\"/></Section>", "#example.arms.missing")]
    [InlineData("<Section name=\"a\" layout=\"list\" size=\"9\"><Slot index=\"0\" predicate=\"example.arms.missing\"/></Section>", "example.arms.missing")]
    public void ANameThatNothingDefinesFailsTheStart(string section, string name)
    {
        using var harness = new StorageHarness { Nof = ItemsNof + $"<Inventory><Name>Rack</Name><Content>{section}</Content></Inventory>" };
        Engine engine = harness.Load();

        EngineStopException stop = Assert.Throws<EngineStopException>(engine.MainContext.Start);

        InventoryProblem problem = Assert.Single(Assert.IsType<InventoryLoadException>(stop.InnerException).Problems);
        Assert.Equal(RackId, problem.LayoutId);
        Assert.Contains(name, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("size", "3", "no slot 8")]
    [InlineData("maxStack", "0", "at least 1")]
    public void AnOverrideThatBreaksALayoutFailsTheStart(string field, string value, string message)
    {
        using var harness = new StorageHarness
        {
            Nof = ItemsNof + Tags + Rack + $"""
                <Inventory override="true"><Name>Rack</Name><Content>
                  <Query field="name" value="main"><Set field="{field}" value="{value}"/></Query>
                </Content></Inventory>
                """,
        };
        Engine engine = harness.Load();

        EngineStopException stop = Assert.Throws<EngineStopException>(engine.MainContext.Start);

        Assert.Contains(message, Assert.Single(Assert.IsType<InventoryLoadException>(stop.InnerException).Problems).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReloadedLayoutAppliesToTheNextInventories()
    {
        using StorageHarness harness = Start(Rack, development: true);
        Inventory before = harness.Inventories.Create(harness.Inventories.GetLayout(RackId));

        harness.Reload(ItemsNof + Tags + Rack.Replace("width=\"6\"", "width=\"8\"", StringComparison.Ordinal));

        Assert.Equal(24, before["bag"].Size);
        Assert.Equal(32, harness.Inventories.Create(harness.Inventories.GetLayout(RackId))["bag"].Size);

        harness.Reload(ItemsNof + Tags + Rack.Replace("#example.arms.weapons", "#example.arms.missing", StringComparison.Ordinal));

        Assert.Equal(32, harness.Inventories.GetLayout(RackId).Sections[1].Size);
        Assert.Contains(harness.Log.Entries, e => e.Message.Contains("#example.arms.missing", StringComparison.Ordinal));
    }

    [Fact]
    public void ALayoutFromCodeFollowsTheSameLimits()
    {
        Assert.Throws<ArgumentException>(() => new InventoryLayout());
        Assert.Throws<ArgumentException>(() => new InventoryLayout(SectionLayout.List("a", 1), SectionLayout.List("a", 1)));
        Assert.Throws<ArgumentException>(() => new InventoryLayout(SectionLayout.List("a", InventoryLayout.MaxSlots), SectionLayout.List("b", 1)));
        Assert.Throws<ArgumentException>(() => SectionLayout.List("Main", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SectionLayout.List("a", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SectionLayout.List("a", InventoryLayout.MaxSlots + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SectionLayout.Grid("a", int.MaxValue, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => SectionLayout.List("a", 2, slotRules: new Dictionary<int, SlotRules> { [2] = SlotRules.None }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SlotRules { MaxStack = 0 });
        Assert.Null(new InventoryLayout(SectionLayout.Grid("a", 64, 64)).ObjectId);
    }

    [Fact]
    public void PredicatesAreNamedAfterTheirModuleAndRegisteredBeforeTheStart()
    {
        using StorageHarness harness = new StorageHarness
        {
            OnInitialize = probe =>
            {
                probe.Inventories.RegisterPredicate(probe.Context, "example.arms.any", (in ItemStack _) => true);
                Assert.Throws<ArgumentException>(() => probe.Inventories.RegisterPredicate(probe.Context, "example.arms.any", (in ItemStack _) => true));
                Assert.Throws<ArgumentException>(() => probe.Inventories.RegisterPredicate(probe.Context, "example.other.any", (in ItemStack _) => true));
                Assert.Throws<ArgumentException>(() => probe.Inventories.RegisterPredicate(probe.Context, "example.arms.Any", (in ItemStack _) => true));
                Assert.Throws<InvalidOperationException>(() => probe.Inventories.Layouts);
            },
        }.Start();

        Assert.Throws<InvalidOperationException>(() => harness.Inventories.RegisterPredicate(harness.Probe.Context, "example.arms.late", (in ItemStack _) => true));
    }

    [Fact]
    public void AClientConnectedToAServerCreatesNoInventory()
    {
        using StoragePair pair = StoragePair.Start();
        var layout = new InventoryLayout(SectionLayout.List("main", 1));

        Assert.Equal(1UL, pair.Server.Inventories.Create(layout).Id);
        Assert.Equal(2UL, pair.Server.Inventories.Create(layout).Id);
        Assert.Throws<InvalidOperationException>(() => pair.Client.Inventories.Create(layout));
    }

    [Fact]
    public void TheCampOfTheGuideWorks()
    {
        var camp = new Camp();
        using StorageHarness harness = new StorageHarness
        {
            Nof = CampNof(),
            OnInitialize = probe => camp.Register(probe.Context, probe.Forge.Engraving),
        }.Start();
        Inventory chest = camp.CreateChest();
        Inventory player = camp.CreatePlayer(harness.Probe.Context);
        ItemStack arrows = harness.Stacks.Create(harness.Item("item:example.arms.arrow"), 64);
        InventoryTransaction fill = harness.Inventories.CreateTransaction();
        fill.Insert(chest["main"], arrows, 256);
        Assert.True(fill.Apply().IsAccepted);

        Assert.Equal(23 * 64, camp.RoomFor(chest["main"], arrows));
        Assert.Equal([64, 64, 64, 0], new[] { 0, 1, 2, 3 }.Select(slot => camp.Loot(chest, slot, player)));
        Assert.Equal(64, chest["main"][3].Count);

        ItemStack helmet = harness.Stacks.Create(harness.Item("item:example.arms.helmet"));
        fill.Clear();
        fill.Insert(player["equipment"].Slot(1), helmet);
        Assert.Equal(TransactionRefusal.Filter, fill.Apply().Refusal);
        fill.Clear();
        fill.Insert(player["equipment"].Slot(0), helmet);
        fill.Insert(player["equipment"].Slot(1), helmet.With(harness.Probe.Forge.Engraving, new Engraving("Dawn")));
        Assert.True(fill.Apply().IsAccepted);
        Assert.Equal(2, camp.EquipmentChanges);
    }

    [Fact]
    public void TheSharedChestOfTheGuideWorks()
    {
        var camp = new Camp();
        using StoragePair pair = StoragePair.Start(
            client => (client.Nof, client.OnInitialize) = (CampNof(), probe => new Camp().Register(probe.Context, probe.Forge.Engraving)),
            server => (server.Nof, server.OnInitialize) = (CampNof(), probe => camp.Register(probe.Context, probe.Forge.Engraving)));
        var screen = new ChestScreen(pair.Client.Probe.Context, pair.Client.Inventories);
        var doors = new ChestServer(pair.Server.Inventories);
        Inventory chest = camp.CreateChest();
        Inventory player = camp.CreatePlayer(pair.Server.Probe.Context);
        InventoryTransaction fill = pair.Server.Inventories.CreateTransaction();
        fill.Insert(chest["main"], pair.Server.Stacks.Create(pair.Server.Item("item:example.arms.arrow"), 64), 256);
        Assert.True(fill.Apply().IsAccepted);

        doors.OnPlayerEntered(pair.ServerConnection, player);
        doors.OnChestUsed(pair.ServerConnection, chest);
        pair.Pump();
        Assert.NotNull(screen.Chest);

        // The fourth stack goes above the weight that only the server checks.
        Assert.All(Enumerable.Range(0, 4), slot => Assert.True(screen.Take(slot)));
        Assert.Equal(8, screen.Redrawn);
        pair.Pump();
        Assert.Equal((1, 64), (screen.Refused, screen.Chest["main"][3].Count));
        Assert.Equal(10, screen.Redrawn);

        doors.OnChestLeft(pair.ServerConnection);
        pair.Pump();
        Assert.Null(screen.Chest);
        Assert.NotNull(screen.Player);
        Assert.False(screen.Take(3));
    }

    private static string CampNof()
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "inventories.nof"));
        int start = text.IndexOf('>', text.IndexOf("<Nobara ", StringComparison.Ordinal)) + 1;
        return text[start..text.LastIndexOf("</Nobara>", StringComparison.Ordinal)];
    }
}
