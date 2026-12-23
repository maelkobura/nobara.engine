# The `scenario.nobara` file

This page is the reference for `scenario.nobara`, the file that describes an
automated scenario of a game: what to build, which processes to start, and
what their output and their measures must show. Each scenario is a folder of
`scenarios/` at the root of the game, named after the scenario, that holds
this file. [`nobara test`](../cli.md#nobara-test-scenario) reads it; it is
not compiled into the distribution.

## Example

```xml
<NobaraScenario format="1">
  <Description>Twenty bots walk around a dedicated server.</Description>
  <Timeout>120</Timeout>
  <Run>
    <Port name="game" />
    <Process name="server" target="server" ready="The server context is running" stopAfter="bots">
      <Environment name="EXAMPLE_PROFILE" value="walk" />
      <Setting key="network.port" value="{port:game}" />
      <ExpectFile>expected-server.txt</ExpectFile>
      <Budget measure="profiler.server.phase.Simulation.meanMs" max="60%" tolerance="10%" />
    </Process>
    <Process name="bots" target="client" after="server">
      <Bots count="20" script="wander" address="127.0.0.1:{port:game}" />
      <Expect>ASSERT PASS 20 bots connected</Expect>
      <Budget measure="bots.each[*].statistics.bytesReceived" max="2000000" />
    </Process>
  </Run>
</NobaraScenario>
```

## Root element

`<NobaraScenario>` is the root element. Its required `format` attribute holds
the version of the file format; the current format is `1`.

| Element | Required | Content |
| --- | --- | --- |
| `<Description>` | No | What the scenario proves, copied to the report. |
| `<Requires>` | No | Capabilities the scenario needs, such as `gpu`, separated by spaces or commas; may repeat. `nobara test --without <name>` skips the scenario when it needs that name. |
| `<Timeout>` | No | The most seconds that the runs of the scenario may take together; 300 by default. Builds are not counted. |
| `<Build>` | No | A build to check. |
| `<Run>` | No | Processes to start together. |

A scenario has at least one `<Build>` or `<Run>`; they run in the order of
the file. A capability is any name that the game chooses, such as `gpu` for
a machine with a graphics driver or `timing` for a machine whose timings
are stable enough for budgets.

When the folder of the scenario holds its own
[`project.nobara`](project-nobara.md), `engine.nobara`, and `build.nobara`,
the scenario builds and runs that game, a composition of its own, instead of
the game of the root.

## `<Build>`

Builds a target as [`nobara build`](../cli.md#nobara-build-target) does, even
when it is up to date, and checks the result: a build that must be refused,
for example.

| Attribute or element | Required | Content |
| --- | --- | --- |
| `target` | Yes | A target of `build.nobara`. |
| `development` | No | `true` for a development build; `false` by default. |
| `exitCode` | No | The expected result: 0 when the target builds, 1 when it is refused; 0 by default. |
| `<Expect>`, `<ExpectFile>`, `<Forbid>` | No | Lines of the output of the build: see [checks](#checks). |

## `<Run>`

| Element | Required | Content |
| --- | --- | --- |
| `<Port name="…"/>` | No | A free port of the loopback, chosen when the run starts, free over UDP and TCP; `{port:<name>}` gives it to the processes of the run. The scenario fails when no port is free. |
| `<Process>` | Yes | A process to start; may repeat. |

The run ends once every process has ended.

## `<Process>`

Starts the executable of a built target: `out/<target>/<Name>.exe`, or
`<Name>Server.exe` for a server target. The run builds the target first when
it is out of date.

| Attribute | Required | Content |
| --- | --- | --- |
| `name` | Yes | The name of the process in the run: letters, digits, dots, dashes, and underscores. It names its log and its data folder. |
| `target` | Yes | A target of `build.nobara`. |
| `development` | No | `true` to run a development build of the target; `false` by default. One run cannot use both builds of a target. |
| `requires` | No | Capabilities the process needs. Without one of them the process is skipped, with every process that waits for it. |
| `after` | No | Another process of the run: this one starts once that one is ready. When that one ends before, this one does not start, and the scenario fails. |
| `ready` | No | Text of the line that tells the process is ready. Without it, the process is ready once started. |
| `stopAfter` | No | Another process of the run: once that one has ended, this one is asked to stop, by closing its standard input, and is killed if it has not stopped 30 seconds later. Use it for a server that runs until its clients are done. |
| `exitCode` | No | The expected exit code; 0 by default. |

| Element | Content |
| --- | --- |
| `<Argument>` | An argument given to the executable after `--data <folder> --test`, such as `--hot-reload`; may repeat. |
| `<Environment name="…" value="…"/>` | An environment variable of the process. |
| `<Setting key="…" value="…"/>` | A key of the settings of the player, written to `config/settings.xml` of the data folder of the process. The other keys of an earlier run of the scenario are kept. |
| `<Bots count="…" script="…" address="…"/>` | The bots that the process hosts: see [bots](#bots). At most one. |
| `<Expect>`, `<ExpectFile>`, `<Forbid>` | Lines of the output of the process: see [checks](#checks). |
| `<Budget>` | A bound on a measure: see [budgets](#budgets). |

`{port:<name>}` in an argument, the value of a variable, a setting, or the
address of the bots, gives a port of the run. Other braces are text.

### Bots

`<Bots>` gives the process three environment variables, which the module
that hosts bots in the game reads to start them with `INetwork.Bots.Start`:

| Variable | Attribute | Content |
| --- | --- | --- |
| `NOBARA_BOT_COUNT` | `count` | The number of bots, 1 by default. |
| `NOBARA_BOT_SCRIPT` | `script` | The name of a script of the game; empty by default. |
| `NOBARA_BOT_ADDRESS` | `address` | The address of the server, such as `127.0.0.1:{port:game}`. Required. |

The engine does not start bots by itself: the input type and the scripts
belong to the game. See [Write a bot script](../../guides/write-a-bot-script.md).

## Checks

| Element | Content |
| --- | --- |
| `<Expect>` | A line to find in the output: literal text that one line holds. The lines of a process or a build are found in the order of the file. |
| `<ExpectFile>` | A file of the folder of the scenario whose lines are expected, in order: one literal text per line; empty lines and lines starting with `#` are left out. |
| `<Forbid>` | Text that no line may hold. A process always forbids `ASSERT FAIL` and `SCENARIO FAIL`. |

The output of a process merges its standard output and its error output by
the time stamp that starts each line of the engine. A line without a time
stamp, such as a stack trace, stays with the line before it.

The lines `ASSERT PASS <name>` and `ASSERT FAIL <name>: <detail>` that a
process logs are listed in the report, and an `ASSERT FAIL` fails the
scenario.

## Budgets

| Attribute | Required | Content |
| --- | --- | --- |
| `measure` | Yes | The name of a measure: see [measures](../cli.md#measures). `*` stands for any text without a dot, such as `bots.each[*].statistics.roundTripMs`; every measure that it matches is checked. |
| `min` | No | The lowest value allowed. |
| `max` | No | The highest value allowed. |
| `tolerance` | No | A percentage, such as `10%`, by which a value may pass the bounds: `max` grows and `min` shrinks by it. 0 by default. |
| `requires` | No | Capabilities the check needs; without one of them, it is skipped and the measure is still reported. |

A budget has `min`, `max`, or both. A bound is a number in the unit of the
measure, or a percentage such as `60%`: that fraction of the duration of a
tick, in milliseconds, at the tick rate of `engine.nobara` (30 ticks per
second when the file has no `<Loop>`). A budget fails when a value is out of
bounds, or when the process reported no measure of that name.

## Diagnostics

A problem in the file is reported with its line and column, with the code
`NCLI005`, and no scenario runs:

| Problem | Message |
| --- | --- |
| Unknown attribute or element | `<Process> has no attribute 'wait'` |
| Missing attribute | `<Process> needs a 'target' attribute` |
| Invalid value | `development is 'true' or 'false', not 'maybe'` |
| Unknown port | `'{port:game}' names no <Port> of this run` |
| Unknown process | `stopAfter="nobody" names no other process of this run` |
| Processes that wait for each other | `process 'server' waits for itself through after=` |
| Missing expected file | `the expected file 'missing.txt' does not exist` |
| Budget without bound | `a <Budget> needs min, max, or both` |
