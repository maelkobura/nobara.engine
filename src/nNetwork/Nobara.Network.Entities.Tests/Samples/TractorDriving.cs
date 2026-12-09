// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities.Tests.Samples;

// What the driver wants at a tick: states held, never "pressed" events, so
// that the server can repeat it when one is lost and it keeps its meaning.
[NetSerializable]
internal partial struct DriveInput
{
    // From full reverse to full throttle, to 1/100.
    [NetQuantize(-1f, 1f, 0.01f)]
    public float Throttle;

    // The horn, held.
    public bool Horn;
}

/// <summary>The inputs of the driver of a tractor, in a fictional farming game.</summary>
internal sealed class TractorDriving
{
    // Blocks per second at full throttle.
    private const float TopSpeed = 8;

    private IEntityWorlds _worlds = null!;
    private INetworkEntities _entities = null!;

    public ComponentType<DriveInput> Drive { get; private set; }

    /// <summary>Gets or sets how far the player presses the pedal, on the client: what the input actions would give.</summary>
    public float Pedal { get; set; }

    // Called on both sides, while the module initializes.
    public void Initialize(ModuleContext context)
    {
        _worlds = context.Resolve<IEntityWorlds>();
        _entities = context.Resolve<INetworkEntities>();
        INetwork network = context.Resolve<INetwork>();

        // The component the controller writes and the rules read.
        Drive = _worlds.RegisterComponent<DriveInput>(context, "example.game.drive");

        // The same name on both sides; a context has one type of inputs.
        InputType<DriveInput> inputs = network.Inputs.Declare<DriveInput>("example.game.drive");

        // The client sends the component of the tractor it owns; the server writes it into the tractor of each driver.
        _entities.LinkInputs(context, inputs, Drive);

        ITickSchedule schedule = context.Resolve<ITickSchedule>();
        schedule.AddSystem(context, "example.game.drive.controller", TickStages.Intents, new Controller(this), new TickSystemOptions
        {
            Side = Side.Client,
            Reads = [_worlds.GetComponent(_entities.Replicated).Data],
            Writes = [_worlds.Structure, _worlds.GetComponent(Drive).Data],
        });
        schedule.AddSystem(context, "example.game.drive.rules", TickStages.Entities, new Rules(this), new TickSystemOptions
        {
            Side = Side.Server,
            Reads = [_worlds.Structure, _worlds.GetComponent(Drive).Data],
            Writes = [_worlds.GetComponent(_worlds.WorldTransform).Data],
        });
    }

    // On the client: each tick, writes what the player wants into the tractor it drives.
    private sealed class Controller(TractorDriving sample) : ITickSystem
    {
        // Made once: a query description allocates.
        private readonly QueryDescription _owned = new() { All = [sample._entities.Replicated] };

        public void Run(in TickTime time)
        {
            if (!sample._worlds.TryGet(DimensionId.Default, out EntityWorld? world))
            {
                return;
            }

            // The tractor the server gave to this player is the replicated entity it owns.
            EntityId driven = default;
            ComponentType<ReplicatedEntity> replicated = sample._entities.Replicated;
            foreach (ChunkView chunk in world.Query(_owned))
            {
                ReadOnlySpan<ReplicatedEntity> copies = chunk.Read(replicated);
                for (int i = 0; i < chunk.Count && driven == default; i++)
                {
                    driven = copies[i].OwnedLocally ? chunk.Entities[i] : default;
                }
            }

            if (driven == default)
            {
                return;
            }

            var input = new DriveInput { Throttle = Math.Clamp(sample.Pedal, -1f, 1f) };
            if (world.Has(driven, sample.Drive.Untyped))
            {
                world.Write(driven, sample.Drive) = input;
            }
            else
            {
                world.Add(driven, sample.Drive, input);
            }
        }
    }

    // On the server: moves each tractor by the input of its driver.
    private sealed class Rules(TractorDriving sample) : ITickSystem
    {
        public void Run(in TickTime time)
        {
            if (!sample._worlds.TryGet(DimensionId.Default, out EntityWorld? world))
            {
                return;
            }

            float seconds = (float)time.Delta.TotalSeconds;
            ComponentType<WorldTransform> transform = sample._worlds.WorldTransform;
            foreach (ChunkView chunk in world.Query(new QueryDescription { All = [sample.Drive, transform] }))
            {
                ReadOnlySpan<DriveInput> drives = chunk.Read(sample.Drive);
                Span<WorldTransform> transforms = chunk.Write(transform);
                for (int i = 0; i < chunk.Count; i++)
                {
                    var step = new Vector3(drives[i].Throttle * TopSpeed * seconds, 0, 0);
                    transforms[i] = transforms[i] with { Position = transforms[i].Position.Offset(step) };
                }
            }
        }
    }
}
