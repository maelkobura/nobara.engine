// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

/// <summary>Replicated objects: subscriptions, initial state, changes in order, intents and their settlement.</summary>
public sealed class ReplicatedObjectTests
{
    [Fact]
    public void Sends_the_initial_state_then_the_changes_in_order()
    {
        using Rig rig = Rig.Start();
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 3, initialSteps: 2);

        // A change before the subscription is in the initial state: it is not sent again.
        quest.Publish(Change(0, 1));
        ObjectSubscription subscription = quest.Subscribe(rig.Pair.ServerConnection);
        quest.Publish(Change(1, 5));
        quest.Publish(Change(1, 6));
        rig.Pair.Frame();
        quest.Publish(Change(0, 7));
        rig.Pair.Frame();
        rig.Pair.Frame();

        Assert.Equal(
            [$"subscribed {quest.Id.Value} v3", $"changed {quest.Id.Value} 0:0", $"changed {quest.Id.Value} 1:0", $"changed {quest.Id.Value} 1:5", $"changed {quest.Id.Value} 1:6", $"changed {quest.Id.Value} 0:7"],
            rig.Received.Log);
        Assert.True(rig.Client.Network.Objects.IsHeld(quest.Id));
        Assert.Equal(1, rig.Client.Network.Objects.Count);
        Assert.Equal([rig.Pair.ServerConnection], quest.Subscribers);
        Assert.False(subscription.IsRevoked);
        Assert.Equal(0, rig.Pair.ServerConnection.RejectedMessages);
        Assert.Equal(0, rig.Pair.ClientConnection!.RejectedMessages);
    }

    [Fact]
    public void Splits_a_large_state_and_the_changes_of_a_frame_over_several_messages()
    {
        using Rig rig = Rig.Start();
        const int Steps = 30_000;
        ReplicatedObject<QuestState, QuestChange> quest = rig.Server.Network.Objects.Create(rig.Server.Probe.Context, rig.ServerQuests.Quest, (_, changes) =>
        {
            for (int i = 0; i < Steps; i++)
            {
                changes.Add(Change(i % 64, i));
            }

            return new QuestState { Version = 1 };
        });

        quest.Subscribe(rig.Pair.ServerConnection);
        for (int i = 0; i < Steps; i++)
        {
            quest.Publish(Change(i % 64, -i));
        }

        for (int i = 0; i < 6; i++)
        {
            rig.Pair.Frame();
        }

        Assert.Equal(1 + (2 * Steps), rig.Received.Log.Count);
        Assert.Equal($"changed {quest.Id.Value} {(Steps - 1) % 64}:{Steps - 1}", rig.Received.Log[Steps]);
        Assert.Equal($"changed {quest.Id.Value} 0:0", rig.Received.Log[Steps + 1]);
        Assert.Equal($"changed {quest.Id.Value} {(Steps - 1) % 64}:{-(Steps - 1)}", rig.Received.Log[^1]);
        Assert.Equal(0, rig.Pair.ClientConnection!.RejectedMessages);
    }

    [Fact]
    public void Reaches_only_its_subscribers_and_ends_a_subscription_when_the_last_handle_goes()
    {
        using Rig rig = Rig.Start();
        using Joined other = rig.Join("Other");
        NetworkConnection first = rig.Pair.ServerConnection;
        NetworkConnection second = rig.Server.Network.Connections[1];
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        ReplicatedObject<QuestState, QuestChange> hidden = rig.CreateQuest(version: 9, initialSteps: 0);

        // The owner and an opened container: two handles, one subscription on the wire.
        ObjectSubscription owner = quest.Subscribe(first);
        ObjectSubscription opened = quest.Subscribe(first);
        ObjectSubscription visitor = quest.Subscribe(second);
        quest.Publish(Change(1, 1));
        hidden.Publish(Change(2, 2));
        other.Pump(rig);

        Assert.Equal([$"subscribed {quest.Id.Value} v1", $"changed {quest.Id.Value} 1:1"], rig.Received.Log);
        Assert.Equal([$"subscribed {quest.Id.Value} v1", $"changed {quest.Id.Value} 1:1"], other.Received.Log);

        opened.Dispose();
        visitor.Dispose();
        visitor.Dispose();
        quest.Publish(Change(1, 2));
        other.Pump(rig);

        Assert.True(opened.IsRevoked);
        Assert.False(owner.IsRevoked);
        Assert.True(quest.IsSubscribed(first));
        Assert.False(quest.IsSubscribed(second));
        Assert.Equal($"changed {quest.Id.Value} 1:2", rig.Received.Log[^1]);
        Assert.Equal([$"subscribed {quest.Id.Value} v1", $"changed {quest.Id.Value} 1:1", $"unsubscribed {quest.Id.Value}"], other.Received.Log);
        Assert.False(other.Harness.Network.Objects.IsHeld(quest.Id));
        Assert.Equal(1, rig.Server.Service.ObjectService.SubscriptionCount);

        // Disposed by its module: the last subscribers hear the end.
        quest.Dispose();
        other.Pump(rig);

        Assert.True(owner.IsRevoked);
        Assert.Equal($"unsubscribed {quest.Id.Value}", rig.Received.Log[^1]);
        Assert.Throws<ObjectDisposedException>(() => quest.Publish(Change(0, 0)));
        Assert.Throws<ObjectDisposedException>(() => quest.Subscribe(first));
        Assert.Equal(1, rig.Server.Network.Objects.Count);
        Assert.Equal(0, rig.Client.Network.Objects.Count);
    }

    [Fact]
    public void Drops_the_subscriptions_of_a_connection_that_closes()
    {
        using Rig rig = Rig.Start();
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        ObjectSubscription subscription = quest.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();
        rig.Pair.Frame();
        Assert.True(rig.Client.Network.Objects.IsHeld(quest.Id));

        rig.Server.Network.Disconnect(rig.Pair.ServerConnection);
        quest.Publish(Change(1, 1));
        rig.Pair.Frame();
        rig.Pair.Frame();

        Assert.True(subscription.IsRevoked);
        Assert.Empty(quest.Subscribers);
        Assert.Equal(0, rig.Server.Service.ObjectService.SubscriptionCount);

        // The client releases what it held when its connection closes.
        Assert.Equal($"unsubscribed {quest.Id.Value}", rig.Received.Log[^1]);
        Assert.Equal(0, rig.Client.Network.Objects.Count);
    }

    [Fact]
    public void Settles_each_intent_after_the_changes_the_module_makes()
    {
        var seen = new List<string>();
        using Rig rig = Rig.Start(server: (p, quests) => p.Network.Objects.HandleIntents(p.Context, quests.Advance, (NetworkConnection sender, ReplicatedObject target, in QuestIntent intent) =>
        {
            seen.Add($"{sender.Id} {target.Id.Value} {intent.Step}");
            if (intent.Abandon)
            {
                return false;
            }

            ((ReplicatedObject<QuestState, QuestChange>)target).Publish(Change(intent.Step, 100));
            return true;
        }));
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        ReplicatedObject<QuestState, QuestChange> other = rig.CreateQuest(version: 2, initialSteps: 0);
        quest.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();
        rig.Pair.Frame();

        uint accepted = rig.Client.Network.Objects.SendIntent(rig.ClientQuests.Advance, quest.Id, new QuestIntent { Step = 4 });
        uint refused = rig.Client.Network.Objects.SendIntent(rig.ClientQuests.Advance, quest.Id, new QuestIntent { Step = 5, Abandon = true });

        // Nothing changes on the client before the server answers.
        Assert.Equal($"subscribed {quest.Id.Value} v1", rig.Received.Log[^1]);
        Assert.Equal(2, rig.Client.Service.ObjectService.PendingIntentCount);
        rig.Pair.Frame();
        rig.Pair.Frame();

        Assert.NotEqual(0u, accepted);
        Assert.Equal(accepted + 1, refused);
        Assert.Equal(2, seen.Count);
        Assert.Equal(
            [$"subscribed {quest.Id.Value} v1", $"changed {quest.Id.Value} 4:100", $"settled {quest.Id.Value} #{accepted} True", $"settled {quest.Id.Value} #{refused} False"],
            rig.Received.Log);
        Assert.Equal(0, rig.Client.Service.ObjectService.PendingIntentCount);

        // An object the client does not hold: nothing is sent.
        Assert.Equal(0u, rig.Client.Network.Objects.SendIntent(rig.ClientQuests.Advance, other.Id, new QuestIntent { Step = 1 }));
        Assert.Equal(0, rig.Pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void Refuses_an_intent_of_a_client_that_is_not_subscribed_without_calling_the_handler()
    {
        int calls = 0;
        using Rig rig = Rig.Start(server: (p, quests) => p.Network.Objects.HandleIntents(p.Context, quests.Advance, (NetworkConnection _, ReplicatedObject _, in QuestIntent _) =>
        {
            calls++;
            return true;
        }));
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        ObjectSubscription subscription = quest.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();
        rig.Pair.Frame();

        // The intent crosses the end of the subscription.
        uint request = rig.Client.Network.Objects.SendIntent(rig.ClientQuests.Advance, quest.Id, new QuestIntent { Step = 1 });
        subscription.Dispose();
        rig.Pair.Frame();
        rig.Pair.Frame();

        Assert.Equal(0, calls);
        Assert.Equal([$"subscribed {quest.Id.Value} v1", $"unsubscribed {quest.Id.Value}", $"settled {quest.Id.Value} #{request} False"], rig.Received.Log);
        Assert.Equal(0, rig.Pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void Refuses_the_intents_rejected_for_their_rate()
    {
        using Rig rig = Rig.Start(server: (p, quests) => p.Network.Objects.HandleIntents(p.Context, quests.Hint, (NetworkConnection _, ReplicatedObject _, in QuestIntent _) => true));
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        quest.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();
        rig.Pair.Frame();

        uint[] requests = [.. Enumerable.Range(0, 3).Select(_ => rig.Client.Network.Objects.SendIntent(rig.ClientQuests.Hint, quest.Id, new QuestIntent { Step = 1 }))];
        rig.Pair.Frame();
        rig.Pair.Frame();

        // The burst of 1 passes; the next intents are rejected, and still answered.
        Assert.Equal(2, rig.Pair.ServerConnection.RejectedMessages);
        Assert.Equal(
            [$"settled {quest.Id.Value} #{requests[0]} True", $"settled {quest.Id.Value} #{requests[1]} False", $"settled {quest.Id.Value} #{requests[2]} False"],
            rig.Received.Log.Where(e => e.StartsWith("settled", StringComparison.Ordinal)));
        Assert.Equal(0, rig.Client.Service.ObjectService.PendingIntentCount);
    }

    [Fact]
    public void Rejects_and_refuses_an_intent_on_an_object_of_another_type()
    {
        int calls = 0;
        using Rig rig = Rig.Start(server: (p, quests) => p.Network.Objects.HandleIntents(p.Context, quests.Advance, (NetworkConnection _, ReplicatedObject _, in QuestIntent _) =>
        {
            calls++;
            return true;
        }));
        ReplicatedObject<QuestState, QuestChange> note = rig.Server.Network.Objects.Create(rig.Server.Probe.Context, rig.ServerQuests.Note, (_, _) => default);
        note.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();
        rig.Pair.Frame();

        // The client checks the type itself; a forged intent reaches the server.
        Assert.Throws<ArgumentException>(() => rig.Client.Network.Objects.SendIntent(rig.ClientQuests.Advance, note.Id, new QuestIntent { Step = 1 }));
        Assert.True(rig.Client.Network.Send(rig.Pair.ClientConnection!, rig.ClientQuests.Advance.Message, [(byte)note.Id.Value, 7, 4]));
        rig.Pair.Frame();
        rig.Pair.Frame();

        Assert.Equal(0, calls);
        Assert.Equal(1, rig.Pair.ServerConnection.RejectedMessages);

        // The refusal of request 7 reached the client, which never sent it.
        Assert.Equal(1, rig.Pair.ClientConnection!.RejectedMessages);
    }

    [Fact]
    public void Refuses_a_subscription_from_inside_a_writer()
    {
        using Rig rig = Rig.Start();
        ReplicatedObject<QuestState, QuestChange> other = rig.CreateQuest(version: 1, initialSteps: 0);
        ReplicatedObject<QuestState, QuestChange> quest = rig.Server.Network.Objects.Create(rig.Server.Probe.Context, rig.ServerQuests.Quest, (_, _) =>
        {
            other.Subscribe(rig.Pair.ServerConnection);
            return default;
        });

        Assert.Throws<InvalidOperationException>(() => quest.Subscribe(rig.Pair.ServerConnection));
        Assert.Empty(quest.Subscribers);
        Assert.Empty(other.Subscribers);

        // The writer of the other object still works.
        other.Subscribe(rig.Pair.ServerConnection);
        Assert.Equal([rig.Pair.ServerConnection], other.Subscribers);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0, 1, 4 })]
    [InlineData(new byte[] { 1, 0, 4 })]
    [InlineData(new byte[] { 1, 1, 4, 0, 0 })]
    public void Rejects_a_malformed_intent(byte[] payload)
    {
        int calls = 0;
        using Rig rig = Rig.Start(server: (p, quests) => p.Network.Objects.HandleIntents(p.Context, quests.Advance, (NetworkConnection _, ReplicatedObject _, in QuestIntent _) =>
        {
            calls++;
            return true;
        }));
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        Assert.Equal(1u, quest.Id.Value);
        quest.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();

        Assert.True(rig.Client.Network.Send(rig.Pair.ClientConnection!, rig.ClientQuests.Advance.Message, payload));
        rig.Pair.Frame();
        rig.Pair.Frame();

        Assert.Equal(0, calls);
        Assert.Equal(1, rig.Pair.ServerConnection.RejectedMessages);
        Assert.DoesNotContain(rig.Received.Log, e => e.StartsWith("settled", StringComparison.Ordinal));
    }

    [Fact]
    public void Ends_with_the_session_of_the_world_without_leaving_state_behind()
    {
        using Rig rig = Rig.Start(configure: h => h.DevelopmentMode = true);
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        ObjectSubscription subscription = quest.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();
        rig.Pair.Frame();

        rig.Server.Probe.Sessions.End();
        for (int i = 0; i < 4; i++)
        {
            rig.Pair.Frame();
        }

        Assert.True(quest.IsDisposed);
        Assert.True(subscription.IsRevoked);
        Assert.Equal(0, rig.Server.Network.Objects.Count);
        Assert.Equal(0, rig.Server.Service.ObjectService.SubscriptionCount);
        Assert.Equal(0, rig.Client.Network.Objects.Count);
        Assert.Equal($"unsubscribed {quest.Id.Value}", rig.Received.Log[^1]);
        Assert.DoesNotContain(rig.Server.Log.Entries, e => e.Exception is WorldStateLeakException || e.Level >= LogLevel.Error);

        // A new session numbers its objects from the start.
        rig.Server.Probe.Sessions.Start();
        rig.Server.Frame();
        Assert.Equal(1u, rig.CreateQuest(version: 1, initialSteps: 0).Id.Value);
    }

    [Fact]
    public void Publishes_and_receives_changes_without_allocating()
    {
        var counter = new CountingReceiver();
        using Rig rig = Rig.Start(client: (p, quests) => p.Network.Objects.Receive(p.Context, quests.Quest, counter), recorder: false);
        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        ReplicatedObject<QuestState, QuestChange> silent = rig.CreateQuest(version: 1, initialSteps: 0);
        quest.Subscribe(rig.Pair.ServerConnection);
        rig.Pair.Frame();
        rig.Pair.Frame();
        ObjectService objects = rig.Server.Service.ObjectService;
        NetworkConnection connection = rig.Pair.ServerConnection;
        Outbox outbox = connection.GetOutbox(NetworkChannel.Messages);

        // One frame of changes as the client reads it, captured once.
        PublishFrame(quest, silent);
        objects.Flush();
        byte[] packet = outbox.GetPacket(0).ToArray();
        outbox.Clear();
        rig.Client.Service.Receive(rig.Pair.ClientConnection!, NetworkChannel.Messages, packet);
        int before = counter.Changes;

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            PublishFrame(quest, silent);
            objects.Flush();
            outbox.Clear();
            rig.Client.Service.Receive(rig.Pair.ClientConnection!, NetworkChannel.Messages, packet);
            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        }

        Assert.Equal(0, allocated);
        Assert.True(counter.Changes >= before + 16);
        Assert.Equal(0, rig.Pair.ClientConnection!.RejectedMessages);
    }

    [Fact]
    public void Refuses_what_its_side_or_its_declaration_does_not_allow()
    {
        using Rig rig = Rig.Start();
        INetworkObjects server = rig.Server.Network.Objects;
        INetworkObjects client = rig.Client.Network.Objects;

        Assert.Throws<InvalidOperationException>(() => server.Declare<QuestState, QuestChange>("example.quest"));
        Assert.Throws<InvalidOperationException>(() => server.DeclareIntent<QuestIntent>(rig.ServerQuests.Quest, "example.quest_advance"));
        Assert.Throws<ArgumentException>(() => server.Declare<QuestState, QuestChange>(" "));
        Assert.Throws<ArgumentException>(() => server.Create(rig.Server.Probe.Context, rig.ClientQuests.Quest, (_, _) => default));
        Assert.Throws<InvalidOperationException>(() => client.Create(rig.Client.Probe.Context, rig.ClientQuests.Quest, (_, _) => default));
        Assert.Throws<InvalidOperationException>(() => server.Receive(rig.Server.Probe.Context, rig.ServerQuests.Quest, new CountingReceiver()));
        Assert.Throws<InvalidOperationException>(() => client.Receive(rig.Client.Probe.Context, rig.ClientQuests.Quest, new CountingReceiver()));
        Assert.Throws<InvalidOperationException>(() => client.HandleIntents(rig.Client.Probe.Context, rig.ClientQuests.Advance, (NetworkConnection _, ReplicatedObject _, in QuestIntent _) => true));
        Assert.Throws<InvalidOperationException>(() => server.SendIntent(rig.ServerQuests.Advance, new ReplicatedObjectId(1), default));
        Assert.Contains(rig.ServerQuests.Quest, server.Types);

        // A writer that fails leaves the connection unsubscribed.
        ReplicatedObject<QuestState, QuestChange> broken = server.Create<QuestState, QuestChange>(rig.Server.Probe.Context, rig.ServerQuests.Quest, (_, _) => throw new InvalidDataException("broken"));
        Assert.Throws<InvalidDataException>(() => broken.Subscribe(rig.Pair.ServerConnection));
        Assert.Empty(broken.Subscribers);
        Assert.Equal(0, rig.Server.Service.ObjectService.SubscriptionCount);

        ReplicatedObject<QuestState, QuestChange> quest = rig.CreateQuest(version: 1, initialSteps: 0);
        NetworkConnection closed = rig.Pair.ServerConnection;
        rig.Server.Network.Disconnect(closed);
        Assert.Throws<InvalidOperationException>(() => quest.Subscribe(closed));
        Assert.Empty(quest.Subscribers);
    }

    private static QuestChange Change(int step, int progress) => new() { Step = step, Progress = progress };

    private static void PublishFrame(ReplicatedObject<QuestState, QuestChange> quest, ReplicatedObject<QuestState, QuestChange> silent)
    {
        for (int i = 0; i < 16; i++)
        {
            quest.Publish(Change(i, i * 3));

            // Without subscribers, an object writes nothing.
            silent.Publish(Change(i, i));
        }
    }

    /// <summary>A server, a client subscribed to quests, and what the client heard.</summary>
    private sealed class Rig : IDisposable
    {
        private Rig(Pair pair, LinkHub hub, Quests serverQuests, Quests clientQuests, Recorder received)
        {
            Pair = pair;
            Hub = hub;
            ServerQuests = serverQuests;
            ClientQuests = clientQuests;
            Received = received;
        }

        public Pair Pair { get; }

        public LinkHub Hub { get; }

        public NetworkHarness Server => Pair.Server;

        public NetworkHarness Client => Pair.Client;

        public Quests ServerQuests { get; }

        public Quests ClientQuests { get; }

        public Recorder Received { get; }

        public static Rig Start(Action<Probe, Quests>? server = null, Action<Probe, Quests>? client = null, Action<NetworkHarness>? configure = null, bool recorder = true)
        {
            var hub = new LinkHub();
            var received = new Recorder();
            Quests? serverQuests = null;
            Quests? clientQuests = null;
            Pair pair = MessageTests.Link(
                hub,
                server: p =>
                {
                    serverQuests = new Quests(p.Network);
                    server?.Invoke(p, serverQuests);
                },
                client: p =>
                {
                    clientQuests = new Quests(p.Network);
                    if (recorder)
                    {
                        p.Network.Objects.Receive(p.Context, clientQuests.Quest, received);
                    }

                    client?.Invoke(p, clientQuests);
                },
                configure: configure,
                encrypt: false);
            return new Rig(pair, hub, serverQuests!, clientQuests!, received);
        }

        public ReplicatedObject<QuestState, QuestChange> CreateQuest(uint version, int initialSteps) =>
            Server.Network.Objects.Create(Server.Probe.Context, ServerQuests.Quest, (_, changes) =>
            {
                for (int i = 0; i < initialSteps; i++)
                {
                    changes.Add(Change(i, 0));
                }

                return new QuestState { Version = version };
            });

        /// <summary>Connects a second client, which receives quests too.</summary>
        public Joined Join(string name)
        {
            var other = new Recorder();
            var harness = new NetworkHarness(Side.Client)
            {
                Setup = p =>
                {
                    p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(Hub));
                    p.Network.Objects.Receive(p.Context, new Quests(p.Network).Quest, other);
                },
            };
            try
            {
                harness.Setting(NetworkSettings.Encryption, "false");
                harness.Setting(NetworkSettings.PlayerName, name);
                harness.Start();
                harness.Network.Connect("server", "link");
                for (int i = 0; i < 20 && (harness.Network.Connections[0].State != ConnectionState.Connected || Server.Network.Connections.Count(c => c.State == ConnectionState.Connected) < 2); i++)
                {
                    harness.Frame();
                    Server.Frame();
                }

                Assert.Equal(ConnectionState.Connected, harness.Network.Connections[0].State);
                return new Joined(harness, other);
            }
            catch
            {
                harness.Dispose();
                throw;
            }
        }

        public void Dispose() => Pair.Dispose();
    }

    /// <summary>A second client and what it heard.</summary>
    private sealed class Joined(NetworkHarness harness, Recorder received) : IDisposable
    {
        public NetworkHarness Harness { get; } = harness;

        public Recorder Received { get; } = received;

        /// <summary>Runs two frames of every engine.</summary>
        public void Pump(Rig rig)
        {
            for (int i = 0; i < 2; i++)
            {
                Harness.Frame();
                rig.Pair.Frame();
            }
        }

        public void Dispose() => Harness.Dispose();
    }

    /// <summary>The quests of the tests, declared the same way on both sides.</summary>
    private sealed class Quests
    {
        public Quests(INetwork network)
        {
            Quest = network.Objects.Declare<QuestState, QuestChange>("example.quest");
            Note = network.Objects.Declare<QuestState, QuestChange>("example.note");
            Advance = network.Objects.DeclareIntent<QuestIntent>(Quest, "example.quest_advance", MessageRate.Unlimited);
            Hint = network.Objects.DeclareIntent<QuestIntent>(Quest, "example.quest_hint", new MessageRate(1, 1));
        }

        public ReplicatedObjectType<QuestState, QuestChange> Quest { get; }

        /// <summary>Gets another type, with the same structs.</summary>
        public ReplicatedObjectType<QuestState, QuestChange> Note { get; }

        public ObjectIntentType<QuestIntent> Advance { get; }

        /// <summary>Gets an intent a server accepts once per second.</summary>
        public ObjectIntentType<QuestIntent> Hint { get; }
    }

    private sealed class Recorder : IReplicatedObjectReceiver<QuestState, QuestChange>
    {
        public List<string> Log { get; } = [];

        public void OnSubscribed(ReplicatedObjectId id, in QuestState state) => Log.Add($"subscribed {id.Value} v{state.Version}");

        public void OnChanged(ReplicatedObjectId id, in QuestChange change) => Log.Add($"changed {id.Value} {change.Step}:{change.Progress}");

        public void OnUnsubscribed(ReplicatedObjectId id) => Log.Add($"unsubscribed {id.Value}");

        public void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted) => Log.Add($"settled {id.Value} #{request} {accepted}");
    }

    private sealed class CountingReceiver : IReplicatedObjectReceiver<QuestState, QuestChange>
    {
        public int Changes { get; private set; }

        public void OnSubscribed(ReplicatedObjectId id, in QuestState state)
        {
        }

        public void OnChanged(ReplicatedObjectId id, in QuestChange change) => Changes++;

        public void OnUnsubscribed(ReplicatedObjectId id)
        {
        }

        public void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted)
        {
        }
    }
}

/// <summary>The state of a quest of the tests.</summary>
[NetSerializable]
internal partial struct QuestState
{
    [NetVarInt]
    public uint Version;
}

/// <summary>A change of a quest: the progress of one step.</summary>
[NetSerializable]
internal partial struct QuestChange
{
    [NetRange(0, 63)]
    public int Step;

    [NetVarInt]
    public int Progress;
}

/// <summary>An intent on a quest: advance a step, or abandon it.</summary>
[NetSerializable]
internal partial struct QuestIntent
{
    [NetRange(0, 63)]
    public int Step;

    public bool Abandon;
}
