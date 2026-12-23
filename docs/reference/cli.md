# The `nobara` command-line tool

This page is the reference for `nobara`, the tool that generates the solution
of a game, builds and packs its targets, runs its scenarios, and keeps the
generated sections of the module sheets up to date. How it works inside is described in [the tool
page](../../tools/Nobara.Cli/README.md).

## Usage

```text
nobara <command> [options]
```

| Option | Applies to | Effect |
| --- | --- | --- |
| `-C`, `--directory <dir>` | Every command | Runs in this folder instead of the current one. |
| `--check` | `generate`, `docs` | Fails when a file kept in version control is out of date, without changing it. Files under `obj/` are still written. |
| `--development` | `build` | Builds for development: see [development builds](#development-builds). |
| `--without <name>` | `test` | Skips what needs this capability, such as `gpu`. Repeat it, or separate names with commas. |
| `--no-build` | `test` | Runs the targets as they are, without building them. |
| `--rebuild` | `test` | Builds every target that a run uses once, even when it is up to date. |
| `--report <file>` | `test` | Writes the report to this file instead of `out/test/report.json`. |
| `-h`, `--help` | | Shows the usage. |
| `--version` | | Shows the version of the tool. |

| Exit code | Meaning |
| --- | --- |
| 0 | The command succeeded. |
| 1 | The command found problems, reported on the error output. |
| 2 | The command line cannot be understood. |

Problems name their file, with its line and column when they are known, as
in `engine.nobara(4,6): error NRC212: <Set> names the unknown key
'example.mobs.cuont'`. The codes are listed in [the resource compiler
page](../../tools/Nobara.ResourceCompiler/README.md#diagnostics) and [the tool
page](../../tools/Nobara.Cli/README.md#errors).

## `nobara generate`

In the folder of a game, next to [`project.nobara`](formats/project-nobara.md),
resolves the modules of the game and writes:

| File | Kept in version control | Content |
| --- | --- | --- |
| `<Name>.slnx` | Yes | The solution: the projects of the local modules and of the overrides, their auxiliary projects and contract assemblies, and the entry assembly. |
| [`project.nobara.lock`](formats/project-nobara-lock.md) | Yes | The modules of the game, transitive ones included, with their versions. |
| `obj/nobara/modules.props` | No | The [module map](../../tools/Nobara.Sdk/README.md#local-modules) that `Nobara.Sdk` reads. |
| `obj/nobara/entry/` | No | The project of the entry assembly, its `main()` for each side, and the icon of the executables. |

`<Name>` is the `<Name>` of the game, without the characters that a file name
cannot hold. The modules of the game are its `<Local>` and `<Package>`
entries and, transitively, the modules they require; optional dependencies
are not pulled in. Packages are restored with NuGet, and the version of the
lock file is kept while it satisfies every range.

In a folder without `project.nobara` that has a `src/` or a `tools/` folder,
such as the engine repository, `generate` writes the solution `Nobara.slnx`
from the projects `src/<folder>/<name>/<name>.csproj` and
`tools/<name>/<name>.csproj`, and the module map from those that have a
`module.nobara`.

## `nobara build [target]`

Builds one target of [`build.nobara`](formats/build-nobara.md), or every
target. It runs `generate` first, then, for each target:

1. checks the modules of the target and [`engine.nobara`](formats/engine-nobara.md);
2. compiles and publishes the modules of the target and the entry assembly;
3. arranges the installed game in `out/<target>/`;
4. records the hash of each module and library in the distribution manifest,
   with the list of every module of the distribution, installed or not;
5. packs `out/<target>.zip`.

A client target ships the modules of both sides, since a client hosts an
integrated server; a server target ships those of the server side. The
modules that a target disables are left out.

The build stops at the first problem, before anything is compiled when the
composition is refused:

| Refusal | Code |
| --- | --- |
| A required dependency is missing, or disabled by the target. | `NRC201`, `NCLI004` |
| A module or a dependency is outside its version range. | `NRC202` |
| A platform module depends on a game module. | `NRC203` |
| The dependencies form a cycle. | `NRC204` |
| Two active modules conflict. | `NRC205` |
| Two active modules reserve the same resource. | `NRC206` |
| A short name, a configuration key, or a state is declared twice. | `NRC207` to `NRC209` |
| An initial state is not provided by an active module of its side. | `NRC210` |
| A base module has no active backend on a side where it requires one. | `NRC211` |
| `engine.nobara` names an unknown key, gives an invalid value, or names an absent module. | `NRC212`, `NRC213`, `NRC216` |
| An error policy is not allowed, or the cascade of a `disable` or `log` module would stop the game. | `NRC214`, `NRC215` |
| The target is unknown, disables an unknown or required module. | `NRC217` |
| The target is for a platform other than `win-x64`. | `NCLI001` |
| Two modules need incompatible versions of a library. | `NCLI002` |

### The installed game

```text
out/<target>/
  bin/            .NET runtime, core, entry assembly with the distribution manifest
  lib/            libraries that modules use, contract assemblies included
  system/         platform modules
  game/           game modules
  <Name>.exe      client target; <Name>Server.exe for a server target
```

A [contract assembly](../explanation/glossary.md#contract-assembly) is
installed in `lib/` when its module is installed, and also when only a module
that depends on its module is, such as a server module whose optional
dependency is a client module.

The archive `out/<target>.zip` holds the same files under a folder named
after the executable. At start-up, the core refuses to load a module or a
library whose file differs from the one the build hashed, and names the file.

### Development builds

`nobara build <target> --development` builds with the `Debug` configuration,
without ReadyToRun, and does not pack the target. Its executable accepts
`--hot-reload`: the game then runs in development mode and reloads the `.nof`
files of the modules built from projects when they change. See [the hot reload
page](../../tools/Nobara.HotReload/README.md). A release executable refuses
`--hot-reload`.

### Launch options

| Option | Builds | Effect |
| --- | --- | --- |
| `--hot-reload` | Development | Runs the engine in development mode and reloads the `.nof` files that change. |
| `--profile` | All | Turns on the [profiler](../../src/Core/README.md#profiler) from start-up. |
| `--data <folder>` | All | Puts the data folders of the game (`config/`, `logs/`, `worlds/`, and the others) in this folder, instead of the user data of the system for a client or the folder of a dedicated server. |
| `--test` | All | Runs under [`nobara test`](#nobara-test-scenario): turns on the profiler, stops the game cleanly when the standard input closes, and writes the measures of the profiler to `measurements/profiler.json` of the data folder at exit. |

## `nobara package [target]`

Packs the installed game of one target, or of every target, into
`out/<target>.zip`, as the last step of `build` does. The target must have
been built.

## `nobara test [scenario…]`

Runs the scenarios of the game: each folder of `scenarios/` that holds a
[`scenario.nobara`](formats/scenario-nobara.md) file, in the order of their
names, or those named. A name can hold `*`, which stands for any text:
`nobara test 0*` runs `01-boot` and `02-loop`. The guide [Write an automated
scenario](../guides/write-an-automated-scenario.md) walks through one.

For each scenario, `test`:

1. skips it when it needs a capability given to `--without`;
2. runs its steps in order: a `<Build>` builds a target and checks the result
   and the output of the build; a `<Run>` builds the targets of its processes
   when they are out of date, chooses its free ports, starts its processes,
   waits for them to end, and checks them;
3. kills every process still running when the runs take longer than the
   timeout of the scenario, and fails it.

A target is out of date when a file of the game, of a module built from a
project, or of the core of a clone of the engine changed since its last
build, or when the run needs the other kind of build, development or
release. `--no-build` uses the targets as they are; `--rebuild` builds them
once anyway.

Each process starts with `--data <folder> --test` and the arguments of the
scenario, its settings written to `config/settings.xml` of its data folder.
A scenario fails when a process:

- ends with another exit code than expected, 0 by default; a crash report of
  its data folder is named;
- lacks an expected line, in order, or holds a forbidden one: `ASSERT FAIL`
  and `SCENARIO FAIL` always are;
- exceeds a budget, or does not report its measure;
- does not stop within 30 seconds once asked, or does not start because the
  process it waits for was not ready.

It also fails, before it starts any process, when no port is free for a
`<Port>`.

The output goes to `out/test/`, emptied for each scenario that runs:

| Path | Content |
| --- | --- |
| `report.json` | The machine report of the last run: see [the report](#the-report). |
| `<scenario>/<process>.log` | The output of a process, both streams merged by time stamp. |
| `<scenario>/<process>/` | Its data folder: `config/`, `logs/` with its crash reports, `measurements/`. A process of the same name in a later run of the scenario keeps it. |
| `<scenario>/build-<target>.log` | The output of a build. |

The console shows a line per scenario, `PASS`, `FAIL` with each reason, or
`SKIP` with its capability, then a summary. The exit code is 0 when no
scenario failed, skipped ones included, and 1 otherwise.

### Measures

A measure is a named number that a process reports, read once it ended:

- a line `MEASURE <name> <value>` of its output, the value in invariant
  notation; text after the value is ignored, and the last line of a name
  wins;
- a number of a JSON file of `measurements/` in its data folder: its name is
  the name of the file, then the path to the number, such as
  `bots.totals.bytesReceived` or `bots.each[3].roundTripMs`.

`--test` writes the profiler to `measurements/profiler.json`, by context,
kind, module, and name. A phase has no module: the mean duration of the
phase `Simulation` of the server is `profiler.server.phase.Simulation.meanMs`.
Each entry gives `calls`, `totalMs`, `meanMs`, `maxMs`, `allocatedBytes`, and
`gcMs`, since start-up or since a module called `Profiler.Reset()`.

### The report

`report.json` is a JSON object, `format` 1:

| Field | Content |
| --- | --- |
| `format` | `1`. |
| `tool`, `game` | The version of the tool and the name of the game. |
| `started`, `durationSeconds` | When the run started, in UTC, and how long it took. |
| `passed`, `failed`, `skipped` | The number of results of each outcome. |
| `results` | One object per result, in the order they ran. |

A result has a `kind`, `scenario` in this version, a `name`, a
`description`, an `outcome` (`passed`, `failed`, or `skipped` with its
`reason`), a `durationSeconds`, and its `failures`, one sentence each. A
scenario adds:

| Field | Content |
| --- | --- |
| `builds` | Each build: `target`, `development`, `checked` (a `<Build>` of the scenario) or not (needed by a run), `upToDate`, `exitCode`, `log`, `checks`. |
| `runs` | Each run: `timedOut`, and its `processes`. |
| `processes` | `name`, `target`, `skipped` with its reason, or `exitCode` (`null` when killed), `killed`, `durationSeconds`, `log`, `data`, `crashReports`, `checks`, `asserts`, `budgets`, and every `measures`. |

A check has `check`, `passed`, and `detail` when it failed. An assertion has
`name`, `passed`, and `detail`. A budget has `measure`, `min`, `max` (with
the tolerance applied, `null` when absent), `tolerance`, `outcome`, `detail`,
and the `values` it checked.

## `nobara docs`

Rewrites, in each `src/<folder>/README.md`, the sections between
`nobara:generated` markers, from the `module.nobara` of the module of the
folder:

```markdown
<!-- nobara:generated:begin dependencies -->
<!-- nobara:generated:end -->
```

| Section | Content |
| --- | --- |
| `level` | Level and side, the sides where the module requires a backend, and the module it is a backend of. |
| `dependencies` | Required and optional dependencies with their ranges, and third-party libraries. |
| `states` | States provided, with their side. |
| `configuration` | Configuration keys: scope, type, default, bounds or values, side. |

The module of a folder is the one whose identifier starts the identifiers of
the others, such as `example.voxel` for `example.voxel.renderer`. A marker
can name another module of the folder after its section:
`<!-- nobara:generated:begin level example.voxel.renderer -->`. The sheet of
the core, which is not a module, gets fixed text.

With `--check`, `docs` fails when a section is out of date; the CI runs it.

## Known limitations

- Only `win-x64` is built, and only the main executable of each side.
- `nobara run` and `nobara new` do not exist yet; `nobara test` runs
  scenarios only.
- `nobara test` runs one scenario at a time, on the machine where it runs.
  A process stops cleanly only through its standard input: it must be an
  executable that the tool generated.
- A target is out of date only by its files: a change of the SDK, or of a
  package of the same version, needs `--rebuild`.
