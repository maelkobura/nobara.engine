// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Network;
using Nobara.Network.Entities.Tests.Support;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>The transactions that a client predicts: accepted, refused, in conflict with another client, or left without an answer.</summary>
public sealed class PredictionTests : IDisposable
{
    private readonly InventoryRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private StoragePair Pair => _rig.Pair;

    private static TransactionResult Move(InventoryTransaction transaction, InventorySlot from, InventorySlot to, int count)
    {
        transaction.Clear();
        transaction.Move(from, to, count);
        return transaction.Apply(new InventoryCause("example.arms.drag"));
    }

    [Fact]
    public void AnAcceptedTransactionShowsAtOnceAndNeverMovesAgain()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Blade, 5);
        Pair.Pump();
        _rig.Log.Clear();

        TransactionResult result = Move(_rig.Client, shown["main"].Slot(0), shown["bag"].Cell(1, 1), 2);

        Assert.True(result.IsAccepted);
        Assert.NotEqual(0u, result.Request);
        Assert.Equal((3, 2, 2UL), (shown["main"][0].Count, shown["bag"].Cell(1, 1).Stack.Count, shown.Version));
        Assert.Equal(5, chest["main"][0].Count);

        Pair.Pump();

        InventoryRig.AssertSame(chest, shown);
        Assert.Equal(0, _rig.ClientSide.PendingCount);
        Assert.Equal([$"changed {chest.Id} example.arms.drag main[0] bag[7]", $"settled {result.Request} True"], _rig.Log);
    }

    [Fact]
    public void TheAnswerOfTheServerShowsWholeEvenWhenItsPacketsArriveOneByOne()
    {
        (Inventory first, Inventory left) = _rig.Open();
        (Inventory second, Inventory right) = _rig.Open();
        ItemStack heavy = Pair.Server.Stacks.Create(Pair.Server.Item(Blade), 8).With(Pair.Server.Probe.Sword, new Sword(new string('x', 4000), [], 1));
        _rig.Fill(first["main"].Slot(0), heavy);
        Pair.Pump();
        _rig.Log.Clear();
        var totals = new HashSet<int>();

        // The stack takes several packets, and the settlement comes in a later one than the changes.
        Pair.Client.Probe.Link.MaxPerPoll = 1;
        Assert.True(Move(_rig.Client, left["main"].Slot(0), right["main"].Slot(0), 3).IsAccepted);
        for (int i = 0; i < 40; i++)
        {
            Pair.Pump(1);
            totals.Add((left["main"][0].Count * 100) + right["main"][0].Count);
        }

        Assert.Equal([503], totals);
        InventoryRig.AssertSame(first, left);
        InventoryRig.AssertSame(second, right);
        Assert.Equal(3, _rig.Log.Count);
        Assert.StartsWith("settled", _rig.Log[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void ARefusedTransactionGivesBackTheContentOfTheServer()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();
        _rig.Log.Clear();
        ulong version = shown.Version;

        // A rule that only the server has.
        chest.AddRule("example.arms.locked", (in InventoryChanges changes) => changes.Cause.Name != InventoryCause.Request);
        TransactionResult result = Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 5);
        Assert.Equal((0, 5), (shown["main"][0].Count, shown["main"][1].Count));
        Pair.Pump();

        InventoryRig.AssertSame(chest, shown);
        Assert.Equal((5, version), (shown["main"][0].Count, shown.Version));
        Assert.Equal(
            [$"changed {chest.Id} example.arms.drag main[0] main[1]", $"changed {chest.Id} {InventoryCause.Received} main[1] main[0]", $"settled {result.Request} False"],
            _rig.Log);
    }

    [Fact]
    public void TheClientAppliesTheRulesOfTheLayoutAndAsksNothingThatTheyRefuse()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();

        TransactionResult result = Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(7), 1);

        Assert.Equal(new TransactionResult(TransactionRefusal.InsertForbidden, 0), result);
        Assert.Equal(0, _rig.ClientSide.PendingCount);

        // A transaction without any effect asks nothing either.
        _rig.Client.Clear();
        _rig.Client.Swap(shown["main"].Slot(0), shown["main"].Slot(0));
        Assert.Equal(new TransactionResult(TransactionRefusal.None), _rig.Client.Apply());
        Assert.Equal(0, _rig.ClientSide.PendingCount);
    }

    [Fact]
    public void TwoClientsThatTakeTheSameStackAtTheSameTickShareNoItem()
    {
        (StorageHarness other, NetworkConnection connection) = Pair.Join(InventoryRig.Configure);
        (Inventory chest, Inventory first) = _rig.Open(InventoryAccess.Viewer);
        (Inventory mine, Inventory myBag) = _rig.Open();
        Inventory theirs = _rig.CreateChest();
        Pair.Server.Inventories.Open(chest, connection, InventoryAccess.Viewer);
        Pair.Server.Inventories.Open(theirs, connection, InventoryAccess.Owner);
        ItemStack relic = Pair.Server.Stacks.Create(Pair.Server.Item(Relic));
        _rig.Fill(chest["main"].Slot(0), relic);
        Pair.Pump();
        Assert.True(other.Inventories.TryGetReceived(chest.Id, out Inventory? second));
        Assert.True(other.Inventories.TryGetReceived(theirs.Id, out Inventory? theirBag));
        var answers = new List<string>();
        other.Inventories.Receive(other.Probe.Context, new Recorder(answers));
        _rig.Log.Clear();

        TransactionResult a = Move(_rig.Client, first["main"].Slot(0), myBag["main"].Slot(0), 1);
        TransactionResult b = Move(other.Inventories.CreateTransaction(), second["main"].Slot(0), theirBag["main"].Slot(0), 1);

        // Both show it, until the server answers.
        Assert.Equal((relic.Identity, relic.Identity), (myBag["main"][0].Identity, theirBag["main"][0].Identity));
        Pair.Pump();

        Assert.Equal(1, mine["main"][0].Count + theirs["main"][0].Count);
        Assert.True(chest["main"][0].IsEmpty);
        InventoryRig.AssertSame(chest, first);
        InventoryRig.AssertSame(chest, second);
        InventoryRig.AssertSame(mine, myBag);
        InventoryRig.AssertSame(theirs, theirBag);
        bool won = !mine["main"][0].IsEmpty;
        Assert.Contains($"settled {a.Request} {won}", _rig.Log);
        Assert.Equal([$"settled {b.Request} {!won}"], answers);
    }

    [Fact]
    public void AChangeOfTheServerGoesUnderThePredictions()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 10);
        Pair.Pump();
        _rig.Log.Clear();

        // The server takes 4 pebbles before the requests reach it.
        TransactionResult half = Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 5);
        TransactionResult rest = Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(2), 5);
        _rig.Server.Clear();
        _rig.Server.Extract(chest["main"].Slot(0), 4);
        Assert.True(_rig.Server.Apply().IsAccepted);
        Assert.Equal((0, 5, 5), (shown["main"][0].Count, shown["main"][1].Count, shown["main"][2].Count));
        Pair.Pump();

        InventoryRig.AssertSame(chest, shown);
        Assert.Equal((1, 5, 0), (chest["main"][0].Count, chest["main"][1].Count, chest["main"][2].Count));
        Assert.Contains($"settled {half.Request} True", _rig.Log);
        Assert.Contains($"settled {rest.Request} False", _rig.Log);
    }

    [Fact]
    public void ARequestOnAnOldVersionIsRefusedAndOneOnThePredictedVersionPasses()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 10);
        Pair.Pump();
        _rig.Log.Clear();

        // The second one builds on the prediction of the first.
        TransactionResult first = Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 1);
        _rig.Client.Clear();
        _rig.Client.RequireVersion(shown, shown.Version);
        _rig.Client.Move(shown["main"].Slot(1), shown["main"].Slot(2));
        TransactionResult second = _rig.Client.Apply();
        Pair.Pump();
        Assert.Contains($"settled {first.Request} True", _rig.Log);
        Assert.Contains($"settled {second.Request} True", _rig.Log);

        _rig.Fill(chest["main"].Slot(5), Pebble, 1);
        _rig.Client.Clear();
        _rig.Client.RequireVersion(shown, shown.Version);
        _rig.Client.Move(shown["main"].Slot(2), shown["main"].Slot(3));
        TransactionResult late = _rig.Client.Apply();
        Pair.Pump();

        Assert.Contains($"settled {late.Request} False", _rig.Log);
        InventoryRig.AssertSame(chest, shown);
        Assert.Equal(1, chest["main"][2].Count);
    }

    [Fact]
    public void ARequestWithoutAnAnswerExpires()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();
        _rig.Log.Clear();

        TransactionResult result = Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 5);
        for (int i = 0; i < 149; i++)
        {
            Pair.Client.Frame();
        }

        Assert.Equal(5, shown["main"][1].Count);
        Pair.Client.Frame();
        Pair.Client.Frame();
        Assert.Equal((5, 0), (shown["main"][0].Count, shown["main"][1].Count));
        Assert.Equal($"settled {result.Request} False", _rig.Log[^1]);

        // The server applies it late: the client shows it, and hears no second answer.
        int heard = _rig.Log.Count(e => e.StartsWith("settled", StringComparison.Ordinal));
        Pair.Pump();
        InventoryRig.AssertSame(chest, shown);
        Assert.Equal(5, shown["main"][1].Count);
        Assert.Equal(heard, _rig.Log.Count(e => e.StartsWith("settled", StringComparison.Ordinal)));
    }

    [Fact]
    public void ADisconnectionDropsTheRequestsThatWait()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();
        _rig.Log.Clear();
        Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 5);

        Pair.Client.Network.Disconnect(Pair.ClientConnection);

        // The last content of the server is left, and nothing can be asked any more.
        Assert.Equal(0, _rig.ClientSide.PendingCount);
        Assert.Equal(5, shown["main"][0].Count);
        Assert.Equal($"closed {chest.Id}", _rig.Log.Single(e => !e.StartsWith("changed", StringComparison.Ordinal)));
        Assert.Equal(TransactionRefusal.Unavailable, Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 5).Refusal);
        Pair.Pump();
        Assert.Equal(5, chest["main"][0].Count + chest["main"][1].Count);
    }

    [Fact]
    public void AnInventoryClosedByTheServerTakesItsPredictionsWithIt()
    {
        Inventory chest = _rig.CreateChest();
        InventoryView view = Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Viewer);
        (Inventory mine, Inventory bag) = _rig.Open();
        Inventory shown = _rig.Copy(chest);
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();
        _rig.Log.Clear();

        TransactionResult result = Move(_rig.Client, shown["main"].Slot(0), bag["main"].Slot(0), 5);
        view.Dispose();
        Pair.Pump();

        Assert.True(shown.IsClosed);
        Assert.Equal((5, 0, 0), (chest["main"][0].Count, mine["main"][0].Count, bag["main"][0].Count));
        Assert.Equal($"settled {result.Request} False", _rig.Log[^1]);
        Assert.Equal(0, Pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void TooManyRequestsAreRefusedUntilTheServerAnswers()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 1);
        Pair.Pump();

        for (int i = 0; i < InventoryClient.MaxPending; i++)
        {
            Assert.True(Move(_rig.Client, shown["main"].Slot(i % 2), shown["main"].Slot((i + 1) % 2), 1).IsAccepted);
        }

        Assert.Equal(TransactionRefusal.Unavailable, Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 1).Refusal);
        Assert.Equal(1, shown["main"][0].Count);
        Pair.Pump();

        Assert.Equal(0, Pair.ServerConnection.RejectedMessages);
        Assert.Equal(0, _rig.ClientSide.PendingCount);
        InventoryRig.AssertSame(chest, shown);
        Assert.Equal(1, chest["main"][0].Count);
    }

    [Fact]
    public void AClientThatAsksEachFrameIsNeverRejected()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 1);
        Pair.Pump();
        int refused = 0;
        for (int i = 0; i < 600; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                int from = shown["main"][0].IsEmpty ? 1 : 0;
                refused += Move(_rig.Client, shown["main"].Slot(from), shown["main"].Slot(1 - from), 1).IsAccepted ? 0 : 1;
            }

            Pair.Pump(1);
        }

        Pair.Pump();
        Assert.InRange(refused, 1, 1799);
        Assert.Equal((0, ConnectionState.Connected), (Pair.ServerConnection.RejectedMessages, Pair.ServerConnection.State));
        InventoryRig.AssertSame(chest, shown);
    }

    [Fact]
    public void ATransactionThatNamesAClosedInventoryLeavesNoTrace()
    {
        Inventory chest = _rig.CreateChest();
        InventoryView view = Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Viewer);
        (Inventory bag, Inventory shown) = _rig.Open();
        Inventory closed = _rig.Copy(chest);
        _rig.Fill(bag["main"].Slot(0), Blade, 5);
        view.Dispose();
        Pair.Pump();

        _rig.Client.Clear();
        _rig.Client.RequireVersion(closed, closed.Version);
        _rig.Client.Move(shown["main"].Slot(0), shown["main"].Slot(1));

        Assert.Equal(TransactionRefusal.Unavailable, _rig.Client.Apply().Refusal);
        InventoryRig.AssertSame(bag, shown);
    }

    [Fact]
    public void AVersionReachedThroughTheChangeOfAnotherIsRefused()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();
        _rig.Log.Clear();

        // The server refuses the first request, and changes the chest itself: the version is that which the second one predicted.
        TransactionResult first = Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 5);
        _rig.Client.Clear();
        _rig.Client.RequireVersion(shown, shown.Version);
        _rig.Client.Move(shown["main"].Slot(1), shown["main"].Slot(2));
        TransactionResult second = _rig.Client.Apply();
        _rig.Server.Clear();
        _rig.Server.Swap(chest["main"].Slot(0), chest["main"].Slot(1));
        Assert.True(_rig.Server.Apply().IsAccepted);
        Assert.Equal(shown.Version - 1, chest.Version);
        Pair.Pump();

        Assert.Contains($"settled {first.Request} False", _rig.Log);
        Assert.Contains($"settled {second.Request} False", _rig.Log);
        Assert.Equal(5, chest["main"][1].Count);
        InventoryRig.AssertSame(chest, shown);
    }

    [Fact]
    public void ADisconnectionDropsTheRequestsOfInventoriesClosedBefore()
    {
        Inventory chest = _rig.CreateChest();
        InventoryView view = Pair.Server.Inventories.Open(chest, Pair.ServerConnection, InventoryAccess.Owner);
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();
        Inventory shown = _rig.Copy(chest);
        view.Dispose();
        Pair.Server.Frame();
        Move(_rig.Client, shown["main"].Slot(0), shown["main"].Slot(1), 5);
        Pair.Client.Frame();
        Assert.True(shown.IsClosed);
        Assert.Equal(1, _rig.ClientSide.PendingCount);
        _rig.Log.Clear();

        Pair.Client.Network.Disconnect(Pair.ClientConnection);
        Pair.Client.Frame();

        Assert.Equal(0, _rig.ClientSide.PendingCount);
        Assert.Empty(_rig.Log);
    }

    [Fact]
    public void ARequestOnlyMovesWhatTheInventoriesHold()
    {
        (_, Inventory shown) = _rig.Open();
        ItemStack stack = Pair.Client.Stacks.Create(Pair.Client.Item(Pebble));

        _rig.Client.Insert(shown["main"], stack);
        Assert.Throws<InvalidOperationException>(() => _rig.Client.Apply());
        Assert.True(_rig.Client.Simulate().IsAccepted);

        _rig.Client.Clear();
        _rig.Client.Extract(shown["main"].Slot(0));
        Assert.Throws<InvalidOperationException>(() => _rig.Client.Apply());

        _rig.Client.Clear();
        _rig.Client.IgnoreDirections = true;
        _rig.Client.Move(shown["main"].Slot(0), shown["main"]);
        Assert.Throws<InvalidOperationException>(() => _rig.Client.Apply());

        _rig.Client.Clear();
        for (int i = 0; i <= InventoryTransaction.MaxRequestOperations; i++)
        {
            _rig.Client.Move(shown["main"].Slot(0), shown["main"]);
        }

        Assert.Throws<InvalidOperationException>(() => _rig.Client.Apply());
        Assert.Equal(0, _rig.ClientSide.PendingCount);
    }

    [Fact]
    public void RandomRequestsOfTwoClientsLoseAndDuplicateNothing()
    {
        (StorageHarness other, NetworkConnection connection) = Pair.Join(InventoryRig.Configure);
        Inventory[] server = [_rig.CreateChest(), _rig.CreateChest(), _rig.CreateChest()];
        string[] items = [Blade, Pebble, Chest, Relic];
        for (int i = 0; i < 12; i++)
        {
            string item = items[i % items.Length];
            _rig.Server.Clear();
            _rig.Server.Insert(server[i % 3]["main"], Pair.Server.Stacks.Create(Pair.Server.Item(item), item is Relic or Chest ? 1 : 10));
            Assert.True(_rig.Server.Apply().IsAccepted);
        }

        // Both clients see the first inventory, and each one its own.
        Pair.Server.Inventories.Open(server[0], Pair.ServerConnection, InventoryAccess.Viewer);
        Pair.Server.Inventories.Open(server[0], connection, InventoryAccess.Viewer);
        Pair.Server.Inventories.Open(server[1], Pair.ServerConnection, InventoryAccess.Owner);
        Pair.Server.Inventories.Open(server[2], connection, InventoryAccess.Owner);
        Pair.Pump();
        string total = Total(server);
        var random = new Random(20);
        var answers = new List<string>();
        Pair.Client.Inventories.Receive(Pair.Client.Probe.Context, new Recorder(answers));
        other.Inventories.Receive(other.Probe.Context, new Recorder(answers));
        (InventoryTransaction, Inventory[])[] players =
        [
            (_rig.Client, [_rig.Copy(server[0]), _rig.Copy(server[1])]),
            (other.Inventories.CreateTransaction(), [.. new[] { server[0], server[2] }.Select(s => other.Inventories.Received.Single(r => r.Id == s.Id))]),
        ];

        Pair.Client.Probe.Link.MaxPerPoll = 2;
        int asked = 0;
        for (int frame = 0; frame < 12000; frame++)
        {
            foreach ((InventoryTransaction transaction, Inventory[] inventories) in players)
            {
                if (random.Next(5) == 0)
                {
                    transaction.Clear();
                    for (int i = random.Next(3) == 0 ? 2 : 1; i > 0; i--)
                    {
                        AddRandom(transaction, inventories, random);
                    }

                    asked += transaction.Apply().Request != 0 ? 1 : 0;
                }
            }

            // The server is late, so that the requests of the two clients cross.
            Pair.Client.Frame();
            other.Frame();
            if (frame % 12 == 0)
            {
                Pair.Server.Frame();
                Assert.Equal(total, Total(server));
            }
        }

        Pair.Client.Probe.Link.MaxPerPoll = null;
        Pair.Pump(5);

        foreach ((_, Inventory[] inventories) in players)
        {
            foreach (Inventory shown in inventories)
            {
                // The pocket of the shared inventory stays empty: nobody may use it.
                InventoryRig.AssertSame(server.Single(s => s.Id == shown.Id), shown);
            }
        }

        Assert.Equal(asked, answers.Count);
        int accepted = answers.Count(a => a.EndsWith("True", StringComparison.Ordinal));
        Assert.True(accepted > 100 && answers.Count - accepted > 20, $"{accepted} of {answers.Count} requests accepted: the clients do not compete enough.");
        Assert.All(Pair.Server.Network.Connections, c => Assert.Equal(0, c.RejectedMessages));
        Assert.DoesNotContain(Pair.Client.Log.Entries.Concat(other.Log.Entries), e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public void ChangesArePublishedAndReceivedWithoutAllocating()
    {
        (Inventory chest, Inventory shown) = _rig.Open();
        _rig.Fill(chest["main"].Slot(0), Pebble, 5);
        Pair.Pump();
        InventoryTransaction transaction = _rig.Server;
        InventoryClient client = _rig.ClientSide;
        ReplicatedObjectId id = chest.Views!.Whole!.Id;
        _rig.Changes.Dispose();

        // What the server sends for the two moves, as the client hears it: the slot left, the stack, the version.
        byte[][] there = [Clear(0), Put(1), Version(100)];
        byte[][] back = [Clear(1), Put(0), Version(101)];
        long allocated = -1;
        for (int round = 0; round < 20 && allocated != 0; round++)
        {
            Pair.Pump(2);
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2; i++)
            {
                transaction.Clear();
                transaction.Move(chest["main"].Slot(i), chest["main"].Slot(1 - i));
                transaction.Apply();
                foreach (byte[] change in i == 0 ? there : back)
                {
                    client.OnChanged(id, change);
                }

                client.OnFrameReceived();
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        }

        Assert.Equal(0, allocated);
        Assert.Equal(5, shown["main"][0].Count);

        byte[] Clear(uint slot) => Record((ref BitWriter w) =>
        {
            w.WriteBits((ulong)InventoryWireRecord.Clear, 2);
            w.WriteVarUInt32(0);
            w.WriteVarUInt32(slot);
        });

        byte[] Put(uint slot) => Record((ref BitWriter w) =>
        {
            w.WriteBits((ulong)InventoryWireRecord.Put, 2);
            w.WriteVarUInt32(0);
            w.WriteVarUInt32(slot);
            Pair.Server.Internal.WriteToClients(ref w, Pair.Server.Stacks.Create(Pair.Server.Item(Pebble), 5));
        });

        byte[] Version(ulong version) => Record((ref BitWriter w) =>
        {
            w.WriteBits((ulong)InventoryWireRecord.Version, 2);
            w.WriteVarUInt64(version);
        });
    }

    private delegate void WriteRecord(ref BitWriter writer);

    private static byte[] Record(WriteRecord write)
    {
        var writer = new BitWriter(new byte[64]);
        write(ref writer);
        return writer.WrittenSpan.ToArray();
    }

    private static void AddRandom(InventoryTransaction transaction, Inventory[] inventories, Random random)
    {
        InventorySlot from = Pick();
        InventorySlot to = Pick();
        TransferMode mode = random.Next(2) == 0 ? TransferMode.Exact : TransferMode.UpTo;
        switch (random.Next(7))
        {
            case 0:
                transaction.Move(from, to.Section, mode);
                break;
            case 1:
                transaction.Move(from, to, random.Next(1, 6), mode, random.Next(3) switch { 0 => null, 1 => true, _ => false });
                break;
            case 2:
                transaction.Move(from, to, mode);
                break;
            case 3:
                transaction.Split(from, to, random.Next(1, 4));
                break;
            case 4:
                transaction.Merge(from, to, mode);
                break;
            case 5:
                transaction.Swap(from, to);
                break;
            default:
                transaction.Rotate(inventories[random.Next(2)]["bag"].Slot(random.Next(24)));
                break;
        }

        // A filled slot more often than not, so that most operations have something to move.
        InventorySlot Pick()
        {
            InventorySection section = inventories[random.Next(5) == 0 ? 1 : 0].Sections[random.Next(2)];
            int slot = random.Next(section.Size);
            for (int i = 0; i < section.Size && section[slot].IsEmpty && random.Next(8) != 0; i++)
            {
                slot = (slot + 1) % section.Size;
            }

            return section.Slot(slot);
        }
    }

    // The number of each item, and the identities, over several inventories.
    private static string Total(Inventory[] inventories)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (InventorySection section in inventories.SelectMany(i => i.Sections))
        {
            foreach (PlacedStack placed in section.Stacks)
            {
                string key = placed.Stack.Item.ObjectId + placed.Stack.Identity;
                counts[key] = counts.GetValueOrDefault(key) + placed.Stack.Count;
            }
        }

        return string.Join(' ', counts.Select(c => $"{c.Key}={c.Value}"));
    }
}
