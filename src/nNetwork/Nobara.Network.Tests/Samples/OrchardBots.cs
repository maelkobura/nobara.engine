// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Nobara.Core.Mathematics;

namespace Nobara.Network.Tests.Samples;

/// <summary>The input of a player of a fictional orchard game: where it walks, and whether it picks.</summary>
[NetSerializable]
public partial struct OrchardInput
{
    [NetQuantize(-1, 1, 1f / 128)]
    public float WalkX;

    [NetQuantize(-1, 1, 1f / 128)]
    public float WalkZ;

    public bool Pick;
}

/// <summary>A script of the guide "Write a bot script": a picker walks along its row, back and forth, and picks at each end.</summary>
/// <param name="rowLength">How many ticks it walks before it turns.</param>
public sealed class PickerScript(int rowLength) : IBotScript<OrchardInput>
{
    /// <inheritdoc/>
    public OrchardInput Next(NetworkBot bot, ulong tick)
    {
        // Odd bots start the other way, so that the rows do not all move together.
        long leg = ((long)tick / rowLength) + bot.Index;
        bool turning = (long)tick % rowLength == 0;
        return new OrchardInput { WalkX = leg % 2 == 0 ? 1 : -1, Pick = turning };
    }
}

/// <summary>How the sample starts its bots and reads their measurements.</summary>
public static class OrchardBots
{
    /// <summary>Starts pickers on the rows, and wanderers around the barns.</summary>
    /// <param name="network">The network of a client context of the orchard game.</param>
    /// <param name="type">The input type the game declared.</param>
    /// <param name="address">The address of the server.</param>
    public static void Start(INetwork network, InputType<OrchardInput> type, string address)
    {
        network.Bots.Start(type, new PickerScript(rowLength: 90), new BotOptions { Address = address, Count = 150 });

        WorldPosition[] barns = [WorldPosition.FromBlocks(0, 64, 0), WorldPosition.FromBlocks(2_000, 64, -500)];
        var wander = new BotWander<OrchardInput>(ToInput, speed: 0.15f, radius: 24, barns);
        network.Bots.Start(type, wander, new BotOptions { Address = address, Count = 50, NamePrefix = "visitor-" });
    }

    /// <summary>Writes the measurements of the bots as JSON.</summary>
    /// <param name="network">The network that hosts the bots.</param>
    /// <param name="stream">Receives the JSON.</param>
    public static void Report(INetwork network, Stream stream)
    {
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        network.Bots.Measure().WriteJson(writer);
    }

    private static OrchardInput ToInput(NetworkBot bot, Vector3 direction) => new() { WalkX = direction.X, WalkZ = direction.Z };
}
