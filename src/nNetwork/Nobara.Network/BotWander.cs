// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;

namespace Nobara.Network;

/// <summary>
/// A script of bots that walk at random around points: each bot heads for its
/// point, then turns at random, and heads back whenever it strays beyond a
/// radius. The distribution turns a direction into its input type.
/// </summary>
/// <typeparam name="TInput">The input type of the distribution.</typeparam>
/// <remarks>
/// The script does not decode the snapshots: it follows where its bot should
/// be from the entry the server gave it and the directions it sent, at the
/// speed it is told. A bot that the rules of the server stop or push drifts
/// from that estimate; the walk stays bounded around the estimate, not around
/// the true position. It is deterministic for a seed, and allocates only when
/// a bot of a new index first asks for an input.
/// </remarks>
public sealed class BotWander<TInput> : IBotScript<TInput>
    where TInput : unmanaged, INetSerializable<TInput>
{
    private readonly Func<NetworkBot, Vector3, TInput> _toInput;
    private readonly IReadOnlyList<WorldPosition>? _points;
    private readonly float _speed;
    private readonly float _radius;
    private readonly int _ticksPerTurn;
    private readonly uint _seed;
    private Walk[] _walks = new Walk[16];

    /// <summary>Initializes a new instance of the <see cref="BotWander{TInput}"/> class.</summary>
    /// <param name="toInput">Turns the bot and a horizontal direction of length 1, or zero, into an input.</param>
    /// <param name="speed">How far a bot moves in one tick along its direction, in blocks, as the rules of the distribution move it.</param>
    /// <param name="radius">How far from its point a bot may wander, in blocks.</param>
    /// <param name="points">The points the bots disperse around, bot <c>i</c> at point <c>i</c> modulo their count; without points, each bot wanders around where it entered the world.</param>
    /// <param name="ticksPerTurn">The ticks between two turns of a bot.</param>
    /// <param name="seed">The seed of the turns.</param>
    public BotWander(Func<NetworkBot, Vector3, TInput> toInput, float speed, float radius, IReadOnlyList<WorldPosition>? points = null, int ticksPerTurn = 30, int seed = 1)
    {
        ArgumentNullException.ThrowIfNull(toInput);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(speed);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerTurn);
        if (points is { Count: 0 })
        {
            throw new ArgumentException("Give at least one point, or none.", nameof(points));
        }

        _toInput = toInput;
        _speed = speed;
        _radius = radius;
        _points = points;
        _ticksPerTurn = ticksPerTurn;
        _seed = (uint)seed;
    }

    /// <summary>Gets where the script estimates a bot is, from its entry and its moves.</summary>
    /// <param name="bot">The bot.</param>
    /// <returns>The estimate, or <see langword="null"/> before the first input of the bot.</returns>
    public WorldPosition? Estimate(NetworkBot bot)
    {
        ArgumentNullException.ThrowIfNull(bot);
        return bot.Index < _walks.Length && _walks[bot.Index].Started ? _walks[bot.Index].Position : null;
    }

    /// <inheritdoc/>
    [HotPath]
    public TInput Next(NetworkBot bot, ulong tick)
    {
        if (bot.Index >= _walks.Length)
        {
            Array.Resize(ref _walks, Math.Max(bot.Index + 1, _walks.Length * 2));
        }

        ref Walk walk = ref _walks[bot.Index];
        if (!walk.Started)
        {
            walk.Started = true;
            walk.Position = bot.Entry?.Position ?? default;
            walk.Point = _points is null ? walk.Position : _points[bot.Index % _points.Count];
            walk.Random = (_seed * 2_654_435_761u) ^ ((uint)bot.Index * 40_503u) ^ 0x9E37_79B9u;
            walk.Random = walk.Random == 0 ? 1 : walk.Random;
        }

        Vector3 away = walk.Position.RelativeTo(walk.Point);
        away.Y = 0;
        if (away.LengthSquared() > _radius * _radius)
        {
            // Too far from its point: straight back.
            walk.Direction = Vector3.Normalize(-away);
            walk.Turn = _ticksPerTurn;
        }
        else if (--walk.Turn <= 0)
        {
            float angle = NextUnit(ref walk.Random) * MathF.Tau;
            walk.Direction = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            walk.Turn = _ticksPerTurn;
        }

        walk.Position = walk.Position.Offset(walk.Direction * _speed);
        return _toInput(bot, walk.Direction);
    }

    // A xorshift: the same turns for the same seed, without a shared generator.
    [HotPath]
    private static float NextUnit(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state >> 8) / (float)(1 << 24);
    }

    private struct Walk
    {
        public bool Started;
        public WorldPosition Position;
        public WorldPosition Point;
        public Vector3 Direction;
        public int Turn;
        public uint Random;
    }
}
