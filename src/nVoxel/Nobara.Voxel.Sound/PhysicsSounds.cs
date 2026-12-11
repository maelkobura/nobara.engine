// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Audio;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Physics;

namespace Nobara.Voxel.Sound;

/// <summary>
/// The only place where nVoxel.Sound uses nPhysics, its optional dependency:
/// at the end of each step, it plays the step sounds of the characters that
/// walk, the fall sounds of those that land, and the impact sounds of the
/// blocks that bodies hit, grids first of all.
/// </summary>
[UsesOptionalDependency(PhysicsModuleId)]
internal sealed class PhysicsSounds : IDisposable
{
    /// <summary>The identifier of nPhysics.</summary>
    public const string PhysicsModuleId = "nobara.physics";

    /// <summary>The distance, in blocks, that a character walks on the ground between two step sounds.</summary>
    public const float StepDistance = 1.5f;

    /// <summary>The slowest landing, in blocks per second downward, that plays a fall sound: a drop of about 0.8 block.</summary>
    public const float FallSpeed = 4f;

    /// <summary>The landing speed, in blocks per second, at which the fall sound plays at full volume: a drop of about 5 blocks.</summary>
    public const float LoudFallSpeed = 10f;

    /// <summary>The volume of the fall sound at <see cref="FallSpeed"/>.</summary>
    public const float QuietFallVolume = 0.5f;

    /// <summary>The slowest approach, in blocks per second, of a body and a block that plays an impact sound.</summary>
    public const float ImpactSpeed = 2f;

    /// <summary>The approach speed, in blocks per second, at which the impact sound plays at full volume.</summary>
    public const float LoudImpactSpeed = 10f;

    /// <summary>The volume of the impact sound at <see cref="ImpactSpeed"/>.</summary>
    public const float QuietImpactVolume = 0.3f;

    private readonly BlockSounds _sounds;
    private readonly BlockSoundPlayer _player;
    private readonly BlockSoundPlayer _impacts;
    private readonly IVoxelWorlds _worlds;
    private readonly Dictionary<CharacterKey, Walk> _walks = [];
    private readonly List<CharacterKey> _stopped = [];
    private PhysicsStepSubscription? _subscription;

    private PhysicsSounds(BlockSounds sounds, BlockSoundPlayer player, BlockSoundPlayer impacts, IVoxelWorlds worlds)
    {
        _sounds = sounds;
        _player = player;
        _impacts = impacts;
        _worlds = worlds;
    }

    /// <summary>Subscribes to the end of the steps of nPhysics. Call it only when nPhysics is active.</summary>
    /// <param name="context">The module.</param>
    /// <param name="sounds">The sounds of the blocks.</param>
    /// <param name="player">The player of the sounds of steps and landings, which knows the anchors of the grids.</param>
    /// <param name="impacts">The player of the impact sounds, with a budget of its own.</param>
    /// <returns>The subscription; dispose it to stop.</returns>
    public static IDisposable Subscribe(ModuleContext context, BlockSounds sounds, BlockSoundPlayer player, BlockSoundPlayer impacts)
    {
        var physicsSounds = new PhysicsSounds(sounds, player, impacts, context.Resolve<IVoxelWorlds>());
        physicsSounds._subscription = context.Resolve<IPhysicsSystem>().SubscribeStepEnd(context, new Observer(physicsSounds));
        return physicsSounds;
    }

    [HotPath]
    private void OnStepEnd(in PhysicsStepEnd step)
    {
        ReadOnlySpan<CharacterLanding> landings = step.CharacterLandings;
        for (int i = 0; i < landings.Length; i++)
        {
            Land(in landings[i]);
        }

        ReadOnlySpan<CharacterStep> steps = step.CharacterSteps;
        for (int i = 0; i < steps.Length; i++)
        {
            Advance(in steps[i], step.Tick);
        }

        ForgetStopped(step.Tick);
        Hit(step.Impacts, step.Tick);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    /// <summary>Gives the volume of a sound that rises from a quiet volume at a speed to the full volume at a louder one.</summary>
    /// <param name="speed">The speed.</param>
    /// <param name="quietSpeed">The speed of the quietest sound.</param>
    /// <param name="loudSpeed">The speed of the full volume.</param>
    /// <param name="quietVolume">The volume at <paramref name="quietSpeed"/>.</param>
    /// <returns>The volume, from <paramref name="quietVolume"/> to 1.</returns>
    [HotPath]
    internal static float VolumeAt(float speed, float quietSpeed, float loudSpeed, float quietVolume)
    {
        float amount = Math.Clamp((speed - quietSpeed) / (loudSpeed - quietSpeed), 0f, 1f);
        return quietVolume + ((1f - quietVolume) * amount);
    }

    // A landing ends the walk before it: the next one starts with half a stride, as from a stop.
    [HotPath]
    private void Land(in CharacterLanding landing)
    {
        _walks.Remove(new CharacterKey(landing.Dimension, landing.Entity));
        if (landing.Speed < FallSpeed)
        {
            return;
        }

        PlayOnGround(landing.Dimension, landing.Entity, landing.Ground, _sounds.Fall, landing.Position, VolumeAt(landing.Speed, FallSpeed, LoudFallSpeed, QuietFallVolume));
    }

    // A walk that starts sounds after half a stride, then at each stride; at most one sound per step.
    [HotPath]
    private void Advance(in CharacterStep step, ulong tick)
    {
        var key = new CharacterKey(step.Dimension, step.Entity);
        ref Walk walk = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_walks, key, out bool existed);
        if (!existed)
        {
            walk.Distance = StepDistance / 2;
        }

        walk.Tick = tick;
        walk.Distance += step.Distance;
        if (walk.Distance < StepDistance)
        {
            return;
        }

        walk.Distance %= StepDistance;
        PlayOnGround(step.Dimension, step.Entity, step.Ground, _sounds.Step, step.Position, 1f);
    }

    // A character that did not walk during the step stopped: its next walk starts again with half a stride.
    [HotPath]
    private void ForgetStopped(ulong tick)
    {
        foreach (KeyValuePair<CharacterKey, Walk> walk in _walks)
        {
            if (walk.Value.Tick != tick)
            {
                _stopped.Add(walk.Key);
            }
        }

        for (int i = 0; i < _stopped.Count; i++)
        {
            _walks.Remove(_stopped[i]);
        }

        _stopped.Clear();
    }

    [HotPath]
    private void PlayOnGround(DimensionId dimension, EntityId character, in CharacterGround ground, SoundEvent?[] sounds, in WorldPosition feet, float volume)
    {
        if (ground.Kind != CharacterGroundKind.Block || ground.State >= (uint)sounds.Length || sounds[ground.State] is not { } sound)
        {
            return;
        }

        if (_worlds.TryGet(dimension, ground.Grid, out Grid? grid) && !grid!.IsDestroyed)
        {
            // On a server, the client of the character predicts its steps: it heard them already.
            _player.PlayOn(grid, sound, in feet, volume, character);
        }
    }

    // The impacts of a step that share a sound and a zone of a grid make one sound, at the loudest of their volumes.
    [HotPath]
    private void Hit(ReadOnlySpan<ContactEvent> impacts, ulong tick)
    {
        _impacts.Begin(tick);
        SoundEvent?[] sounds = _sounds.Impact;
        for (int i = 0; i < impacts.Length; i++)
        {
            ref readonly ContactEvent impact = ref impacts[i];
            if (impact.Grid is not { } grid || impact.Speed < ImpactSpeed || impact.State >= (uint)sounds.Length || sounds[impact.State] is not { } sound)
            {
                continue;
            }

            BlockCoordinate block = impact.Block;
            _impacts.Add(grid.Identifier, sound, block.X, block.Y, block.Z, VolumeAt(impact.Speed, ImpactSpeed, LoudImpactSpeed, QuietImpactVolume));
        }

        _impacts.Flush();
    }

    // A private class may implement an interface of the optional dependency: only this class creates it.
    private sealed class Observer(PhysicsSounds owner) : IPhysicsStepObserver
    {
        [HotPath]
        public void OnStepEnd(in PhysicsStepEnd step) => owner.OnStepEnd(in step);
    }

    [HotPath]
    private readonly record struct CharacterKey(DimensionId Dimension, EntityId Entity);

    [HotPath]
    private struct Walk
    {
        public float Distance;
        public ulong Tick;
    }
}
