// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;

namespace Nobara.Network.Tests;

/// <summary>The script of bots that wander around points.</summary>
public sealed class BotWanderTests
{
    [Fact]
    public void A_wandering_bot_heads_for_its_point_and_stays_within_the_radius()
    {
        var points = new[] { WorldPosition.FromBlocks(40, 0, 0) };
        var script = new BotWander<TestInput>((_, direction) => new TestInput { Buttons = (byte)(direction == Vector3.Zero ? 0 : 1) }, speed: 0.5f, radius: 8, points, ticksPerTurn: 5, seed: 7);
        var bot = new NetworkBot(0, "bot-0001");

        // The bot enters nowhere: it starts at the origin, 40 blocks from its point, and reaches it within 80 ticks.
        float farthest = 0;
        for (ulong tick = 1; tick <= 20_000; tick++)
        {
            script.Next(bot, tick);
            float distance = script.Estimate(bot)!.Value.RelativeTo(points[0]).Length();
            if (tick > 100)
            {
                farthest = Math.Max(farthest, distance);
            }
        }

        // Then it wanders, never farther than the radius and one step.
        Assert.InRange(farthest, 1f, 8.5f);

        // The same seed gives the same walk.
        var again = new BotWander<TestInput>((_, _) => default, speed: 0.5f, radius: 8, points, ticksPerTurn: 5, seed: 7);
        for (ulong tick = 1; tick <= 20_000; tick++)
        {
            again.Next(bot, tick);
        }

        Assert.Equal(script.Estimate(bot), again.Estimate(bot));
    }
}
