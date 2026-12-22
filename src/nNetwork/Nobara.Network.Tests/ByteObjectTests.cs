// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

/// <summary>Replicated objects whose state, changes, and intents are bytes, and the end of the frames that every receiver hears.</summary>
public sealed class ByteObjectTests
{
    private const int MaxState = 100;
    private const int MaxChange = 40_000;
    private const int MaxIntent = 16;

    [Fact]
    public void Sends_the_state_then_the_changes_then_the_end_of_the_frame()
    {
        using Rig rig = Rig.Start();
        ReplicatedByteObject shelf = rig.CreateShelf("oak", "a", "");

        shelf.Subscribe(rig.Pair.ServerConnection);
        shelf.Publish("b"u8);
        rig.Pump();
        shelf.Publish("c"u8);
        rig.Pump();

        // The pump runs two frames: one without anything to say ends nothing.
        Assert.Equal(["subscribed oak", "changed a", "changed ", "changed b", "frame", "changed c", "frame"], rig.Received.Log);
        Assert.Equal(0, rig.Pair.ClientConnection!.RejectedMessages);
    }

    [Fact]
    public void Ends_the_frame_once_after_changes_that_take_several_messages()
    {
        using Rig rig = Rig.Start();
        ReplicatedByteObject shelf = rig.CreateShelf("oak");
        shelf.Subscribe(rig.Pair.ServerConnection);
        rig.Pump();
        rig.Received.Log.Clear();

        byte[] large = Encoding.UTF8.GetBytes(new string('x', MaxChange));
        for (int i = 0; i < 4; i++)
        {
            shelf.Publish(large);
        }

        rig.Pump();

        Assert.Equal(5, rig.Received.Log.Count);
        Assert.All(rig.Received.Log.Take(4), e => Assert.Equal("changed ".Length + MaxChange, e.Length));
        Assert.Equal("frame", rig.Received.Log[^1]);
    }

    [Fact]
    public void Settles_an_intent_before_the_end_of_the_frame_that_holds_its_changes()
    {
        using Rig rig = Rig.Start((sender, target, intent) =>
        {
            if (intent.SequenceEqual("no"u8))
            {
                return IntentOutcome.Refused;
            }

            ((ReplicatedByteObject)target).Publish(intent);
            return IntentOutcome.Accepted;
        });
        ReplicatedByteObject shelf = rig.CreateShelf("oak");
        shelf.Subscribe(rig.Pair.ServerConnection);
        rig.Pump();
        rig.Received.Log.Clear();

        uint accepted = rig.Send(shelf.Id, "yes"u8);
        uint refused = rig.Send(shelf.Id, "no"u8);
        rig.Pump();

        Assert.Equal(accepted + 1, refused);
        Assert.Equal(["changed yes", $"settled {accepted} True", $"settled {refused} False", "frame"], rig.Received.Log);
        Assert.Equal(0, rig.Pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void Counts_a_malformed_intent_as_a_rejection_and_still_answers_it()
    {
        using Rig rig = Rig.Start((_, _, _) => IntentOutcome.Malformed);
        ReplicatedByteObject shelf = rig.CreateShelf("oak");
        shelf.Subscribe(rig.Pair.ServerConnection);
        rig.Pump();

        uint request = rig.Send(shelf.Id, "?"u8);
        rig.Pump();

        Assert.Equal(1, rig.Pair.ServerConnection.RejectedMessages);
        Assert.Contains($"settled {request} False", rig.Received.Log);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0, 1, 4 })]
    [InlineData(new byte[] { 1, 0, 4 })]
    public void Rejects_an_intent_without_a_valid_header(byte[] payload)
    {
        int calls = 0;
        using Rig rig = Rig.Start((_, _, _) =>
        {
            calls++;
            return IntentOutcome.Accepted;
        });
        ReplicatedByteObject shelf = rig.CreateShelf("oak");
        shelf.Subscribe(rig.Pair.ServerConnection);
        rig.Pump();

        Assert.True(rig.Pair.Client.Network.Send(rig.Pair.ClientConnection!, rig.ClientTypes.Reorder.Message, payload));
        rig.Pump();

        Assert.Equal(0, calls);
        Assert.Equal(1, rig.Pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void Refuses_the_intent_of_a_client_that_is_not_subscribed_without_calling_the_handler()
    {
        int calls = 0;
        using Rig rig = Rig.Start((_, _, _) =>
        {
            calls++;
            return IntentOutcome.Accepted;
        });
        ReplicatedByteObject shelf = rig.CreateShelf("oak");
        ObjectSubscription subscription = shelf.Subscribe(rig.Pair.ServerConnection);
        rig.Pump();
        rig.Received.Log.Clear();

        uint request = rig.Send(shelf.Id, "x"u8);
        subscription.Dispose();
        rig.Pump();

        Assert.Equal(0, calls);
        Assert.Equal(["unsubscribed", $"settled {request} False", "frame"], rig.Received.Log);
        Assert.Equal(0u, rig.Send(shelf.Id, "x"u8));
    }

    [Fact]
    public void Ends_a_frame_once_the_objects_of_a_closed_connection_are_released()
    {
        using Rig rig = Rig.Start();
        rig.CreateShelf("oak").Subscribe(rig.Pair.ServerConnection);
        rig.Pump();
        rig.Received.Log.Clear();

        rig.Pair.Client.Network.Disconnect(rig.Pair.ClientConnection!);

        Assert.Equal(["unsubscribed", "frame"], rig.Received.Log);
    }

    [Fact]
    public void Refuses_what_the_type_does_not_allow()
    {
        using Rig rig = Rig.Start();
        INetworkObjects server = rig.Pair.Server.Network.Objects;
        INetworkObjects client = rig.Pair.Client.Network.Objects;
        ReplicatedByteObject shelf = rig.CreateShelf("oak");

        Assert.Throws<InvalidOperationException>(() => server.DeclareBytes("example.shelf", 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.DeclareBytes("example.other", 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.DeclareBytes("example.other", 1, 0));
        Assert.Throws<ArgumentException>(() => server.DeclareBytes("example.other", NetworkChannels.MaxReliableMessageSize, 1));
        Assert.Throws<ArgumentException>(() => server.DeclareBytes("example.other", 1, NetworkChannels.MaxReliableMessageSize));
        Assert.Throws<ArgumentException>(() => server.DeclareByteIntent(rig.ServerTypes.Shelf, "example.other", NetworkChannels.MaxReliableMessageSize));
        Assert.Throws<InvalidOperationException>(() => client.Create(rig.Pair.Client.Probe.Context, rig.ClientTypes.Shelf, (_, _) => { }));
        Assert.Throws<InvalidOperationException>(() => server.Receive(rig.Pair.Server.Probe.Context, rig.ServerTypes.Shelf, new Recorder()));
        Assert.Throws<InvalidOperationException>(() => client.HandleIntents(rig.Pair.Client.Probe.Context, rig.ClientTypes.Reorder, (_, _, _) => IntentOutcome.Accepted));
        Assert.Throws<InvalidOperationException>(() => server.SendIntent(rig.ServerTypes.Reorder, shelf.Id, "x"u8));
        Assert.Throws<ArgumentException>(() => shelf.Publish(new byte[MaxChange + 1]));
        Assert.Throws<ArgumentException>(() => rig.Send(shelf.Id, new byte[MaxIntent + 1]));

        ReplicatedByteObject wide = server.Create(rig.Pair.Server.Probe.Context, rig.ServerTypes.Shelf, (_, initial) => initial.SetState(new byte[MaxState + 1]));
        Assert.Throws<ArgumentException>(() => wide.Subscribe(rig.Pair.ServerConnection));
        ReplicatedByteObject twice = server.Create(rig.Pair.Server.Probe.Context, rig.ServerTypes.Shelf, (_, initial) =>
        {
            initial.SetState("a"u8);
            initial.SetState("b"u8);
        });
        Assert.Throws<InvalidOperationException>(() => twice.Subscribe(rig.Pair.ServerConnection));
        Assert.Empty(twice.Subscribers);
    }

    [Fact]
    public void Publishes_and_receives_changes_without_allocating()
    {
        var counter = new CountingReceiver();
        using Rig rig = Rig.Start(receiver: counter);
        ReplicatedByteObject shelf = rig.CreateShelf("oak");
        shelf.Subscribe(rig.Pair.ServerConnection);
        rig.Pump();
        ObjectService objects = rig.Pair.Server.Service.ObjectService;
        Outbox outbox = rig.Pair.ServerConnection.GetOutbox(NetworkChannel.Messages);
        PublishFrame(shelf);
        objects.Flush();
        byte[] packet = outbox.GetPacket(0).ToArray();
        outbox.Clear();
        rig.Pair.Client.Service.Receive(rig.Pair.ClientConnection!, NetworkChannel.Messages, packet);
        (int changes, int frames) = (counter.Changes, counter.Frames);

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            PublishFrame(shelf);
            objects.Flush();
            outbox.Clear();
            rig.Pair.Client.Service.Receive(rig.Pair.ClientConnection!, NetworkChannel.Messages, packet);
            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        }

        Assert.Equal(0, allocated);
        Assert.True(counter.Changes >= changes + 16);
        Assert.True(counter.Frames > frames);
    }

    private static void PublishFrame(ReplicatedByteObject shelf)
    {
        for (int i = 0; i < 16; i++)
        {
            shelf.Publish("book"u8);
        }
    }

    /// <summary>A server, a client that receives shelves, and what it heard.</summary>
    private sealed class Rig(Pair pair, Types serverTypes, Types clientTypes, Recorder received) : IDisposable
    {
        public Pair Pair { get; } = pair;

        public Types ServerTypes { get; } = serverTypes;

        public Types ClientTypes { get; } = clientTypes;

        public Recorder Received { get; } = received;

        public static Rig Start(ByteIntentHandler? handler = null, IReplicatedByteObjectReceiver? receiver = null)
        {
            var received = new Recorder();
            Types? server = null;
            Types? client = null;
            Pair pair = MessageTests.Link(
                new LinkHub(),
                server: p =>
                {
                    server = new Types(p.Network);
                    if (handler is not null)
                    {
                        p.Network.Objects.HandleIntents(p.Context, server.Reorder, handler);
                    }
                },
                client: p =>
                {
                    client = new Types(p.Network);
                    p.Network.Objects.Receive(p.Context, client.Shelf, receiver ?? received);
                },
                encrypt: false);
            return new Rig(pair, server!, client!, received);
        }

        public ReplicatedByteObject CreateShelf(string state, params string[] changes) =>
            Pair.Server.Network.Objects.Create(Pair.Server.Probe.Context, ServerTypes.Shelf, (_, initial) =>
            {
                initial.SetState(Encoding.UTF8.GetBytes(state));
                foreach (string change in changes)
                {
                    initial.Add(Encoding.UTF8.GetBytes(change));
                }
            });

        public uint Send(ReplicatedObjectId target, ReadOnlySpan<byte> intent) => Pair.Client.Network.Objects.SendIntent(ClientTypes.Reorder, target, intent);

        public void Pump()
        {
            for (int i = 0; i < 6; i++)
            {
                Pair.Frame();
            }
        }

        public void Dispose() => Pair.Dispose();
    }

    private sealed class Types
    {
        public Types(INetwork network)
        {
            Shelf = network.Objects.DeclareBytes("example.shelf", MaxState, MaxChange);
            Reorder = network.Objects.DeclareByteIntent(Shelf, "example.shelf_reorder", MaxIntent, MessageRate.Unlimited);
        }

        public ReplicatedByteObjectType Shelf { get; }

        public ByteObjectIntentType Reorder { get; }
    }

    private sealed class Recorder : IReplicatedByteObjectReceiver
    {
        public List<string> Log { get; } = [];

        public void OnSubscribed(ReplicatedObjectId id, ReadOnlySpan<byte> state) => Log.Add("subscribed " + Encoding.UTF8.GetString(state));

        public void OnChanged(ReplicatedObjectId id, ReadOnlySpan<byte> change) => Log.Add("changed " + Encoding.UTF8.GetString(change));

        public void OnUnsubscribed(ReplicatedObjectId id) => Log.Add("unsubscribed");

        public void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted) => Log.Add($"settled {request} {accepted}");

        public void OnFrameReceived() => Log.Add("frame");
    }

    private sealed class CountingReceiver : IReplicatedByteObjectReceiver
    {
        public int Changes { get; private set; }

        public int Frames { get; private set; }

        public void OnSubscribed(ReplicatedObjectId id, ReadOnlySpan<byte> state)
        {
        }

        public void OnChanged(ReplicatedObjectId id, ReadOnlySpan<byte> change) => Changes++;

        public void OnUnsubscribed(ReplicatedObjectId id)
        {
        }

        public void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted)
        {
        }

        public void OnFrameReceived() => Frames++;
    }
}
