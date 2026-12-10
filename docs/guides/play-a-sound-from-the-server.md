# Play a sound from the server

This guide plays the sounds of a bell tower in a fictional village game: the
server rings the bell for every player around it, makes a cart creak as it
rolls, and lets the other players hear the rope that one of them pulls, while
the puller hears it at once on their own client. It assumes a module that
declares sound events, as [Add a sound](add-a-sound.md) does, and that plays
sounds on a client, as [Play a sound](play-a-sound.md) shows. The code
excerpts come from `src/nAudio/Nobara.Audio.Network.Tests/Samples/BellTowerSounds.cs`,
which the tests of nAudio compile and run with a server and two clients.

Prerequisites:

- a module with a dependency on `nobara.audio`, loaded on both sides;
- a distribution with nNetwork, and nNetwork.Entities for the sounds that
  follow an entity.

A server has no device: it does not play a sound, it sends it to the clients
that should hear it, which play it. A sound that only one client hears, such
as a click of its interface, never goes through the server.

## 1. Resolve the emission service

From the initialization of the module, resolve the emission service with the
registry of sounds, and keep the events the module plays:

```csharp
ISoundRegistry sounds = context.Resolve<ISoundRegistry>();
_server = context.Resolve<IServerSounds>();
_audio = context.Resolve<IAudioSystem>();
_bell = sounds.Get("sound:example.game.siren");
_creak = sounds.Get("sound:example.game.bark");
```

`IServerSounds` exists on both sides. On a client, or on a server without
nNetwork, `IsAvailable` is false and `Emit` does nothing, as `IAudioSystem`
plays nothing on a server: code shared by both sides needs no test of the
side. Call it on the loop thread of the server.

## 2. Play a sound at a position

The bell warns the whole village, and must not be lost to a dropped packet:

```csharp
public void Ring(DimensionId dimension, in WorldPosition tower) =>
    _server.Emit(_bell, dimension, tower, new SoundEmission { Reliable = true });
```

The sound reaches the clients whose area of interest holds the chunk of the
tower. When the event is spatial, only the players within its maximum
distance (`maxDistance` of its `<Spatial>`) receive it. By default, a sound
travels on the channel of unreliable messages, which suits most sounds of the
world: a lost sound is better than a late one. `Reliable` sends it on the
reliable channel, for the few sounds that carry information.

## 3. Play a sound that follows an entity

A sound on a replicated entity, such as a cart or a moving grid, follows it on
each client, at an offset in the frame of the entity:

```csharp
public void Creak(DimensionId dimension, EntityId cart) =>
    _server.Emit(_creak, dimension, cart, new Vector3(0, 0.5f, 0), new SoundEmission { Volume = 0.8f });
```

It reaches the clients that hold the entity: a client that a visibility
filter hides the cart from does not hear it either. The entity must be
replicated by nNetwork.Entities; otherwise the emission reaches no client,
and `Statistics.Unplaced` counts it.

## 4. Leave out the player who caused the sound

A player who pulls the rope hears it at once on their client, without waiting
for the server. The client plays it with a seed, and sends the seed to the
server with its request, in a message of the module:

```csharp
public uint PullRope(in WorldPosition rope)
{
    uint seed = (uint)_seeds.NextInt64(0, 1L << 32);
    _audio.PlayAt(_creak, rope, seed: seed);
    return seed;
}
```

The server sends the sound to the other players, with the same seed, so that
they hear the same variant, and leaves the puller out:

```csharp
public void RopePulled(DimensionId dimension, in WorldPosition rope, PlayerIdentity puller, uint seed) =>
    _server.Emit(_creak, dimension, rope, new SoundEmission { Initiator = puller, Seed = seed });
```

`Initiator` names a player. `InitiatorEntity` names an entity instead, whose
owner is left out: nVoxel.Sound uses it for the steps of a character, which
the client of the player predicts. Without a seed, the server draws one, and
every client still plays the same variant.

## 5. Check what was sent

`IServerSounds.Statistics` counts, on the server, the emissions, the messages
sent, the emissions that no client heard, and the emissions of an entity that
is not replicated; on a client, the sounds received, played, and ignored.

## See also

- [nAudio](../../src/nAudio/README.md#sounds-from-the-server), the emission
  service and its messages.
- [nVoxel.Sound](../../src/nVoxel/README.md#events), which plays the
  sounds of blocks on a connected client and emits those of steps and impacts
  from the server.
