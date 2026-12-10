# Write a bot script

This guide loads a server with bots for a fictional orchard game:

- 150 pickers walk along their rows and pick at each end;
- 50 visitors wander around two barns.

Each bot is a full connection that the server treats as a player, without a
world of its own. The code excerpts come from
`src/nNetwork/Nobara.Network.Tests/Samples/OrchardBots.cs`, which the tests of
nNetwork compile and run.

Prerequisites:

- a distribution whose modules declare an input type, with
  `INetwork.Inputs.Declare`, and apply it on the server;
- a client context of that distribution, with nGame, to host the bots: it
  gives them its modules, its resources, its session tables, and its input
  type, and does not connect itself;
- a server that listens over UDP, in offline mode, with
  `network.maxConnections` above the number of bots.

## 1. Know the input type

The bots send the input type of the distribution, declared by its modules as
for a player. The orchard game sends where a player walks and whether it
picks:

```csharp
[NetSerializable]
public partial struct OrchardInput
{
    [NetQuantize(-1, 1, 1f / 128)]
    public float WalkX;

    [NetQuantize(-1, 1, 1f / 128)]
    public float WalkZ;

    public bool Pick;
}
```

## 2. Write the script

A script gives the input of a bot at each tick of the server. It runs on the
loop thread, once per tick and per bot: keep its state in arrays indexed by
`NetworkBot.Index`, or derive it from the tick, and do not allocate.

```csharp
public sealed class PickerScript(int rowLength) : IBotScript<OrchardInput>
{
    public OrchardInput Next(NetworkBot bot, ulong tick)
    {
        // Odd bots start the other way, so that the rows do not all move together.
        long leg = ((long)tick / rowLength) + bot.Index;
        bool turning = (long)tick % rowLength == 0;
        return new OrchardInput { WalkX = leg % 2 == 0 ? 1 : -1, Pick = turning };
    }
}
```

A bot does not decode what the server sends. `NetworkBot.Entry` gives where
the server placed it, and the script follows the rest from the inputs it
gave.

## 3. Start the bots

From a client context of the distribution, start the bots against the
address of the server. They connect a few per frame (`StartsPerFrame`), and
each enters the world under its name, `bot-0001`, `bot-0002`, and so on.
The same name gives the same identity from one run to the next.

```csharp
network.Bots.Start(type, new PickerScript(rowLength: 90), new BotOptions { Address = address, Count = 150 });
```

`BotWander` is a script of the engine: each bot heads for one of the points,
then wanders at random within a radius. Give it the speed at which the rules
of the game move a player, in blocks per tick, and a function that turns a
horizontal direction into the input type:

```csharp
WorldPosition[] barns = [WorldPosition.FromBlocks(0, 64, 0), WorldPosition.FromBlocks(2_000, 64, -500)];
var wander = new BotWander<OrchardInput>(ToInput, speed: 0.15f, radius: 24, barns);
network.Bots.Start(type, wander, new BotOptions { Address = address, Count = 50, NamePrefix = "visitor-" });
```

With points far apart, the bots spread over separate areas of interest; with
one point, they gather in the same chunks. The server works differently in
the two cases.

## 4. Read the measurements

`Bots.Measure()` gives, for each bot and in total:

- the bytes received by channel;
- the bytes sent;
- the round trip;
- the inputs sent;
- the corrections of the clock.

Write them as JSON for a tool that checks them:

```csharp
using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
network.Bots.Measure().WriteJson(writer);
```

`Bots.Stop(bot)` disconnects one bot, and `Bots.StopAll()` every bot.

## See also

- [nNetwork](../../src/nNetwork/README.md#bots): the bots, their clock, and
  their limitations.
- [Send a message between client and server](send-a-message.md).
