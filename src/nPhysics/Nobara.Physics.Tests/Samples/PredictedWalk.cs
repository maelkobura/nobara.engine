// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Physics.Tests.Samples;

// The sample of the guide "Make a player controller predictable": the farmer
// of a fictional farming game, whose client predicts its walk. The tests of
// the prediction run it with a server and a client.

/// <summary>What the farmer wants at a tick: states held, along the axes of the world.</summary>
[NetSerializable]
internal partial struct Walk
{
    // To 1/256: the client predicts with the input as the server reads it.
    [NetQuantize(-1, 1, 1f / 256)]
    public float X;

    [NetQuantize(-1, 1, 1f / 256)]
    public float Z;

    public bool Jump;

    // Held while the farmer looks around as a spectator, without a character.
    public bool Spectate;
}

/// <summary>The input of the tick before, which the system of the rules keeps on the farmer: a component has one type.</summary>
internal struct PreviousWalk
{
    public Walk Input;
}

/// <summary>
/// The movement rules of the farmer: a walk, a jump when the button goes
/// down, and a free flight while the farmer spectates. They read the input,
/// the input before, and the entity, and nothing else: run again on the
/// same state, they do the same.
/// </summary>
internal sealed class WalkRules(IPhysicsSystem physics, IEntityWorlds worlds, ComponentType<MovementIntent> intent) : IInputRules<Walk>
{
    public const float Speed = 4.3f;

    public const float JumpSpeed = 7f;

    public const float FlightSpeed = 10f;

    /// <summary>Gets how many times the rules ran, replays included.</summary>
    public int Applied { get; private set; }

    public void Apply(EntityWorld world, EntityId entity, in Walk input, in Walk previous, in TickTime time)
    {
        Applied++;
        DimensionId dimension = world.Dimension;
        bool character = physics.IsCharacter(dimension, entity);

        // The edges come from the input before, never from a field of the rules: a replay gives it back.
        if (input.Spectate && !previous.Spectate && character)
        {
            physics.RemoveCharacter(dimension, entity);
            character = false;
        }
        else if (!input.Spectate && previous.Spectate && !character)
        {
            physics.AddCharacter(dimension, entity, CharacterBody.Default);
            character = true;
        }

        var move = new Vector3(input.X, 0, input.Z);
        if (character)
        {
            bool pressed = input.Jump && !previous.Jump;
            world.Set(entity, intent, new MovementIntent { Velocity = move * Speed, JumpSpeed = pressed ? JumpSpeed : 0 });
        }
        else if (input.Spectate)
        {
            // Without a character, the rules move the entity themselves, from the duration of the tick they get.
            WorldTransform transform = world.Read(entity, worlds.WorldTransform);
            Vector3 flight = new Vector3(input.X, input.Jump ? 1 : 0, input.Z) * FlightSpeed * (float)time.Delta.TotalSeconds;
            world.Set(entity, worlds.WorldTransform, transform with { Position = transform.Position.Offset(flight) });
        }
    }
}

/// <summary>
/// The system of the game that applies the rules each tick, on both sides,
/// to each entity that has an input: on a server, the farmers of the
/// players; on a client, the farmer the local player owns.
/// </summary>
internal sealed class WalkSystem(IEntityWorlds worlds, ComponentType<Walk> input, ComponentType<PreviousWalk> previous, IInputRules<Walk> rules) : ITickSystem
{
    // Made once: a query description allocates.
    private readonly QueryDescription _walkers = new() { All = [input] };
    private readonly List<EntityId> _farmers = [];

    public void Run(in TickTime time)
    {
        if (!worlds.TryGet(DimensionId.Default, out EntityWorld? world))
        {
            return;
        }

        // The rules make a farmer a character or not, which changes its archetype: the farmers are listed first.
        _farmers.Clear();
        foreach (ChunkView chunk in world.Query(_walkers))
        {
            for (int i = 0; i < chunk.Count; i++)
            {
                _farmers.Add(chunk.Entities[i]);
            }
        }

        foreach (EntityId farmer in _farmers)
        {
            // The input of the tick before is kept in a component of its own, as the rules may not keep it.
            Walk now = world.Read(farmer, input);
            Walk before = world.Has(farmer, previous.Untyped) ? world.Read(farmer, previous).Input : now;
            rules.Apply(world, farmer, now, before, time);
            if (world.Has(farmer, previous.Untyped))
            {
                world.Write(farmer, previous).Input = now;
            }
            else
            {
                world.Add(farmer, previous, new PreviousWalk { Input = now });
            }
        }
    }
}

/// <summary>The parts of the controller of the farmer that its prediction needs.</summary>
internal static class PredictedWalk
{
    /// <summary>Links the inputs to their component and to the rules, on both sides, while the module initializes.</summary>
    /// <returns>The data the rules write, which the systems that apply them declare too.</returns>
    public static JobData[] Link(ModuleContext context, INetworkEntities entities, IEntityWorlds worlds, InputType<Walk> type, ComponentType<Walk> component, IInputRules<Walk> rules)
    {
        // What the rules touch: the intent, the transforms, and the components a character comes and goes with.
        JobData[] writes =
        [
            worlds.Structure,
            worlds.GetComponent(worlds.WorldTransform).Data,
            worlds.GetComponent(worlds.LocalTransform).Data,
            worlds.GetComponent(worlds.ParentLink).Data,
            Data<MovementIntent>(worlds),
            Data<CharacterBody>(worlds),
            Data<CharacterState>(worlds),
            Data<BodyVelocity>(worlds),
            Data<PhysicsBody>(worlds),
        ];

        // A client replays these rules with the inputs it sent; the game still applies them itself each tick.
        entities.LinkInputs(context, type, component, rules, ruleWrites: writes);
        return writes;
    }

    /// <summary>Adds the system that applies the rules, on both sides, after the stage of the inputs.</summary>
    public static TickSystemHandle AddRules(ModuleContext context, WalkSystem system, ReadOnlySpan<JobData> writes) =>
        // In World: on a client, after the stage of the inputs, where the input is the one the server reads.
        context.Resolve<ITickSchedule>().AddSystem(context, "example.game.walk", TickStages.World, system, new TickSystemOptions { Writes = [.. writes] });

    private static JobData Data<T>(IEntityWorlds worlds)
        where T : unmanaged =>
        worlds.TryGetComponent(out ComponentType<T> component) ? worlds.GetComponent(component).Data : throw new InvalidOperationException($"No component of type {typeof(T).Name}.");

    /// <summary>Gets where to draw the farmer on a client: its simulated position, plus what is left of the last correction.</summary>
    public static WorldPosition DrawnAt(EntityWorld world, EntityId farmer, IEntityWorlds worlds, ComponentType<PredictionCorrection> correction)
    {
        WorldPosition position = world.Read(farmer, worlds.WorldTransform).Position;
        return world.Has(farmer, correction.Untyped) ? position.Offset(world.Read(farmer, correction).Offset) : position;
    }
}
