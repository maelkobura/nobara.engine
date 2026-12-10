// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Audio.Network.Tests.Samples;
using Nobara.Audio.Network.Tests.Support;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Audio.Network.Tests;

/// <summary>The sample of the guide "Play a sound from the server" does what the guide says.</summary>
public sealed class SampleTests
{
    private static readonly WorldPosition Tower = WorldPosition.FromBlocks(3, 10, 3);

    [Fact]
    public void The_bell_the_cart_and_the_rope_sound_where_the_guide_says()
    {
        using var session = SoundSession.Start(clients: 2);
        SoundEngine puller = session.Clients[0];
        SoundEngine neighbor = session.Clients[1];
        var server = new BellTowerSounds(session.Server.Game.Context);
        var client = new BellTowerSounds(puller.Game.Context);

        server.Ring(DimensionId.Default, Tower);
        session.PumpUntil(() => puller.Sounds.Statistics.Played == 1 && neighbor.Sounds.Statistics.Played == 1, 30);

        EntityId cart = session.Spawn(Tower);
        session.Frames(10);
        server.Creak(DimensionId.Default, cart);
        session.PumpUntil(() => puller.Sounds.Statistics.Played == 2 && neighbor.Sounds.Statistics.Played == 2, 30);

        uint seed = client.PullRope(Tower);
        server.RopePulled(DimensionId.Default, Tower, session.ConnectionOf(puller).Player!.Identity, seed);
        session.PumpUntil(() => neighbor.Sounds.Statistics.Played == 3, 30);
        session.Frames(5);
        Assert.Equal(2, puller.Sounds.Statistics.Received);
    }
}
