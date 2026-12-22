// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Xml.Linq;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Items;
using Nobara.Network;
using Nobara.Save;
using Nobara.Save.Tests.Support;
using Nobara.Storage.Build;
using Nobara.Storage.Tests.Samples;
using Nobara.Voxel;

namespace Nobara.Storage.Tests.Support;

/// <summary>
/// What a world gives back of the inventories of its blocks, its entities,
/// its players, and its keys, on any backend. Each reopened world has blocks,
/// items, and layouts that sort before the others, so that no index of the
/// session is the one of the save.
/// </summary>
public abstract class AttachmentSuite
{
    private const string Alpha = "Alpha";

    private const string Coin = "item:example.save.coin";

    private const string Tent = "item:example.save.tent";

    internal const string Content = """
        <Item><Name>Coin</Name><Content><MaxStack>50</MaxStack></Content></Item>
        <Item><Name>Tent</Name><Content><Component ref="nobara.storage.size"><Width>2</Width><Height>3</Height></Component></Content></Item>
        <Inventory><Name>Crate</Name><Content>
          <Section name="main" layout="list" size="9"/>
          <Section name="bag" layout="grid" width="6" height="4"/>
        </Content></Inventory>
        <Inventory><Name>Pouch</Name><Content><Section name="main" layout="list" size="2"/></Content></Inventory>
        <Block><Name>Crate</Name>
          <Properties><Inventory>inventory:example.save.crate</Inventory></Properties>
          <Content><Shape>shape:nobara.cube</Shape></Content>
        </Block>
        <Block><Name>Wardrobe</Name>
          <Properties><Inventory>inventory:example.save.pouch</Inventory></Properties>
          <Content><Shape>shape:nobara.cube</Shape><Footprint><Cell x="0" y="1" z="0"/></Footprint></Content>
        </Block>
        <Entity><Name>Pig</Name><Content>
          <Component ref="example.save.health"><Value>10</Value><Maximum>10</Maximum></Component>
        </Content></Entity>
        <Entity><Name>Mule</Name><Content>
          <Component ref="nobara.storage.inventory"><Layout>inventory:example.save.pouch</Layout></Component>
        </Content></Entity>
        """;

    // Sorted before the others: the indices of the items and the states move.
    private const string Shifted = SaveGame.Anvil + """
        <Item><Name>Apple</Name><Content/></Item>
        <Inventory><Name>Basket</Name><Content><Section name="main" layout="list" size="1"/></Content></Inventory>
        """;

    private static readonly ChunkCoordinate Origin = new(0, 0, 0);

    private static readonly ChunkCoordinate Far = new(31_250_000, 1, -31_250_000);

    private static readonly BlockCoordinate Near = new(3, 4, 5);

    protected abstract IStorageBackend Backend { get; }

    [Fact]
    public void TheInventoryOfABlockComesBackWithItsChunk()
    {
        BlockCoordinate far = new((31_250_000 * 32) + 7, 47, (-31_250_000 * 32) + 9);
        using (SaveGame game = Start(create: true))
        {
            game.Load([Origin, Far]);
            foreach (BlockCoordinate at in (BlockCoordinate[])[Near, far])
            {
                PlaceCrate(game, at);
                Assert.False(Owners(game).TryGet(At(game, at), out _));
                Assert.Equal("inventory:example.save.crate", Owners(game).GetLayout(At(game, at))?.ObjectId);
                Inventory chest = Owners(game).GetOrCreate(At(game, at));
                Assert.Same(chest, Owners(game).GetOrCreate(At(game, at)));
                Put(game, chest["main"].Slot(4), Coin, at.Y);
                PutTurned(game, chest["bag"].Cell(1, 1));
            }

            game.Save();

            // Between two points, the content comes from the cache of the save.
            Inventory before = Owners(game).GetOrCreate(At(game, Near));
            Put(game, before["main"].Slot(0), Coin, 1);
            game.UnloadAll();
            Assert.True(before.IsClosed);
            game.Load([Origin, Far]);
            Assert.True(Owners(game).TryGet(At(game, Near), out Inventory? after));
            Assert.NotSame(before, after);
            Assert.Equal(1, after["main"][0].Count);
            Verify(after, Near.Y);
            game.Save();
            game.EndSession();
        }

        using (SaveGame game = Start(create: false))
        {
            game.Load([Origin, Far]);
            foreach (BlockCoordinate at in (BlockCoordinate[])[Near, far])
            {
                Assert.True(Owners(game).TryGet(At(game, at), out Inventory? chest));
                Verify(chest, at.Y);
            }
        }

        static void Verify(Inventory chest, int coins)
        {
            Assert.Equal((Coin, coins), (chest["main"][4].Item.ObjectId, chest["main"][4].Count));
            Assert.True(chest["bag"].TryGetStack(8, out PlacedStack tent));
            Assert.Equal((7, Tent, true, 3, 2), (tent.Slot, tent.Stack.Item.ObjectId, tent.IsRotated, tent.Width, tent.Height));
        }
    }

    [Fact]
    public void AnInventoryThatNothingUsesIsSavedAgainAsItWasRead()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            PlaceCrate(game, Near);
            Put(game, Owners(game).GetOrCreate(At(game, Near))["main"].Slot(2), Coin, 12);
            game.Save();
            game.EndSession();
        }

        using (SaveGame game = Start(create: false))
        {
            // The chunk is written again for another block; nothing opened the crate.
            game.Load(Origin);
            PlaceCrate(game, new BlockCoordinate(9, 9, 9));
            game.Save();
            game.EndSession();
        }

        using SaveGame last = Start(create: false);
        last.Load(Origin);
        Assert.True(Owners(last).TryGet(At(last, Near), out Inventory? chest));
        Assert.Equal(12, chest["main"][2].Count);
    }

    [Fact]
    public void ABrokenBlockGivesItsContentToTheGame()
    {
        using SaveGame game = Start(create: true);
        game.Load(Far);
        BlockCoordinate at = new((31_250_000 * 32) + 7, 38, (-31_250_000 * 32) + 9);
        BlockCoordinate empty = new(at.X + 1, at.Y, at.Z);
        PlaceCrate(game, at);
        PlaceCrate(game, empty);
        Inventory chest = Owners(game).GetOrCreate(At(game, at));
        Owners(game).GetOrCreate(At(game, empty));
        Put(game, chest["main"].Slot(0), Coin, 7);
        PutTurned(game, chest["bag"].Cell(0, 0));
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, remains.Add);

        game.Break(at, empty);
        game.Tick(2);

        InventoryRemains found = Assert.Single(remains);
        Assert.Equal(At(game, at), found.Owner);
        Assert.Equal(new WorldPosition(31_250_000, 1, -31_250_000, new(7.5f, 6.5f, 9.5f)), found.Place!.Value.Position);
        Assert.Equal([(Coin, 7), (Tent, 1)], found.Stacks.Select(s => (s.Item.ObjectId, s.Count)));
        Assert.True(chest.IsClosed);
        Assert.False(Owners(game).TryGet(At(game, at), out _));
        Assert.Throws<InvalidOperationException>(() => Owners(game).GetOrCreate(At(game, at)));
    }

    [Fact]
    public void ABrokenBlockGivesAContentThatNothingOpenedSinceItLoaded()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            PlaceCrate(game, Near);
            Put(game, Owners(game).GetOrCreate(At(game, Near))["main"].Slot(2), Coin, 12);
            game.Save();
            game.EndSession();
        }

        using SaveGame last = Start(create: false);
        last.Load(Origin);
        var remains = new List<InventoryRemains>();
        Owners(last).SubscribeDestroyed(last.Context, remains.Add);
        last.Break(Near);
        last.Tick(2);
        Assert.Equal([(Coin, 12)], Assert.Single(remains).Stacks.Select(s => (s.Item.ObjectId, s.Count)));
    }

    [Fact]
    public void SubscribersAndRulesOfAChestEndWithItsChunk()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        PlaceCrate(game, Near);
        Inventory chest = Owners(game).GetOrCreate(At(game, Near));
        int calls = 0;
        InventoryRegistration subscriber = chest.Subscribe(game.Context, (in InventoryChanges _) => calls++);
        InventoryRegistration rule = chest.AddRule("example.save.any", (in InventoryChanges _) => true);
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, remains.Add);
        Put(game, chest["main"].Slot(0), Coin, 1);

        game.UnloadAll();

        Assert.Equal((1, true, true, true), (calls, subscriber.IsRevoked, rule.IsRevoked, chest.IsClosed));
        InventoryTransaction transaction = Inventories(game).CreateTransaction();
        transaction.Extract(chest["main"].Slot(0));
        Assert.Equal(TransactionRefusal.Unavailable, transaction.Apply().Refusal);
        Assert.Equal(1, chest["main"][0].Count);

        // The owner is only out of memory: nobody hears of a destruction.
        game.Tick(2);
        Assert.Empty(remains);
        Assert.Throws<InvalidOperationException>(() => Owners(game).GetOrCreate(At(game, Near)));
    }

    [Fact]
    public void EveryCellOfAMultiBlockNamesOneInventory()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        BlockType wardrobe = game.Blocks.Get("block:example.save.wardrobe");
        game.Place(Near, wardrobe.DefaultState);
        BlockCoordinate top = new(Near.X, Near.Y + 1, Near.Z);
        Inventory inventory = Owners(game).GetOrCreate(At(game, top));
        Assert.Same(inventory, Owners(game).GetOrCreate(At(game, Near)));
        Put(game, inventory["main"].Slot(0), Coin, 3);
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, remains.Add);

        game.Break(top);
        game.Tick(2);

        Assert.Equal(At(game, Near), Assert.Single(remains).Owner);
    }

    [Fact]
    public void AnInventoryFollowsItsBlockThroughASplitAndAMerge()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        IVoxelWorlds voxels = game.Context.Resolve<IVoxelWorlds>();
        Grid ship = voxels.CreateGrid(game.Context, DimensionId.Default, new GridOptions { Transform = SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)) });
        BlockCoordinate cell = new(5, 0, 0);
        uint crate = game.Blocks.Get("block:example.save.crate").DefaultState;
        game.Context.Resolve<IVoxelBatches>().Place(ship, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockPlacement(cell, crate), new BlockPlacement(default, crate)]);
        game.Harness.TickUntil(game.Engine, () => ship.GetBlock(cell) == crate);
        Inventory inventory = Owners(game).GetOrCreate(OfCell(ship, cell));
        Put(game, inventory["main"].Slot(0), Coin, 3);
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, remains.Add);

        Grid part = voxels.Split(game.Context, ship, [cell]);
        Put(game, inventory["main"].Slot(1), Coin, 4);
        game.Harness.TickUntil(game.Engine, () => part.GetBlock(cell) == crate && ship.GetBlock(cell) == 0);
        game.Tick(2);
        Assert.True(Owners(game).TryGet(OfCell(part, cell), out Inventory? moved));
        Assert.Same(inventory, moved);
        Assert.False(Owners(game).TryGet(OfCell(ship, cell), out _));

        voxels.Merge(game.Context, ship, part, 1, new BlockCoordinate(9, 0, 9));
        game.Harness.TickUntil(game.Engine, () => part.IsDestroyed);
        game.Tick(2);
        BlockCoordinate merged = Enumerable.Range(0, 32 * 32).Select(i => new BlockCoordinate(i & 31, 0, i >> 5)).Single(c => c != default && ship.GetBlock(c) != 0);
        Assert.True(Owners(game).TryGet(OfCell(ship, merged), out moved));
        Assert.Same(inventory, moved);
        Assert.Equal((3, 4, false), (moved["main"][0].Count, moved["main"][1].Count, moved.IsClosed));
        Assert.Empty(remains);

        // A grid destroyed whole closes the inventories of its blocks.
        voxels.Destroy(game.Context, ship);
        Assert.True(inventory.IsClosed);
    }

    [Fact]
    public void AnEntityKeepsItsInventoryWithItsChunkAndItsWorld()
    {
        var place = new WorldPosition(31_250_000, 1, -31_250_000, new(3.5f, 1f, 2.25f));
        using (SaveGame game = Start(create: true))
        {
            game.Load(Far);
            EntityId mule = SpawnMule(game, place);
            EntityId pig = game.SpawnPig(place, 4);
            Assert.False(Owners(game).TryGet(Of(mule), out _));
            Assert.Equal("inventory:example.save.pouch", Owners(game).GetLayout(Of(mule))?.ObjectId);
            Assert.Null(Owners(game).GetLayout(Of(pig)));
            Assert.Throws<InvalidOperationException>(() => Owners(game).GetOrCreate(Of(pig)));
            game.Save();

            // After a point, only what changes is written again.
            Inventory load = Owners(game).GetOrCreate(Of(mule));
            Put(game, load["main"].Slot(1), Coin, 20);
            Inventory belly = Owners(game).GetOrCreate(Of(pig), Inventories(game).GetLayout("inventory:example.save.crate"));
            Put(game, belly["main"].Slot(8), Coin, 2);
            game.Save();
            Put(game, load["main"].Slot(0), Coin, 5);

            game.UnloadAll();
            Assert.True(load.IsClosed && belly.IsClosed);
            game.Load(Far);
            game.Tick(2);
            Verify(game);
            game.Save();
            game.EndSession();
        }

        using (SaveGame game = Start(create: false))
        {
            game.Load(Far);
            game.Tick(2);
            Verify(game);
        }

        static void Verify(SaveGame game)
        {
            EntityId[] found = Carriers(game);
            Assert.Equal(2, found.Length);
            Inventory[] inventories = [.. found.Select(e => Owners(game).TryGet(Of(e), out Inventory? i) ? i : throw new InvalidOperationException("No inventory."))];
            Inventory load = inventories.Single(i => i.Layout.ObjectId == "inventory:example.save.pouch");
            Inventory belly = inventories.Single(i => i.Layout.ObjectId == "inventory:example.save.crate");
            Assert.Equal((5, 20, 2), (load["main"][0].Count, load["main"][1].Count, belly["main"][8].Count));
        }
    }

    [Fact]
    public void ADestroyedEntityGivesItsContentAndAnUnloadedOneNothing()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        WorldPosition place = WorldPosition.FromBlocks(1, 2, 3);
        (EntityId killed, EntityId away) = (SpawnMule(game, place), SpawnMule(game, place));
        Inventory inventory = Owners(game).GetOrCreate(Of(killed));
        Put(game, inventory["main"].Slot(0), Coin, 9);
        Put(game, Owners(game).GetOrCreate(Of(away))["main"].Slot(0), Coin, 1);
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, r =>
        {
            remains.Add(r);

            // The handler runs outside the world of the entity: it may change it.
            game.SpawnPig(r.Place!.Value.Position, 1);
        });

        game.World.Destroy(killed);
        Assert.True(inventory.IsClosed);
        Assert.Empty(remains);
        game.Tick();
        game.UnloadAll();
        game.Tick(2);

        InventoryRemains found = Assert.Single(remains);
        Assert.Equal((Of(killed), place, 9), (found.Owner, found.Place!.Value.Position, found.Stacks.Single().Count));
    }

    [Fact]
    public void TheEntityOfAGridCarriesAnInventory()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        Grid ship = game.Context.Resolve<IVoxelWorlds>().CreateGrid(game.Context, DimensionId.Default, new GridOptions());
        InventoryOwner owner = Of(ship.Entity);
        Inventory hold = Owners(game).GetOrCreate(owner, Inventories(game).GetLayout("inventory:example.save.crate"));
        Put(game, hold["main"].Slot(0), Coin, 9);
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, remains.Add);

        game.Context.Resolve<IVoxelWorlds>().Destroy(game.Context, ship);
        game.Tick(2);

        Assert.Equal(owner, Assert.Single(remains).Owner);
    }

    [Fact]
    public void TheInventoriesOfAGridComeBackWithIt()
    {
        var fleet = new Fleet();
        Action<ModuleContext> own = context => GridSuite.Register(context, fleet);
        BlockCoordinate cell = new(1, 0, 0);
        using (SaveGame game = Start(create: true, own))
        {
            game.Load(Origin);
            Grid ship = game.Context.Resolve<IVoxelWorlds>().CreateGrid(game.Context, DimensionId.Default, new GridOptions { Transform = SaveGame.At(WorldPosition.FromBlocks(10, 3, 4)) });
            fleet.Grids.Add(ship);
            uint crate = game.Blocks.Get("block:example.save.crate").DefaultState;
            game.Context.Resolve<IVoxelBatches>().Place(ship, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockPlacement(cell, crate)]);
            game.Harness.TickUntil(game.Engine, () => ship.GetBlock(cell) == crate);
            Put(game, Owners(game).GetOrCreate(Of(ship.Entity), Crate(game))["main"].Slot(0), Coin, 9);
            Put(game, Owners(game).GetOrCreate(OfCell(ship, cell))["main"].Slot(1), Coin, 4);
            game.Save();
        }

        fleet.Grids.Clear();
        using (SaveGame game = Start(create: false, own))
        {
            game.Load(Origin);
            game.Harness.TickUntil(game.Engine, () => fleet.Grids.Count == 1);
            Grid ship = fleet.Grids[0];
            Assert.True(Owners(game).TryGet(Of(ship.Entity), out Inventory? hold));
            Assert.True(Owners(game).TryGet(OfCell(ship, cell), out Inventory? chest));
            Assert.Equal((9, 4), (hold["main"][0].Count, chest["main"][1].Count));
        }
    }

    [Fact]
    public void AnEntityThatATickSystemDestroysGivesItsContent()
    {
        EntityId doomed = default;
        Action<ModuleContext> kill = context =>
        {
            IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
            worlds.AddSystem(context, "example.save.death", new DeathSystem(() => doomed), new EntitySystemOptions { Query = new QueryDescription { All = [worlds.WorldTransform] }, ChangesStructure = true });
        };
        using SaveGame game = SaveGame.Start(Backend, Alpha, create: true, configure: g =>
        {
            g.Harness.DevelopmentMode = true;
            Configure(g, create: true, kill, null);
        });
        game.Load(Origin);

        // The entity systems run in a dimension that simulates a chunk.
        game.Context.Resolve<IChunkLoading>().AddTicket(game.Context, game.Terrain, Origin, TicketLevel.Active);
        IVoxelWorlds voxels = game.Context.Resolve<IVoxelWorlds>();
        EntityId mule = SpawnMule(game, WorldPosition.FromBlocks(1, 2, 3));
        Put(game, Owners(game).GetOrCreate(Of(mule))["main"].Slot(0), Coin, 9);

        // The system of nVoxel destroys the grid that a merge absorbs.
        (Grid ship, Grid part) = (voxels.CreateGrid(game.Context, DimensionId.Default), voxels.CreateGrid(game.Context, DimensionId.Default));
        game.Context.Resolve<IVoxelBatches>().Place(part, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockPlacement(default, game.Blocks.Get("block:example.save.crate").DefaultState)]);
        game.Harness.TickUntil(game.Engine, () => part.GetBlock(default) != 0);
        InventoryOwner hold = Of(part.Entity);
        Put(game, Owners(game).GetOrCreate(hold, Crate(game))["main"].Slot(0), Coin, 4);
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, remains.Add);

        doomed = mule;
        voxels.Merge(game.Context, ship, part, 0, default);
        game.Harness.TickUntil(game.Engine, () => part.IsDestroyed && !game.World.IsAlive(mule));
        game.Tick(2);

        Assert.Equal([(hold, 4), (Of(mule), 9)], remains.Select(r => (r.Owner, r.Stacks.Single().Count)).OrderBy(r => r.Count));
    }

    [Fact]
    public void WhatACallbackMovesJustBeforeAPointIsInIt()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load([Origin, new ChunkCoordinate(1, 0, 0)]);
            PlaceCrate(game, Near);
            Inventory chest = Owners(game).GetOrCreate(At(game, Near));
            Put(game, chest["main"].Slot(0), Coin, 6);
            EntityId mule = SpawnMule(game, WorldPosition.FromBlocks(40, 2, 3));
            Inventory load = Owners(game).GetOrCreate(Of(mule));
            game.Save();

            // What a callback posts waits for the next frame, and the point is taken in this one.
            Task<SavePointResult>? point = null;
            game.Context.Post(
                _ =>
                {
                    InventoryTransaction transaction = Inventories(game).CreateTransaction();
                    transaction.Move(chest["main"].Slot(0), load["main"].Slot(1));
                    Assert.True(transaction.Apply().IsAccepted);
                    point = game.Saves.RequestPoint();
                },
                null);
            game.Harness.TickUntil(game.Engine, () => point is { IsCompleted: true });
            game.EndSession();
        }

        using (SaveGame game = Start(create: false))
        {
            game.Load([Origin, new ChunkCoordinate(1, 0, 0)]);
            game.Tick(2);
            Assert.True(Owners(game).TryGet(At(game, Near), out Inventory? chest));
            Assert.True(Owners(game).TryGet(Of(Assert.Single(Carriers(game))), out Inventory? load));
            Assert.Equal((0, 6), (chest["main"][0].Count, load["main"][1].Count));
        }
    }

    [Fact]
    public void ABlockBrokenAsAGridSplitsGivesItsContentOnce()
    {
        using SaveGame game = Start(create: true);
        IVoxelWorlds voxels = game.Context.Resolve<IVoxelWorlds>();
        IVoxelBatches batches = game.Context.Resolve<IVoxelBatches>();
        Grid ship = voxels.CreateGrid(game.Context, DimensionId.Default);
        BlockCoordinate cell = new(5, 0, 0);
        uint crate = game.Blocks.Get("block:example.save.crate").DefaultState;
        batches.Place(ship, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockPlacement(cell, crate)]);
        game.Harness.TickUntil(game.Engine, () => ship.GetBlock(cell) == crate);
        Put(game, Owners(game).GetOrCreate(OfCell(ship, cell))["main"].Slot(0), Coin, 3);
        var remains = new List<InventoryRemains>();
        Owners(game).SubscribeDestroyed(game.Context, remains.Add);

        batches.Break(ship, BlockActor.OfCommand("test"), BlockCause.Command, [cell]);
        Grid part = voxels.Split(game.Context, ship, [cell]);
        game.Tick(4);

        Assert.Equal(3, Assert.Single(remains).Stacks.Single().Count);
        if (part.GetBlock(cell) != 0)
        {
            Inventory copy = Owners(game).GetOrCreate(OfCell(part, cell));
            Assert.Equal((false, 0), (copy.IsClosed, copy["main"][0].Count));
        }
    }

    [Fact]
    public void APlayerFindsTheirInventoriesAgain()
    {
        Guid id;
        using (SaveGame game = StartWithPlayers(create: true))
        {
            using var link = new PlayerLink(game);
            id = link.Join("Ada").Identity.Uuid;
            var bag = InventoryOwner.OfPlayer(id, "example.save.bag");
            Assert.False(Owners(game).TryGet(bag, out _));
            Assert.Throws<InvalidOperationException>(() => Owners(game).GetOrCreate(bag));
            Assert.Throws<InvalidOperationException>(() => Owners(game).GetOrCreate(InventoryOwner.OfPlayer(Guid.NewGuid(), "example.save.bag"), Crate(game)));
            Inventory inventory = Owners(game).GetOrCreate(bag, Crate(game));
            Put(game, inventory["main"].Slot(3), Coin, 17);
            var remains = new List<InventoryRemains>();
            Owners(game).SubscribeDestroyed(game.Context, remains.Add);

            link.Leave();
            Assert.True(inventory.IsClosed);
            Assert.False(Owners(game).TryGet(bag, out _));
            Assert.Equal(id, link.Join("Ada").Identity.Uuid);
            Assert.True(Owners(game).TryGet(bag, out Inventory? back));
            Assert.Equal(17, back["main"][3].Count);
            Assert.Empty(remains);
            Put(game, back["main"].Slot(4), Coin, 1);
            game.Save();
            game.EndSession();
        }

        using (SaveGame game = StartWithPlayers(create: false))
        {
            using var link = new PlayerLink(game);
            link.Join("Ada");
            Assert.True(Owners(game).TryGet(InventoryOwner.OfPlayer(id, "example.save.bag"), out Inventory? inventory));
            Assert.Equal((17, 1), (inventory["main"][3].Count, inventory["main"][4].Count));
        }
    }

    [Fact]
    public void TheStoreroomOfTheGuideRuns()
    {
        // The names of the guide, in the namespace of the test module.
        string body = string.Concat(XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "owners.nof")).Root!.Elements()).Replace("example.arms", "example.save", StringComparison.Ordinal);
        const string Health = """<Component ref="example.save.health"><Value>10</Value><Maximum>10</Maximum></Component>""";
        byte[] resources = SaveHarness.Compile(body + $"<Entity><Name>Pig</Name><Content>{Health}</Content></Entity>", (typeof(StorageModule), new InventoryPlugin()));
        var dropped = new List<(InventoryPlace Place, ItemStack Stack)>();
        Storeroom room = null!;
        using SaveGame game = PlayerLink.StartServer(Backend, create: true, configure: g => Configure(g, create: true, context => room = new Storeroom(context, (place, stack) => dropped.Add((place, stack))), resources));
        using var link = new PlayerLink(game);
        NetworkPlayer player = link.Join("Ada");
        game.Load(Origin);
        game.Place(Near, game.Blocks.Get("block:example.save.chest").DefaultState);
        EntityId mule = SpawnMule(game, WorldPosition.FromBlocks(3, 3, 5));

        using InventoryView? chest = room.Open(player.Connection, At(game, Near));
        Assert.Null(room.Open(player.Connection, At(game, new BlockCoordinate(9, 9, 9))));
        Put(game, chest!.Inventory["main"].Slot(0), Coin, 3);
        Assert.True(room.Pour(At(game, Near), Of(mule)));
        using InventoryView? load = room.Open(player.Connection, Of(mule));
        Assert.Equal((2, 1), (chest.Inventory["main"][0].Count, load!.Inventory["main"][0].Count));
        Put(game, room.GetBag(player, Inventories(game).GetLayout("inventory:example.save.bag"))["main"].Slot(0), Coin, 1);
        Put(game, room.GetVault(4, Inventories(game).GetLayout("inventory:example.save.chest"))["main"].Slot(0), Coin, 1);

        game.Break(Near);
        game.Tick(2);

        Assert.True(chest.IsRevoked);
        Assert.Equal((Coin, 2), (dropped.Single().Stack.Item.ObjectId, dropped[0].Stack.Count));
    }

    [Fact]
    public void AnInventoryUnderAKeyWaitsForTheWorldToBeRead()
    {
        InventoryOwner vault = InventoryOwner.OfKey("example.save.vault");
        Exception? refused = null;
        using SaveGame game = Start(create: true, context => context.Resolve<IWorldSessions>().SubscribeStarting(context, _ =>
        {
            IInventoryOwners owners = context.Resolve<IInventoryOwners>();
            refused = Record.Exception(() => owners.GetOrCreate(vault, context.Resolve<IInventories>().GetLayout("inventory:example.save.crate")));
        }));

        Assert.IsType<InvalidOperationException>(refused);
        Assert.False(Owners(game).TryGet(vault, out _));
        Assert.False(Owners(game).GetOrCreate(vault, Crate(game)).IsClosed);
    }

    [Fact]
    public void AnInventoryUnderAKeyBelongsToTheWorld()
    {
        InventoryOwner vault = InventoryOwner.OfKey("example.save.vault/1");
        InventoryOwner gone = InventoryOwner.OfKey("example.save.vault/2");
        using (SaveGame game = Start(create: true))
        {
            Put(game, Owners(game).GetOrCreate(vault, Crate(game))["main"].Slot(3), Coin, 17);
            Put(game, Owners(game).GetOrCreate(gone, Crate(game))["main"].Slot(3), Coin, 5);
            game.Save();
            var remains = new List<InventoryRemains>();
            Owners(game).SubscribeDestroyed(game.Context, remains.Add);
            Assert.True(Owners(game).Destroy(gone));
            Assert.False(Owners(game).Destroy(gone));
            game.Tick(2);
            Assert.Equal((gone, null, 5), (remains.Single().Owner, remains[0].Place, remains[0].Stacks.Single().Count));
            game.Save();
            game.EndSession();
            Assert.Throws<InvalidOperationException>(() => Owners(game).TryGet(vault, out _));
        }

        using (SaveGame game = Start(create: false))
        {
            Assert.True(Owners(game).TryGet(vault, out Inventory? inventory));
            Assert.Equal(17, inventory["main"][3].Count);
            Assert.False(Owners(game).TryGet(gone, out _));
            Assert.Throws<ArgumentException>(() => Owners(game).Destroy(At(game, Near)));
        }
    }

    [Fact]
    public void ItemsThatALayoutHasNoPlaceForStayInTheSave()
    {
        InventoryOwner vault = InventoryOwner.OfKey("example.save.vault");
        using (SaveGame game = Start(create: true))
        {
            Inventory full = Owners(game).GetOrCreate(vault, Crate(game));
            for (int i = 0; i < 4; i++) Put(game, full["main"].Slot(i + 5), Coin, i + 1);
            PutTurned(game, full["bag"].Cell(0, 0));
            game.Save();
            game.EndSession();
        }

        using (SaveGame game = Start(create: false))
        {
            // Two slots only, and no bag: two stacks find a place, and three wait.
            Inventory small = Owners(game).GetOrCreate(vault, Inventories(game).GetLayout("inventory:example.save.pouch"));
            Assert.Equal((1, 2), (small["main"][0].Count, small["main"][1].Count));
            Assert.Contains(game.Harness.Log.Entries, e => e.Message.Contains("no place for 3 stacks", StringComparison.Ordinal));
            InventoryTransaction transaction = Inventories(game).CreateTransaction();
            transaction.Extract(small["main"].Slot(0));
            Assert.True(transaction.Apply().IsAccepted);
            game.Save();
            game.EndSession();
        }

        using SaveGame last = Start(create: false);
        Inventory crate = Owners(last).GetOrCreate(vault, Crate(last));
        Assert.Equal([2, 3, 4], crate["main"].Stacks.ToCounts().Order());
        Assert.Equal(Tent, crate["bag"][0].Item.ObjectId);
    }

    [Fact]
    public void AStackThatASaveCannotWriteIsRefusedByASavedInventory()
    {
        ItemComponentType<int> mark = null!;
        using SaveGame game = Start(create: true, initialize: context =>
            mark = context.Resolve<IItemRegistry>().RegisterComponent(context, "example.save.mark", v => v.GetInt("Value"), EqualityComparer<int>.Default));
        Inventory vault = Owners(game).GetOrCreate(InventoryOwner.OfKey("example.save.vault"), Crate(game));
        InventoryTransaction transaction = Inventories(game).CreateTransaction();
        transaction.Insert(vault["main"], Stacks(game).Create(Item(game, Coin), 1).With(mark, 3));

        TransactionResult result = transaction.Apply();

        Assert.Equal((TransactionRefusal.Rule, "nobara.storage.saved"), (result.Refusal, result.Rule));
    }

    [Fact]
    public void WhatHappensInTheLastFrameIsInAPointTakenAsTheSessionEnds()
    {
        InventoryOwner vault = InventoryOwner.OfKey("example.save.vault");
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            PlaceCrate(game, Near);
            EntityId mule = SpawnMule(game, WorldPosition.FromBlocks(1, 2, 3));
            Inventory load = Owners(game).GetOrCreate(Of(mule));
            game.Save();

            // The game takes the content of a broken block: the point holds it once, in the vault or in the block.
            Owners(game).SubscribeDestroyed(game.Context, r => Put(game, Owners(game).GetOrCreate(vault, Crate(game))["main"].Slot(0), Coin, r.Stacks[0].Count));
            Put(game, Owners(game).GetOrCreate(At(game, Near))["main"].Slot(0), Coin, 6);
            game.Break(Near);
            Put(game, load["main"].Slot(0), Coin, 9);
            _ = game.Saves.RequestPoint();
            game.EndSession();
        }

        using SaveGame last = Start(create: false);
        last.Load(Origin);
        last.Tick(2);
        Assert.True(Owners(last).TryGet(Of(Assert.Single(Carriers(last))), out Inventory? saved));
        Assert.Equal(9, saved["main"][0].Count);
        Assert.True(Owners(last).TryGet(vault, out saved));
        Assert.Equal(6, saved["main"][0].Count);
    }

    [Fact]
    public void ABlockThatNamesAnUnknownLayoutStopsTheStart()
    {
        const string Broken = """
            <Block><Name>Broken</Name>
              <Properties><Inventory>inventory:example.save.crate</Inventory></Properties>
              <Content><Shape>shape:nobara.cube</Shape></Content>
            </Block>
            """;
        byte[] resources = SaveHarness.Compile(Content + Broken, (typeof(StorageModule), new InventoryPlugin()));

        // As when a layout is in a module that the distribution does not have.
        int block = resources.AsSpan().IndexOf("block:example.save.broken"u8);
        int at = block + resources.AsSpan(block).IndexOf("inventory:example.save.crate"u8);
        resources[at + "inventory:example.save.".Length] = (byte)'k';
        Exception? error = Record.Exception(() => Start(create: true, resources: resources).Dispose());
        Assert.Contains("inventory:example.save.krate", error?.ToString(), StringComparison.Ordinal);
    }

    private static IInventoryOwners Owners(SaveGame game) => game.Context.Resolve<IInventoryOwners>();

    private static IInventories Inventories(SaveGame game) => game.Context.Resolve<IInventories>();

    private static IItemStacks Stacks(SaveGame game) => game.Context.Resolve<IItemStacks>();

    private static ItemType Item(SaveGame game, string item) => game.Context.Resolve<IItemRegistry>().Get(item);

    private static InventoryLayout Crate(SaveGame game) => Inventories(game).GetLayout("inventory:example.save.crate");

    private static InventoryOwner At(SaveGame game, BlockCoordinate cell) => OfCell(game.Terrain, cell);

    private static InventoryOwner OfCell(Grid grid, BlockCoordinate cell) => InventoryOwner.OfBlock(grid.Identifier, cell.X, cell.Y, cell.Z);

    private static InventoryOwner Of(EntityId entity) => InventoryOwner.OfEntity(DimensionId.Default, entity);

    private static void PlaceCrate(SaveGame game, BlockCoordinate at) => game.Place(at, game.Blocks.Get("block:example.save.crate").DefaultState);

    private static EntityId SpawnMule(SaveGame game, WorldPosition position)
    {
        IEntityWorlds worlds = game.Context.Resolve<IEntityWorlds>();
        EntityId mule = game.World.Instantiate(worlds.GetDefinition("entity:example.save.mule"));
        game.World.Add(mule, worlds.WorldTransform, SaveGame.At(position));
        return mule;
    }

    private static EntityId[] Carriers(SaveGame game)
    {
        ComponentInfo component = game.Context.Resolve<IEntityWorlds>().Components.Single(c => c.Name == "nobara.storage.inventory");
        var found = new List<EntityId>();
        foreach (ChunkView view in game.World.Query(new QueryDescription { All = [component.Handle] }))
        {
            found.AddRange(view.Entities);
        }

        return [.. found];
    }

    private static void Put(SaveGame game, InventorySlot slot, string item, int count)
    {
        InventoryTransaction transaction = Inventories(game).CreateTransaction();
        transaction.Insert(slot, Stacks(game).Create(Item(game, item), count));
        Assert.True(transaction.Apply().IsAccepted);
    }

    private static void PutTurned(SaveGame game, InventorySlot slot)
    {
        InventoryTransaction transaction = Inventories(game).CreateTransaction();
        transaction.Insert(slot, Stacks(game).Create(Item(game, Tent)), rotated: true);
        Assert.True(transaction.Apply().IsAccepted);
    }

    private static void Configure(SaveGame game, bool create, Action<ModuleContext>? initialize, byte[]? resources)
    {
        game.Harness.Resources = resources ?? SaveHarness.Compile(create ? Content : Content + Shifted, (typeof(StorageModule), new InventoryPlugin()));
        if (!game.Harness.Modules.Exists(m => m.Id == NetworkModule.ModuleId)) game.Harness.Modules.Add((NetworkModule.ModuleId, typeof(NetworkModule)));
        game.Harness.Modules.Add((StorageModule.ModuleId, typeof(StorageModule)));
        Action<ModuleContext>? before = game.Harness.OnInitialize;
        game.Harness.OnInitialize = context =>
        {
            before?.Invoke(context);
            initialize?.Invoke(context);
        };
    }

    /// <summary>A system of the game that destroys an entity, and knows nothing of inventories.</summary>
    private sealed class DeathSystem(Func<EntityId> doomed) : IEntitySystem
    {
        public void Run(in EntitySystemRun run)
        {
            EntityId entity = doomed();
            if (!entity.IsNull && run.World.IsAlive(entity)) run.Commands.Destroy(entity);
        }
    }

    private SaveGame Start(bool create, Action<ModuleContext>? initialize = null, byte[]? resources = null) =>
        SaveGame.Start(Backend, Alpha, create, configure: g => Configure(g, create, initialize, resources));

    private SaveGame StartWithPlayers(bool create) => PlayerLink.StartServer(Backend, create, configure: g => Configure(g, create, null, null));
}

/// <summary>Reads the stacks of a section as a sequence.</summary>
internal static class PlacedStacksExtensions
{
    public static List<int> ToCounts(this PlacedStacks stacks)
    {
        var counts = new List<int>();
        foreach (PlacedStack placed in stacks)
        {
            counts.Add(placed.Stack.Count);
        }

        return counts;
    }
}
