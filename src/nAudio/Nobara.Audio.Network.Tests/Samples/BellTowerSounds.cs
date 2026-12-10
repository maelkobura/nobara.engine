// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;

namespace Nobara.Audio.Network.Tests.Samples;

/// <summary>
/// The sample of the guide "Play a sound from the server": the sounds of a
/// bell tower in a fictional village game. The server rings the bell and
/// makes a cart creak; a player pulls the rope of the bell, which their
/// client plays at once.
/// </summary>
public sealed class BellTowerSounds
{
    private readonly IServerSounds _server;
    private readonly IAudioSystem _audio;
    private readonly SoundEvent _bell;
    private readonly SoundEvent _creak;
    private readonly Random _seeds = new();

    public BellTowerSounds(ModuleContext context)
    {
        ISoundRegistry sounds = context.Resolve<ISoundRegistry>();
        _server = context.Resolve<IServerSounds>();
        _audio = context.Resolve<IAudioSystem>();
        _bell = sounds.Get("sound:example.game.siren");
        _creak = sounds.Get("sound:example.game.bark");
    }

    // On the server: the bell warns the whole village; it must not be lost.
    public void Ring(DimensionId dimension, in WorldPosition tower) =>
        _server.Emit(_bell, dimension, tower, new SoundEmission { Reliable = true });

    // On the server: the cart creaks; the sound follows the cart on each client that sees it.
    public void Creak(DimensionId dimension, EntityId cart) =>
        _server.Emit(_creak, dimension, cart, new Vector3(0, 0.5f, 0), new SoundEmission { Volume = 0.8f });

    // On the client: the player pulls the rope and hears it at once; the seed goes to the server with the request.
    public uint PullRope(in WorldPosition rope)
    {
        uint seed = (uint)_seeds.NextInt64(0, 1L << 32);
        _audio.PlayAt(_creak, rope, seed: seed);
        return seed;
    }

    // On the server, when the request arrives: the other players hear the same variant, the puller hears nothing more.
    public void RopePulled(DimensionId dimension, in WorldPosition rope, PlayerIdentity puller, uint seed) =>
        _server.Emit(_creak, dimension, rope, new SoundEmission { Initiator = puller, Seed = seed });
}
