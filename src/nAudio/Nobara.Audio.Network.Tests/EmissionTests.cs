// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Reflection;
using Nobara.Audio.Network.Tests.Support;
using Nobara.Audio.Tests.Support;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Audio.Network.Tests;

/// <summary>A server plays sounds to the clients near it through the emission service.</summary>
public sealed class EmissionTests
{
    private static readonly WorldPosition Origin = WorldPosition.FromBlocks(1, 0, 1);

    [Fact]
    public void A_sound_at_a_position_plays_for_the_clients_near_it_only()
    {
        using var session = SoundSession.Start(clients: 3);
        SoundEngine near = session.Clients[0];
        SoundEngine beside = session.Clients[1];
        SoundEngine far = session.Clients[2];

        // Still in the view of the far client, but beyond the maximum distance of the event, 16 blocks.
        session.AreaOf(far).Move(WorldPosition.FromBlocks(40, 0, 1));
        session.Frames(2);
        SoundEvent bark = session.Server.Registry.Get(SoundEngine.BarkId);
        session.Server.Sounds.Emit(bark, DimensionId.Default, Origin);

        session.PumpUntil(() => near.Sounds.Statistics.Played == 1 && beside.Sounds.Statistics.Played == 1, 30);
        session.Frames(5);
        Assert.Equal(0, far.Sounds.Statistics.Received);
        Assert.Equal(new ServerSoundStatistics(Emitted: 1, Sent: 2, Unheard: 0, Unplaced: 0, 0, 0, 0), session.Server.Sounds.Statistics);
        Assert.True(session.Server.Sounds.IsAvailable);
        Assert.False(near.Sounds.IsAvailable);

        // A client that sees nothing of the position hears nothing.
        session.AreaOf(near).Move(WorldPosition.FromBlocks(100_000, 0, 1));
        session.AreaOf(beside).Move(WorldPosition.FromBlocks(100_000, 0, 1));
        session.AreaOf(far).Move(WorldPosition.FromBlocks(100_000, 0, 1));
        session.Frames(2);
        session.Server.Sounds.Emit(bark, DimensionId.Default, Origin);
        session.Frames(5);
        Assert.Equal(1, session.Server.Sounds.Statistics.Unheard);
        Assert.Equal(1, near.Sounds.Statistics.Received);
    }

    [Fact]
    public void Every_client_plays_the_same_variant_and_at_the_position_sent_far_from_the_origin()
    {
        using var session = SoundSession.Start(clients: 2);
        WorldPosition far = WorldPosition.FromBlocks(1_000_000_000, 64, -1_000_000_000);
        foreach (SoundEngine client in session.Clients)
        {
            session.AreaOf(client).MoveTo(DimensionId.Default, far);
            client.Audio.ClaimListener(client.Game.Context).Teleport(far, Quaternion.Identity);
        }

        session.Frames(2);
        SoundEvent bark = session.Server.Registry.Get(SoundEngine.BarkId);
        for (int i = 0; i < 6; i++)
        {
            session.Server.Sounds.Emit(bark, DimensionId.Default, far.Offset(new Vector3(i, 0, 0)), new SoundEmission { Seed = (uint)(i * 7919) });
        }

        session.PumpUntil(() => session.Clients.All(c => c.Sounds.Statistics.Played == 6), 30);
        session.Frames(1);
        Dictionary<int, int> first = Variants(session.Clients[0]);
        Dictionary<int, int> second = Variants(session.Clients[1]);
        Assert.Equal(6, first.Count);
        Assert.Equal(first, second);
        Assert.True(first.Values.Distinct().Count() > 1, "six seeds drew a single variant");
    }

    [Fact]
    public void The_initiator_does_not_receive_its_sound()
    {
        using var session = SoundSession.Start(clients: 2);
        SoundEngine initiator = session.Clients[0];
        SoundEngine other = session.Clients[1];
        SoundEvent bark = session.Server.Registry.Get(SoundEngine.BarkId);

        session.Server.Sounds.Emit(bark, DimensionId.Default, Origin, new SoundEmission { Initiator = session.ConnectionOf(initiator).Player!.Identity });

        session.PumpUntil(() => other.Sounds.Statistics.Played == 1, 30);
        session.Frames(5);
        Assert.Equal(0, initiator.Sounds.Statistics.Received);
    }

    [Fact]
    public void A_sound_of_an_entity_follows_it_and_skips_its_owner_and_the_clients_it_is_hidden_from()
    {
        using var session = SoundSession.Start(clients: 3);
        SoundEngine owner = session.Clients[0];
        SoundEngine watcher = session.Clients[1];
        SoundEngine hidden = session.Clients[2];
        NetworkConnection hiddenConnection = session.ConnectionOf(hidden);
        EntityId pig = session.Spawn(Origin);
        Assert.True(session.Server.Entities.TryGetNetworkId(DimensionId.Default, pig, out NetworkEntityId id));
        session.Server.Entities.SetOwner(DimensionId.Default, pig, session.ConnectionOf(owner));
        using VisibilityFilterHandle filter = session.Server.Entities.AddVisibilityFilter(session.Server.Game.Context, (client, dimension, entity) => client != hiddenConnection);
        session.PumpUntil(() => session.Server.Entities.IsHeldBy(session.ConnectionOf(owner), id) && session.Server.Entities.IsHeldBy(session.ConnectionOf(watcher), id), 30);
        session.Frames(5);
        Assert.False(session.Server.Entities.IsHeldBy(hiddenConnection, id));

        SoundEvent bark = session.Server.Registry.Get(SoundEngine.BarkId);
        session.Server.Sounds.Emit(bark, DimensionId.Default, pig, new Vector3(0, 1, 0));
        session.PumpUntil(() => owner.Sounds.Statistics.Played == 1 && watcher.Sounds.Statistics.Played == 1, 30);
        session.Frames(5);
        Assert.Equal(0, hidden.Sounds.Statistics.Received);
        Assert.Equal(2, session.Server.Sounds.Statistics.Sent);

        // The owner of the entity caused the sound: it played it already.
        session.Server.Sounds.Emit(bark, DimensionId.Default, pig, Vector3.Zero, new SoundEmission { InitiatorEntity = pig });
        session.PumpUntil(() => watcher.Sounds.Statistics.Played == 2, 30);
        session.Frames(5);
        Assert.Equal(1, owner.Sounds.Statistics.Received);

        // An entity that is not replicated has no client to hear it.
        EntityId alone = session.Server.World.Instantiate(session.Server.Game.Worlds.GetDefinition(SoundEngine.PigId));
        session.Server.Sounds.Emit(bark, DimensionId.Default, alone, Vector3.Zero);
        Assert.Equal(1, session.Server.Sounds.Statistics.Unplaced);
    }

    [Fact]
    public void A_reliable_sound_arrives_when_every_unreliable_packet_is_lost()
    {
        using var session = SoundSession.Start(clients: 1);
        SoundEngine client = session.Clients[0];
        session.Server.Game.Link.Drop = (channel, _) => channel == NetworkChannel.UnreliableMessages;
        SoundEvent bark = session.Server.Registry.Get(SoundEngine.BarkId);
        SoundEvent siren = session.Server.Registry.Get(SoundEngine.SirenId);

        session.Server.Sounds.Emit(bark, DimensionId.Default, Origin);
        session.Server.Sounds.Emit(siren, DimensionId.Default, Origin, new SoundEmission { Reliable = true, Volume = 0.5f, Pitch = 1.25f });

        session.PumpUntil(() => client.Sounds.Statistics.Played == 1, 30);
        session.Frames(5);
        Assert.Equal(1, client.Sounds.Statistics.Received);
        Assert.Equal(2, session.Server.Sounds.Statistics.Sent);
    }

    [Fact]
    public void A_client_ignores_a_malformed_sound_and_an_unknown_event()
    {
        using var session = SoundSession.Start(clients: 1);
        SoundEngine client = session.Clients[0];
        NetworkConnection connection = session.ConnectionOf(client);
        var link = (NetworkSounds)((ServerSounds)session.Server.Sounds).Link!;
        var type = (ByteMessageType)typeof(NetworkSounds).GetField("_unreliable", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(link)!;

        session.Server.Network.Send(connection, type, [0x01]);
        session.Server.Network.Send(connection, type, [0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        session.PumpUntil(() => client.Sounds.Statistics.Received == 2, 30);
        Assert.Equal(2, client.Sounds.Statistics.Ignored);
        Assert.Equal(0, client.Sounds.Statistics.Played);
    }

    [Fact]
    public void An_emission_allocates_nothing_once_warm()
    {
        using var session = SoundSession.Start(clients: 2);
        EntityId pig = session.Spawn(Origin);
        Assert.True(session.Server.Entities.TryGetNetworkId(DimensionId.Default, pig, out NetworkEntityId id));
        session.PumpUntil(() => session.Clients.All(c => session.Server.Entities.IsHeldBy(session.ConnectionOf(c), id)), 30);
        SoundEvent bark = session.Server.Registry.Get(SoundEngine.BarkId);
        IServerSounds sounds = session.Server.Sounds;
        PlayerIdentity initiator = session.ConnectionOf(session.Clients[0]).Player!.Identity;
        for (int i = 0; i < 4; i++)
        {
            sounds.Emit(bark, DimensionId.Default, Origin, new SoundEmission { Initiator = initiator });
            sounds.Emit(bark, DimensionId.Default, pig, Vector3.One, new SoundEmission { InitiatorEntity = pig, Volume = 0.5f });
        }

        long allocated = 0;
        for (int round = 0; round < 10; round++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++)
            {
                sounds.Emit(bark, DimensionId.Default, Origin, new SoundEmission { Initiator = initiator });
                sounds.Emit(bark, DimensionId.Default, pig, Vector3.One, new SoundEmission { InitiatorEntity = pig, Volume = 0.5f });
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            if (allocated == 0)
            {
                break;
            }
        }

        Assert.Equal(0, allocated);
    }

    // The variant each voice of a client plays, by the position it plays at along X.
    private static Dictionary<int, int> Variants(SoundEngine client)
    {
        TestAudioDevice device = client.Device;
        return device.Playing.ToDictionary(v => (int)MathF.Round(v.Parameters.Position.X), v => device.FramesOf(v.Buffer));
    }
}
