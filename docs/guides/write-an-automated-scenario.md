# Write an automated scenario

This guide turns a check of a fictional game into a scenario that
[`nobara test`](../reference/cli.md#nobara-test-scenario) runs on every
build: a dedicated server counts its ticks, checks them itself, reports a
measure, and stays within a budget of its tick. The excerpts of steps 1 and
2 come from the sample game of `tools/Nobara.Cli.Tests/SampleGame/`, which
the tests of the tool build and test; those of steps 4 and 5 are
illustrations.

Prerequisites:

- a game whose `build.nobara` has a server target, here `server`;
- a module of the game that runs the check: the sample uses
  `Example.Ticker`, which stops the server after a few ticks.

## 1. Report from the game

The game checks what only it can see, and tells the tool through its log.
Log a line `ASSERT PASS <check>` for each check that holds, and
`ASSERT FAIL <check>: <detail>` for each that does not; log a line
`MEASURE <name> <value>` for each value to keep or to bound. Then stop the
game, with an exit code of 0 when it went well:

```csharp
// Lines that nobara test reads: an assertion, then a measure.
_context!.Logger.Info("ASSERT PASS the ticker counts every tick");
_context.Logger.Info("MEASURE ticker.ticks " + _ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
_context.Logger.Info("stopping after " + _ticks + " ticks");
_context.RequestStop();
```

Write the value of a measure in invariant notation. A module that measures
a window of its own, rather than the whole run, calls
`context.Profiler.Reset()` when the window starts: the profiler is on in a
test run, and its measures are written when the game stops.

## 2. Describe the scenario

Create `scenarios/ticks/scenario.nobara` in the folder of the game. It
starts the server, expects the lines in order, and bounds two measures: the
mean duration of the phase `Simulation`, at most 60% of a tick, and the
ticks counted, exactly 5:

```xml
<NobaraScenario format="1">
  <Description>The dedicated server counts its ticks, then stops itself.</Description>
  <Timeout>120</Timeout>
  <Run>
    <Process name="server" target="server">
      <Expect>speed 3</Expect>
      <Expect>ASSERT PASS the ticker counts every tick</Expect>
      <Expect>stopping after 5 ticks</Expect>
      <!-- A tick of the server takes at most 60% of its duration: 20 ms at 30 ticks per second. -->
      <Budget measure="profiler.server.phase.Simulation.meanMs" max="60%" />
      <Budget measure="ticker.ticks" min="5" max="5" />
    </Process>
  </Run>
</NobaraScenario>
```

Every element is described in [the `scenario.nobara`
reference](../reference/formats/scenario-nobara.md).

## 3. Run it

From the folder of the game:

```sh
nobara test ticks
```

The tool builds the server target if a file changed since its last build,
starts it with a data folder of its own, waits for it to stop, and checks
it:

```text
== ticks
  run server
  server: budget profiler.server.phase.Simulation.meanMs held: profiler.server.phase.Simulation.meanMs = 0.021
  server: budget ticker.ticks held: ticker.ticks = 5
PASS ticks (1.2 s)
1 passed, 0 failed, 0 skipped in 1.3 s. Report: C:\Games\Example\out\test\report.json
```

`nobara test` without a name runs every scenario; its exit code is 0 only
when none failed, which is what a CI job checks. The log of the server is in
`out/test/ticks/server.log`, its data folder in `out/test/ticks/server/`,
and every check, assertion, budget, and measure in `out/test/report.json`.

## 4. Add a server and its bots

A scenario of the network starts a server and a process that hosts bots.
Declare a free port, give it to the server as a setting and to the bots as
their address, start the bots once the server is ready, and stop the server
once the bots are done:

```xml
<Run>
  <Port name="game" />
  <Process name="server" target="server" ready="The server context is running" stopAfter="bots">
    <Setting key="network.port" value="{port:game}" />
  </Process>
  <Process name="bots" target="client" after="server">
    <Bots count="20" script="wander" address="127.0.0.1:{port:game}" />
    <Expect>ASSERT PASS 20 bots connected</Expect>
  </Process>
</Run>
```

The process of the bots reads `NOBARA_BOT_COUNT`, `NOBARA_BOT_SCRIPT`, and
`NOBARA_BOT_ADDRESS`, and starts them as [Write a bot
script](write-a-bot-script.md) shows. Before it stops, it writes
`INetwork.Bots.Measure()` with `BotMeasurements.WriteJson` to
`measurements/bots.json` of its data folder, `context.Paths.Root`: each
number becomes a measure, such as `bots.totals.bytesReceived`, that a
`<Budget>` can bound.

## 5. Skip what a machine cannot run

Mark what needs a graphics driver, or stable timings, with a capability of
your choice:

```xml
<Requires>gpu</Requires>
<Budget measure="profiler.server.phase.Simulation.meanMs" max="60%" requires="timing" />
```

A CI runner without them runs `nobara test --without gpu,timing`: it skips
the scenario and the budget, says so, and still reports the measure.
