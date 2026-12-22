// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;
using Nobara.Network;
using Nobara.Save;
using Nobara.Save.Tests.Support;

namespace Nobara.Storage.Tests;

/// <summary>
/// The counter of unique identities, which a world keeps in a section of its
/// save when nSave is active, so that a reopened world never gives an
/// identity twice.
/// </summary>
public sealed class SavedIdentityTests
{
    private const string WorldName = "Alpha";

    private const string Relic = "item:example.save.relic";

    private const string Items = """
        <Item><Name>Relic</Name><Properties><UniqueIdentity>true</UniqueIdentity></Properties><Content/></Item>
        """;

    private readonly MemoryStorageBackend _backend = new();

    [Fact]
    public void AReopenedWorldGoesOnFromTheCounterOfItsSave()
    {
        using (var game = new Game(_backend, create: true))
        {
            Assert.Equal(new UniqueItemId(1), game.CreateRelic().Identity);
            Assert.Equal(new UniqueItemId(2), game.CreateRelic().Identity);
            Assert.True(game.Save().Succeeded);
        }

        using (var game = new Game(_backend, create: false))
        {
            Assert.Equal(3ul, game.Stacks.NextIdentity);
            Assert.Equal(new UniqueItemId(3), game.CreateRelic().Identity);
        }
    }

    [Fact]
    public void GivingAnIdentityWritesTheSectionAgain()
    {
        using var game = new Game(_backend, create: true);
        game.CreateRelic();
        SavePointResult first = game.Save();
        SavePointResult unchanged = game.Save();

        game.CreateRelic();
        SavePointResult changed = game.Save();

        Assert.True(first.Succeeded && unchanged.Succeeded && changed.Succeeded);

        // The first point writes the section of the inventories too, empty.
        Assert.Equal((2, 0, 1), (first.Sections, unchanged.Sections, changed.Sections));
    }

    /// <summary>A server with nNetwork and nStorage besides nSave, which keeps one world.</summary>
    private sealed class Game : IDisposable
    {
        private readonly SaveHarness _harness;
        private readonly Engine _engine;

        public Game(IStorageBackend backend, bool create)
        {
            _harness = new SaveHarness { WithSession = true, Resources = SaveHarness.Compile(Items) };
            _harness.Backends.Add(backend);
            _harness.Modules.Add((NetworkModule.ModuleId, typeof(NetworkModule)));
            _harness.Modules.Add((StorageModule.ModuleId, typeof(StorageModule)));
            _harness.ChooseWorld = saves =>
            {
                if (create) saves.CreateInNextSession(WorldName);
                else saves.OpenInNextSession(WorldName);
            };
            _engine = _harness.Start();
        }

        public IItemStacks Stacks => _harness.Context.Resolve<IItemStacks>();

        public ItemStack CreateRelic() => Stacks.Create(_harness.Context.Resolve<IItemRegistry>().Get(Relic));

        public SavePointResult Save()
        {
            Task<SavePointResult> point = _harness.Context.Resolve<IWorldSaves>().RequestPoint();
            _harness.TickUntil(_engine, () => point.IsCompleted);
            return point.Result;
        }

        public void Dispose()
        {
            _engine.Dispose();
            _harness.Dispose();
        }
    }
}
