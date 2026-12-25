// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Physics;

/// <summary>
/// The prediction of the movement of the local player, over the replication
/// of entities, an optional dependency. On a server, after each step, the
/// state of the movement of the entity of each player goes to its client
/// alone, with the number of its tick, in a byte message: the state leaves at
/// each tick even when the entity does not move, so that a client that
/// predicted a movement the server did not make is corrected all the same.
/// On a client,
/// the entity the local player owns moves at once, by the same controller as
/// on the server; each state of the server is compared with what the client
/// predicted for its tick, and past a tolerance, the client starts again
/// from it and replays the inputs the server has not confirmed yet. The
/// correction is smoothed in <see cref="PredictionCorrection"/>, never in
/// the simulated state. Only this class names the types of the replication,
/// so that they load only when the dependency is there.
/// </summary>
[UsesOptionalDependency(ModuleId)]
[UsesOptionalDependency(NetworkModuleId)]
internal sealed class CharacterPrediction : IDisposable
{
    /// <summary>The identifier of the module that replicates entities.</summary>
    public const string ModuleId = "nobara.network.entities";

    /// <summary>The identifier of the network module, which numbers the ticks and carries the messages.</summary>
    public const string NetworkModuleId = "nobara.network";

    /// <summary>The name of the message of the state of the server.</summary>
    public const string MessageName = "physics.movement_authority";

    /// <summary>The largest message of the state of the server, in bytes.</summary>
    public const int MaxMessageSize = 160;

    /// <summary>The ticks a client keeps of what it predicted: as many as it keeps of its inputs.</summary>
    public const int HistorySize = 64;

    /// <summary>The qualified name of the stage of a client, before <c>Intents</c>, in which the prediction starts again from a state of the server.</summary>
    public const string Stage = "nobara.physics.prediction";

    /// <summary>The qualified name of the system of a client that compares the states of the server with the prediction and replays.</summary>
    public const string ReconcileSystem = "nobara.physics.prediction.reconcile";

    /// <summary>The qualified name of the system of a client that keeps what it predicted, after the step.</summary>
    public const string RecordSystem = "nobara.physics.prediction.record";

    /// <summary>The qualified name of the system of a client that tells the step how far ahead of the shown replicated grids the predicted character is.</summary>
    public const string LeadSystem = "nobara.physics.prediction.lead";

    /// <summary>The qualified name of the system of a server that sends the state of the entity of each player.</summary>
    public const string AuthoritySystem = "nobara.physics.prediction.authority";

    private const byte CharacterFlag = 1;
    private const byte GroundedFlag = 2;
    private const byte SupportFlag = 4;

    private readonly PhysicsSimulation _simulation;
    private readonly INetwork _network;
    private readonly INetworkEntities _entities;
    private readonly IPlayerEntities? _players;
    private readonly ByteMessageType _message;
    private readonly ComponentType<PredictionCorrection> _correction;
    private readonly List<IDisposable> _handles = [];
    private readonly byte[] _buffer = new byte[MaxMessageSize];
    private readonly ulong[] _ticks = new ulong[HistorySize];
    private readonly CharacterMotion[] _states = new CharacterMotion[HistorySize];
    private EntityWorld? _world;
    private EntityId _entity;
    private ulong _confirmed;
    private bool _placed;   // the entity took a state of the server since the prediction followed it: the history holds predictions
    private long _clockJumps;
    private ulong _receivedTick;
    private NetworkEntityId _receivedEntity;
    private NetworkEntityId _receivedSupport;
    private CharacterMotion _received;
    private PredictionStatistics _statistics;

    private CharacterPrediction(ModuleContext context, PhysicsSimulation simulation, IEntityWorlds worlds, ComponentType<PredictionCorrection> correction)
    {
        _simulation = simulation;
        _network = context.Resolve<INetwork>();
        _entities = context.Resolve<INetworkEntities>();
        _correction = correction;
        _message = _network.DeclareBytes(MessageName, NetworkChannel.UnreliableMessages, MessageDirection.ServerToClient, MaxMessageSize, MessageRate.Unlimited);
        ITickSchedule schedule = context.Resolve<ITickSchedule>();
        simulation.DescribeMotionAccess(out JobData[] reads, out JobData[] writes);
        JobData replicated = worlds.GetComponent(_entities.Replicated).Data;
        if (context.Side == Side.Server)
        {
            _players = context.Resolve<IPlayerEntities>();
            _handles.Add(schedule.AddSystem(context, AuthoritySystem, TickStages.Physics, new TickCall(SendAuthorities), new TickSystemOptions
            {
                After = [PhysicsSimulation.StepSystem],
                Reads = [.. reads, .. writes, replicated],
                Side = Side.Server,
            }));
        }
        else
        {
            _handles.Add(_network.Subscribe(context, _message, OnAuthority));
            _handles.Add(_network.SubscribeConnections(context, OnConnectionChanged));
            schedule.AddStage(context, Stage, before: TickStages.Intents);
            _handles.Add(schedule.AddSystem(context, ReconcileSystem, Stage, new TickCall(Reconcile), new TickSystemOptions
            {
                // The replay moves the character; the rules of the game it runs declare their own accesses with the link of the inputs.
                Reads = [.. reads, replicated],
                Writes = writes,
                Side = Side.Client,
            }));
            _handles.Add(schedule.AddSystem(context, LeadSystem, TickStages.Physics, new TickCall(Lead), new TickSystemOptions
            {
                Before = [PhysicsSimulation.StepSystem],
                Reads = [.. reads, replicated],
                Side = Side.Client,
            }));
            _handles.Add(schedule.AddSystem(context, RecordSystem, TickStages.Physics, new TickCall(Record), new TickSystemOptions
            {
                After = [PhysicsSimulation.StepSystem],
                Reads = [.. reads, replicated],
                Writes = writes,
                Side = Side.Client,
            }));
        }
    }

    /// <summary>Sends any bytes as a state of authority to each connection, on a server; internal for the tests of malformed messages.</summary>
    internal void SendRaw(ReadOnlySpan<byte> payload)
    {
        foreach (NetworkConnection connection in _network.Connections)
        {
            _network.Send(connection, _message, payload);
        }
    }

    /// <summary>Gets what the prediction measured, on a client.</summary>
    public PredictionStatistics Statistics => _statistics;

    /// <summary>Starts the prediction, at the initialization of nPhysics, once the replication of entities initialized.</summary>
    /// <param name="context">The context of nPhysics.</param>
    /// <param name="simulation">The simulation.</param>
    /// <param name="worlds">The entity worlds.</param>
    /// <param name="correction">The component of the smoothed correction.</param>
    /// <returns>The prediction.</returns>
    public static CharacterPrediction Start(ModuleContext context, PhysicsSimulation simulation, IEntityWorlds worlds, ComponentType<PredictionCorrection> correction) =>
        new(context, simulation, worlds, correction);

    public void Dispose()
    {
        foreach (IDisposable handle in _handles)
        {
            handle.Dispose();
        }

        _handles.Clear();
        Release();
    }

    /// <summary>On a server, sends each player the state of its entity, as the step left it.</summary>
    [HotPath]
    private void SendAuthorities(in TickTime time)
    {
        if (!_entities.HasInputRules)
        {
            return;   // no client predicts a game that gives no rules to replay
        }

        ulong tick = _network.Inputs.IsAvailable ? _network.Inputs.Tick : time.Tick;
        IReadOnlyList<NetworkConnection> connections = _network.Connections;
        for (int i = 0; i < connections.Count; i++)
        {
            NetworkConnection connection = connections[i];
            if (connection.State != ConnectionState.Connected
                || connection.Player is not { } player
                || !_players!.TryGetEntity(player, out DimensionId dimension, out EntityId entity)
                || !_entities.TryGetNetworkId(dimension, entity, out NetworkEntityId id)
                || !_simulation.TryGetEntityWorld(dimension, out EntityWorld? world)
                || !_simulation.TryCaptureMotion(world, entity, out CharacterMotion motion))
            {
                continue;
            }

            // A support grid the client does not hold: it places the player by its position in the world.
            NetworkEntityId support = default;
            if (!motion.Support.IsNull && !_entities.TryGetNetworkId(dimension, motion.Support, out support))
            {
                support = default;
            }

            int length = Write(tick, id, motion, support);
            if (length > 0)
            {
                _network.Send(connection, _message, _buffer.AsSpan(0, length));
            }
        }
    }

    /// <summary>Writes a state: tick, entity, flags, the state of the controller of a character, its position.</summary>
    /// <returns>The length, or 0 when it does not fit.</returns>
    [HotPath]
    private int Write(ulong tick, NetworkEntityId entity, in CharacterMotion motion, NetworkEntityId support)
    {
        var writer = new BitWriter(_buffer);
        writer.WriteVarUInt64(tick);
        writer.WriteVarUInt32((uint)entity.Index);
        writer.WriteBits(entity.Generation, 16);
        byte flags = (byte)((motion.IsCharacter ? CharacterFlag : 0) | (motion.IsGrounded ? GroundedFlag : 0) | (support.IsValid ? SupportFlag : 0));
        writer.WriteByte(flags);
        writer.WriteWorldPosition(motion.Position);
        if (motion.IsCharacter)
        {
            writer.WriteByte((byte)Math.Clamp(motion.AirSteps, 0, 255));
            if (support.IsValid)
            {
                writer.WriteVarUInt32((uint)support.Index);
                writer.WriteBits(support.Generation, 16);
                writer.WriteVector3(motion.Local);
            }

            writer.WriteVector3(motion.Velocity);
            writer.WriteUInt32(motion.Memory);
            writer.WriteVector3(motion.Body.Size);
            writer.WriteSingle(motion.Body.StepHeight);
            writer.WriteSingle(motion.Body.GravityScale);
            writer.WriteSingle(motion.Body.AirAcceleration);
            writer.WriteSingle(motion.Body.Mass);
            writer.WriteUInt32(motion.Body.Filter.Layers);
            writer.WriteUInt32(motion.Body.Filter.Mask);
            writer.WriteSingle(motion.Body.Volume);
            writer.WriteSingle(motion.Body.DragScale);
            writer.WriteSingle(motion.Body.Grip);
            writer.WriteSingle(motion.Body.HeadHeight);
        }

        return writer.HasError ? 0 : writer.BytesWritten;
    }

    /// <summary>On a client, keeps the newest state the server sent; a message that does not read whole is dropped and counted.</summary>
    [HotPath]
    private void OnAuthority(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        ulong tick = reader.ReadVarUInt64();
        var entity = new NetworkEntityId((int)Math.Min(reader.ReadVarUInt32(), int.MaxValue), (ushort)reader.ReadBits(16));
        byte flags = reader.ReadByte();
        CharacterMotion motion = default;
        NetworkEntityId support = default;
        motion.Position = reader.ReadWorldPosition();
        motion.IsCharacter = (flags & CharacterFlag) != 0;
        motion.IsGrounded = (flags & GroundedFlag) != 0;
        if (motion.IsCharacter)
        {
            motion.AirSteps = reader.ReadByte();
            if ((flags & SupportFlag) != 0)
            {
                support = new NetworkEntityId((int)Math.Min(reader.ReadVarUInt32(), int.MaxValue), (ushort)reader.ReadBits(16));
                motion.Local = reader.ReadVector3();
            }

            motion.Velocity = reader.ReadVector3();
            motion.Memory = reader.ReadUInt32();
            motion.Body.Size = reader.ReadVector3();
            motion.Body.StepHeight = reader.ReadSingle();
            motion.Body.GravityScale = reader.ReadSingle();
            motion.Body.AirAcceleration = reader.ReadSingle();
            motion.Body.Mass = reader.ReadSingle();
            motion.Body.Filter = new CollisionFilter(reader.ReadUInt32(), reader.ReadUInt32());
            motion.Body.Volume = reader.ReadSingle();
            motion.Body.DragScale = reader.ReadSingle();
            motion.Body.Grip = reader.ReadSingle();
            motion.Body.HeadHeight = reader.ReadSingle();
        }

        if (reader.HasError || reader.RemainingBits >= 8 || (flags & ~(CharacterFlag | GroundedFlag | SupportFlag)) != 0
            || !entity.IsValid || tick == 0 || !IsFinite(motion))
        {
            _statistics = _statistics with { Rejected = _statistics.Rejected + 1 };
            return;
        }

        if (tick <= _receivedTick)
        {
            return;   // an older state, late
        }

        _receivedTick = tick;
        _receivedEntity = entity;
        _receivedSupport = support;
        _received = motion;
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.State != ConnectionState.Connected)
        {
            _receivedTick = 0;
            Release();
        }
    }

    [HotPath]
    private static bool IsFinite(in CharacterMotion motion) =>
        float.IsFinite(motion.Local.X) && float.IsFinite(motion.Local.Y) && float.IsFinite(motion.Local.Z)
        && float.IsFinite(motion.Velocity.X) && float.IsFinite(motion.Velocity.Y) && float.IsFinite(motion.Velocity.Z)
        && float.IsFinite(motion.Position.Local.X) && float.IsFinite(motion.Position.Local.Y) && float.IsFinite(motion.Position.Local.Z);

    /// <summary>On a client, before the tick: compares the newest state of the server with what was predicted for its tick, and past the tolerance, starts again from it and replays.</summary>
    [HotPath]
    private void Reconcile(in TickTime time)
    {
        if (!Follow())
        {
            return;
        }

        EntityWorld world = _world!;
        ulong confirmed = _receivedTick;
        ulong now = _network.Inputs.Tick;
        if (confirmed <= _confirmed || confirmed >= now)
        {
            return;
        }

        _confirmed = confirmed;
        _statistics = _statistics with { Confirmations = _statistics.Confirmations + 1 };
        CharacterMotion server = _received;
        if (_receivedSupport.IsValid && _entities.TryGetEntity(_receivedSupport, out EntityId support))
        {
            server.Support = support;
        }

        CharacterMotion predicted = default;
        bool known = _placed && TryGetPredicted(confirmed, out predicted);
        if (known && !Diverges(predicted, server))
        {
            return;
        }

        _simulation.TryCaptureMotion(world, _entity, out CharacterMotion before);
        DimensionId dimension = world.Dimension;
        float delta = (float)time.Delta.TotalSeconds;
        if (!_simulation.RestoreMotion(dimension, world, _entity, server, LeadOf(confirmed, delta)))
        {
            return;
        }

        _placed = true;

        Keep(confirmed, world);
        ulong replayed = 0;
        for (ulong tick = confirmed + 1; tick < now; tick++)
        {
            var replay = new TickTime(time.Tick - (now - tick), time.Delta);
            _entities.ReplayInput(world, _entity, tick, replay);
            if (!world.IsAlive(_entity))
            {
                return;
            }

            _simulation.StepCharacter(world, _entity, delta, LeadOf(tick, delta));
            Keep(tick, world);
            replayed++;
        }

        if (!known)
        {
            // Nothing predicted to compare: the start of the prediction, or a jump of the clock. Placed at once.
            SetCorrection(world, Vector3.Zero);
            _statistics = _statistics with
            {
                Resynchronizations = _statistics.Resynchronizations + 1,
                ReplayedTicks = _statistics.ReplayedTicks + (long)replayed,
            };
            return;
        }

        _simulation.TryCaptureMotion(world, _entity, out CharacterMotion after);
        Vector3 jump = before.Position.RelativeTo(after.Position);
        float amplitude = jump.Length();
        Vector3 offset = world.Has(_entity, _correction.Untyped) ? world.Read(_entity, _correction).Offset + jump : jump;
        if (!(offset.Length() <= MovementPrediction.SnapDistance))
        {
            offset = Vector3.Zero;   // a teleport, or a prediction far off: shown at once
        }

        SetCorrection(world, offset);
        _statistics = _statistics with
        {
            Corrections = _statistics.Corrections + 1,
            ReplayedTicks = _statistics.ReplayedTicks + (long)replayed,
            LastCorrection = amplitude,
            LargestCorrection = MathF.Max(_statistics.LargestCorrection, amplitude),
        };
    }

    /// <summary>On a client, before the step: the predicted character meets the replicated grids where they are at the tick predicted, not where they are shown.</summary>
    [HotPath]
    private void Lead(in TickTime time)
    {
        if (_world is { IsDestroyed: false } world && world.IsAlive(_entity) && _placed && _network.Inputs.IsSynchronized)
        {
            _simulation.LeadCharacter(world, _entity, LeadOf(_network.Inputs.Tick, (float)time.Delta.TotalSeconds));
        }
        else
        {
            _simulation.LeadCharacter(null, default, 0);
        }
    }

    /// <summary>
    /// Gets how far ahead of the shown replicated grids a predicted tick is, in
    /// seconds: the shown grids stand at the tick of the server the
    /// interpolation placed them at, the predicted step ends at the tick.
    /// </summary>
    [HotPath]
    private float LeadOf(ulong tick, float delta)
    {
        double shown = _entities.InterpolationTick;
        return shown > 0 ? (float)((tick - shown) * delta) : 0f;
    }

    /// <summary>On a client, after the step: keeps what was predicted for the tick, and lets the correction fade.</summary>
    [HotPath]
    private void Record(in TickTime time)
    {
        if (_world is not { IsDestroyed: false } world || !world.IsAlive(_entity) || !_network.Inputs.IsSynchronized || !_placed)
        {
            return;
        }

        Keep(_network.Inputs.Tick, world);
        if (world.Has(_entity, _correction.Untyped))
        {
            Vector3 offset = world.Read(_entity, _correction).Offset;
            if (offset != Vector3.Zero)
            {
                float fade = MathF.Pow(0.5f, (float)time.Delta.TotalSeconds / MovementPrediction.CorrectionHalfLife);
                offset *= fade;
                world.Write(_entity, _correction).Offset = offset.LengthSquared() < MovementPrediction.CorrectionRest * MovementPrediction.CorrectionRest ? Vector3.Zero : offset;
            }
        }
    }

    /// <summary>Finds the entity to predict: the entity of the local player, named by the states of the server; starts or stops predicting it.</summary>
    [HotPath]
    private bool Follow()
    {
        // Without rules linked to the inputs, the client cannot move the entity as the server does: the snapshots place it.
        if (!_entities.HasInputRules
            || !_network.Inputs.IsSynchronized
            || _receivedTick == 0
            || !_entities.TryGetEntity(_receivedEntity, out EntityId entity)
            || !_entities.TryGetOwned(_entities.Replicated.Untyped, out EntityWorld? world, out _)
            || !world.IsAlive(entity)
            || !world.Read(entity, _entities.Replicated).OwnedLocally)
        {
            Release();
            return false;
        }

        long jumps = _network.Inputs.Clock.Jumps;
        if (world != _world || entity != _entity || jumps != _clockJumps)
        {
            // Another entity, or tick numbers that jumped: what was predicted no longer matches.
            Release();
            _world = world;
            _entity = entity;
            _clockJumps = jumps;
        }

        _entities.SetPredicted(world, entity, predicted: true);
        return true;
    }

    /// <summary>Stops predicting the entity followed so far: the snapshots place it again.</summary>
    [HotPath]
    private void Release()
    {
        if (_world is { IsDestroyed: false } world && world.IsAlive(_entity))
        {
            _entities.SetPredicted(world, _entity, predicted: false);
        }

        _world = null;
        _entity = default;
        _simulation.LeadCharacter(null, default, 0);
        _confirmed = 0;
        _placed = false;
        Array.Clear(_ticks);
    }

    [HotPath]
    private void Keep(ulong tick, EntityWorld world)
    {
        int slot = (int)(tick % HistorySize);
        if (_simulation.TryCaptureMotion(world, _entity, out CharacterMotion motion))
        {
            _ticks[slot] = tick;
            _states[slot] = motion;
        }
    }

    [HotPath]
    private bool TryGetPredicted(ulong tick, out CharacterMotion motion)
    {
        int slot = (int)(tick % HistorySize);
        if (_ticks[slot] == tick && tick != 0)
        {
            motion = _states[slot];
            return true;
        }

        motion = default;
        return false;
    }

    [HotPath]
    private void SetCorrection(EntityWorld world, Vector3 offset)
    {
        if (world.Has(_entity, _correction.Untyped))
        {
            world.Write(_entity, _correction).Offset = offset;
        }
        else if (offset != Vector3.Zero)
        {
            world.Add(_entity, _correction, new PredictionCorrection { Offset = offset });
        }
    }

    /// <summary>Tells whether what the client predicted for a tick is too far from what the server computed.</summary>
    [HotPath]
    private static bool Diverges(in CharacterMotion predicted, in CharacterMotion server)
    {
        if (predicted.IsCharacter != server.IsCharacter)
        {
            return true;
        }

        if (!server.IsCharacter)
        {
            return predicted.Position.RelativeTo(server.Position).Length() > MovementPrediction.PositionTolerance;
        }

        if (predicted.Support != server.Support || predicted.IsGrounded != server.IsGrounded || predicted.Memory != server.Memory)
        {
            return true;
        }

        float distance = server.Support.IsNull
            ? predicted.Position.RelativeTo(server.Position).Length()
            : (predicted.Local - server.Local).Length();
        return distance > MovementPrediction.PositionTolerance
            || (predicted.Velocity - server.Velocity).Length() > MovementPrediction.VelocityTolerance;
    }

    /// <summary>A tick system that calls a method.</summary>
    private sealed class TickCall(RunTick run) : ITickSystem
    {
        public void Run(in TickTime time) => run(time);
    }

    private delegate void RunTick(in TickTime time);
}
