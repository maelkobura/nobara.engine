// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;

namespace Nobara.Audio;

/// <summary>
/// The service by which a server plays a sound to the clients near it: the
/// emission service. Resolve it with
/// <c>context.Resolve&lt;IServerSounds&gt;()</c> and call it on the loop
/// thread of the context.
/// </summary>
/// <remarks>
/// <para>
/// A server has no device: it sends each client that should hear the sound a
/// message with the index of the event, its position or the entity it
/// follows, its volume and pitch, and the seed of its draws. The client plays
/// it through <see cref="IAudioSystem"/>, with the same variant as every
/// other client, since the seed draws it.
/// </para>
/// <para>
/// The clients that hear a sound at a position are those whose area of
/// interest holds the chunk of the position; for a sound that follows an
/// entity, those that hold the entity, so that a visibility filter that hides
/// the entity hides its sounds too. A spatial event reaches only the players
/// within its maximum distance (<see cref="SoundSpatial.MaxDistance"/>). The
/// initiator, who played the sound already as a prediction, is left out.
/// </para>
/// <para>
/// The service needs nNetwork on a server; elsewhere
/// <see cref="IsAvailable"/> is <see langword="false"/> and an emission does
/// nothing, so that code shared by both sides needs no test. A sound that
/// only one client hears, such as that of its interface, never goes through
/// the server.
/// </para>
/// </remarks>
public interface IServerSounds
{
    /// <summary>Gets whether emissions reach clients: the context is a server with nNetwork.</summary>
    bool IsAvailable { get; }

    /// <summary>Gets the counts of the emissions, on a server, and of the sounds received, on a client.</summary>
    ServerSoundStatistics Statistics { get; }

    /// <summary>Plays a sound at a position for the clients near it.</summary>
    /// <param name="sound">The event.</param>
    /// <param name="dimension">The dimension of the position.</param>
    /// <param name="position">The position.</param>
    /// <param name="emission">The volume, the pitch, the seed, the initiator, and the channel; the default plays the event as it is, to every client near it, on the unreliable channel.</param>
    void Emit(SoundEvent sound, DimensionId dimension, in WorldPosition position, in SoundEmission emission = default);

    /// <summary>Plays a sound that follows a replicated entity, such as a moving grid, for the clients that hold it.</summary>
    /// <param name="sound">The event.</param>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity, replicated by nNetwork.Entities; a sound of an entity that is not replicated reaches no client and is counted in <see cref="ServerSoundStatistics.Unplaced"/>.</param>
    /// <param name="offset">The position in the frame of the entity, in blocks.</param>
    /// <param name="emission">The volume, the pitch, the seed, the initiator, and the channel.</param>
    void Emit(SoundEvent sound, DimensionId dimension, EntityId entity, Vector3 offset, in SoundEmission emission = default);
}

/// <summary>
/// How a server plays a sound to its clients. The default value plays the
/// event as it is (volume and pitch of 1, a seed drawn by the server), to
/// every client near it, on the unreliable channel.
/// </summary>
[HotPath]
public struct SoundEmission
{
    // Stored as their difference from 1, so that the default value plays the event as it is.
    private float _volume;
    private float _pitch;

    /// <summary>Gets or sets a factor of the volume of the event, from 0 to <see cref="MaxFactor"/>; 1 by default.</summary>
    public float Volume
    {
        readonly get => _volume + 1;
        set => _volume = value - 1;
    }

    /// <summary>Gets or sets a factor of the pitch of the event, above 0 and up to <see cref="MaxFactor"/>; 1 by default.</summary>
    public float Pitch
    {
        readonly get => _pitch + 1;
        set => _pitch = value - 1;
    }

    /// <summary>
    /// Gets or sets the seed of the draws of variant, volume, and pitch, or
    /// <see langword="null"/> for one the server draws. Every client plays the
    /// same variant; an initiator that played the sound already passes the
    /// seed it used, so that it heard the same.
    /// </summary>
    public uint? Seed { readonly get; set; }

    /// <summary>Gets or sets the player who caused the sound and played it already as a prediction, who does not receive it; <see langword="null"/> for none.</summary>
    public PlayerIdentity? Initiator { readonly get; set; }

    /// <summary>
    /// Gets or sets an entity, in the dimension of the emission, whose owner
    /// caused the sound and played it already, such as the character whose
    /// steps a client predicts; <see langword="null"/> for none. The owner is
    /// the connection nNetwork.Entities gives the entity.
    /// </summary>
    public EntityId? InitiatorEntity { readonly get; set; }

    /// <summary>Gets or sets whether the sound must not be lost, such as an alarm: it goes on the reliable channel of messages, at the cost of its latency when a packet is lost.</summary>
    public bool Reliable { readonly get; set; }

    /// <summary>The largest factor of volume or pitch that travels.</summary>
    public const float MaxFactor = 8;
}

/// <summary>The counts of the emission service, since the context started.</summary>
/// <param name="Emitted">On a server, the emissions asked for.</param>
/// <param name="Sent">On a server, the messages sent: one for each client that hears an emission.</param>
/// <param name="Unheard">On a server, the emissions that no client was near enough to hear.</param>
/// <param name="Unplaced">On a server, the emissions of an entity that is not replicated, or without its transform: they reach no client.</param>
/// <param name="Received">On a client, the sounds that arrived from the server.</param>
/// <param name="Played">On a client, the sounds it played; a sound the device could not play still counts.</param>
/// <param name="Ignored">On a client, the sounds it could not play: an unknown event, an entity it does not hold, or a malformed message.</param>
[HotPath]
public readonly record struct ServerSoundStatistics(long Emitted, long Sent, long Unheard, long Unplaced, long Received, long Played, long Ignored);

/// <summary>What the module gives the emission service once its optional dependencies are known.</summary>
internal interface ISoundLink : IDisposable
{
    ServerSoundStatistics Statistics { [HotPath] get; }

    [HotPath]
    void Emit(SoundEvent sound, DimensionId dimension, in WorldPosition position, in SoundEmission emission);

    [HotPath]
    void Emit(SoundEvent sound, DimensionId dimension, EntityId entity, Vector3 offset, in SoundEmission emission);
}

/// <summary>The emission service: inactive until nNetwork, on a server, gives it a link.</summary>
internal sealed class ServerSounds : IServerSounds
{
    private readonly ISoundRegistry _registry;

    public ServerSounds(ISoundRegistry registry) => _registry = registry;

    public bool IsAvailable { get; private set; }

    public ServerSoundStatistics Statistics => Link?.Statistics ?? default;

    /// <summary>Gets the link to nNetwork, on both sides when it is active: a client counts what it receives.</summary>
    public ISoundLink? Link { get; private set; }

    public void Connect(ISoundLink link, bool emits)
    {
        Link = link;
        IsAvailable = emits;
    }

    public void Disconnect()
    {
        Link = null;
        IsAvailable = false;
    }

    public void Emit(SoundEvent sound, DimensionId dimension, in WorldPosition position, in SoundEmission emission = default)
    {
        Check(sound, emission);
        if (IsAvailable)
        {
            Link!.Emit(sound, dimension, position, emission);
        }
    }

    public void Emit(SoundEvent sound, DimensionId dimension, EntityId entity, Vector3 offset, in SoundEmission emission = default)
    {
        Check(sound, emission);
        if (IsAvailable)
        {
            Link!.Emit(sound, dimension, entity, offset, emission);
        }
    }

    private void Check(SoundEvent sound, in SoundEmission emission)
    {
        ArgumentNullException.ThrowIfNull(sound);
        if ((uint)sound.Index >= (uint)_registry.Sounds.Count || !ReferenceEquals(_registry.Sounds[sound.Index], sound))
        {
            throw new ArgumentException($"The sound {sound.ObjectId} is not an event of this context.", nameof(sound));
        }

        if (!(emission.Volume >= 0 && emission.Volume <= SoundEmission.MaxFactor))
        {
            throw new ArgumentOutOfRangeException(nameof(emission), emission.Volume, $"The volume is a factor from 0 to {SoundEmission.MaxFactor}.");
        }

        if (!(emission.Pitch > 0 && emission.Pitch <= SoundEmission.MaxFactor))
        {
            throw new ArgumentOutOfRangeException(nameof(emission), emission.Pitch, $"The pitch is a factor above 0 and up to {SoundEmission.MaxFactor}.");
        }
    }
}
