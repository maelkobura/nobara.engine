# Core

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="Core" src="logo-light.png" width="360">
</picture>

This page is the module sheet of the core: what it provides to modules and
to the entry point of a game, and the rules it enforces. The core is
described in context in [the architecture page](https://github.com/NobaraEngine/docs/blob/main/explanation/architecture.md).

## Purpose

The core loads the modules of a distribution, refuses compositions that
cannot run, and takes each module through its lifecycle in a context, with a
service registry, a loop of phases with a fixed tick, error policies, and
logging. It loads the resources of the modules, applies their overrides,
resolves their tags, and gives the modules their configuration keys. It runs
the jobs of the modules on a pool of worker threads, measures what each
context, module, phase, and job costs, and provides the low-level
foundations that modules share: unmanaged arrays, pools, bit sets, and
integer math.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Core, on the client and on the server. The core is not a module: it has no `module.nobara`.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
None. The core depends on no module.
<!-- nobara:generated:end -->

Third-party library: `Google.Protobuf` (BSD-3-Clause), to read the compiled
manifests, resources, and schemas.

## Entry points

| Member | Use |
| --- | --- |
| `Engine.Run(EngineOptions)` | The start-up point of a game: loads the engine, runs the loop of the main context until a stop is requested, and returns the exit code. |
| `Engine.Load(EngineOptions)` | Reads the distribution, checks its modules (step 0), loads them (step 1), and creates the main context. |
| `EngineContext.Start()`, `EngineContext.Stop()` | Run steps 2 to 4, then steps 6 and 7, for every module of the context. |
| `EngineContext.RunFrame()`, `EngineContext.Run()`, `EngineContext.RequestStop()` | Run one frame of the loop, run frames until a stop is requested, and request that stop. |
| `IModule` | The code of a module, instantiated once per context. Each lifecycle step is a method that does nothing by default. |
| `[assembly: ModuleEntry(typeof(...))]` | Names the class that implements `IModule` in the assembly of a module. |
| `ModuleContext` | What a module receives at each step: `Publish`, `Resolve`, `TryResolve`, `IsModuleActive`, `AddEmergencyHook`, `VerifyStates`, `Post`, `SynchronizationContext`, `RequestStop`, `ForwardStopRequest`, `InterceptStopRequests`, `GetContextControl`, `ReportFault`, its rank in the load order (`LoadOrder`), the modules of its context in load order, disabled ones included (`ContextModules`), those of the process (`ProcessModules`), whether the engine runs in development mode (`DevelopmentMode`), its logger, the identity of the game, its initial states, and its modules (`Distribution`), the loop, its settings, its resources, its module configuration, its jobs, its profiler, and the data folders. |
| `ModuleInfo`, `ModuleAbout` | A module of the distribution: its manifest, and [its presentation](#presentation-of-the-modules). |
| `ModuleSettings`, `SettingSubscription` | `context.Settings`: the configuration keys of the module and of its dependencies, typed reads, the values the player chooses, the changes of values, and the settings file. |
| `ModuleResources`, `ResourceData`, `ResourceTag`, `FreeProperty` | `context.Resources`: decoders, decoded objects, loaded resources, tags, free properties, and binary files. |
| `ModuleContext.ModuleConfig`, `GenericElement` | The `<ModuleConfig>` block of `engine.nobara` that targets the module, in the generic representation. |
| `ModuleLoop`, `IPhaseHandler`, `LoopSubscription` | The loop as a module sees it: its phases, subscriptions to a phase or to the start of the frame, and `GetTickControl`. |
| `TickControl`, `ContextControl` | The levers of the core: on the fixed tick (pause, time scale, tick rate), and on contexts. |
| `IModuleSource`, `AssemblyModuleSource`, `ExpectedLibrary` | Where the modules are found: the single loading interface, and its implementation over the `system/`, `game/`, and `lib/` folders. |
| `Engine.ReloadResources`, `ModuleResources.RegisterReloadHandler`, `ResourceReload` | [Reloading resources](#reloading-resources) while the game runs, in development mode. |
| `EngineOptions.OnLoaded` | Code that `Engine.Run` calls once the engine is loaded, before the main context starts, such as a development tool. |
| `ModuleJobs`, `IJob`, `IJobFor`, `JobHandle`, `JobPriority` | `context.Jobs`: jobs that run once or once per index, their dependencies, priorities, and waits. |
| `JobAccess`, `JobData`, `LoopAccess` | The data that a job, or code on the loop thread, reads and writes, and the checks of development mode. |
| `Profiler`, `ModuleProfiler`, `ProfilerMarker`, `ProfileEntry` | `Engine.Profiler` and `context.Profiler`: what each context, module, phase, job, and scope costs. |
| `NativeArray<T>`, `ObjectPool<T>`, `BitSet`, `IntMath` | The low-level foundations, in `Nobara.Core.Memory`, `Nobara.Core.Collections`, and `Nobara.Core.Mathematics`. |
| `WorldPosition`, `WorldTransform` | Positions and transforms with the same precision everywhere in the world, shared by the modules that place things in it, in `Nobara.Core.Mathematics`. |
| `Logger`, `ILogSink` | Structured logging. |
| `EnginePaths` | The data folders: config, worlds, mods, cache, logs, profiles. |
| `[HotPath]`, `[AllocatingWork]`, `[LoopCallback]`, `[UsesOptionalDependency]`, `[DeterministicGeneration]` | The attributes that [the engine analyzers](https://github.com/NobaraEngine/docs/blob/main/reference/analyzers.md) read. |

<!-- nobara:generated:begin states -->
States provided: none.
<!-- nobara:generated:end -->

### Starting a game

Every `main()` of a game calls the start-up point, after its own
preparations:

```csharp
public static int Main() => Engine.Run(new EngineOptions { Side = Side.Client });
```

`Engine.Run` loads the engine, starts the main context, runs its loop on the
calling thread until a module calls `RequestStop` or Ctrl+C is pressed, stops
the context, and returns 0. When a module intercepts stop requests, Ctrl+C
goes to that module, which stops the context when it decides to (see
[Reserved phases and levers](#reserved-phases-and-levers)); a second Ctrl+C
ends the process. It returns 1 when the distribution cannot start or
a module stops the game on an error; the logs and the crash report say why.

A host that drives the frames itself, such as a test, loads the engine
instead:

```csharp
using Engine engine = Engine.Load(new EngineOptions { Side = Side.Client });
engine.MainContext.Start();
engine.MainContext.RunFrame();
engine.MainContext.Stop();
```

By default the distribution manifest is the resource `nobara/distribution.pb`
of the entry assembly, the modules are in the parent folder of the folder of
the entry assembly, and the data folders are in the user data of the
operating system for a client, or in the install folder for a dedicated
server.

### Lifecycle

| Step | Once per | What happens |
| --- | --- | --- |
| 0. Discovery | Process | Integrity, manifests, and checks of the composition. No module code runs. |
| 1. Loading | Process | Assemblies are loaded: platform modules, then game modules, each after its dependencies. |
| 2. Registration | Context | Each module publishes its services. Resolving one throws. |
| 3. Initialization | Context | Each module resolves the services of its dependencies and creates its state. |
| 4. Start | Context | Last preparations. |
| 5. Execution | Context | The loop runs. |
| 6. Stop | Context, reverse order | Each module ends its activity. |
| 7. Release | Context, reverse order | Each module frees its resources. |

Each step runs for every module before the next step starts. Steps 6 and 7
run for the modules that reached the matching earlier step.
`context.LoadOrder` is the rank of the module in the load order of its
context, from 0: a module that orders the code of other modules breaks ties
with it.

### Loop

Each context runs its loop on its loop thread. The phases, their order, the
fixed phase, and the tick rate come from `<Loop>` in
[`engine.nobara`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/engine-nobara.md). The core
does not know what a phase contains; a phase declared for one side does not
exist in the context of the other side. A distribution without `<Loop>` runs
`Input`, `Simulation` (fixed), `PostSimulation`, and `Render` (client only),
at 30 ticks per second.

Each frame runs, in this order:

1. the synchronization point: the callbacks posted since the previous frame;
2. the handlers subscribed to the start of the frame, where the states of the
   application change between two frames;
3. each phase in order. A phase that is not fixed runs once. A fixed phase
   runs once per tick due: the elapsed time feeds an accumulator, and each
   tick consumes the duration of one tick, so a frame runs zero, one, or
   several ticks. When the loop has several fixed phases, they share the
   tick, and each runs all the ticks of the frame at its own place.

A module subscribes an `IPhaseHandler` to a phase during registration, with
`context.Loop.Subscribe("Input", handler)`. The handlers of a phase run in
the order they subscribed, which is the load order. Disposing the
subscription removes the handler at once, even from the frame that runs. The
handler receives a `PhaseTime`: the frame and tick numbers, the duration of a tick in
a fixed phase or the real frame time elsewhere, and outside fixed phases the
fraction of a tick accumulated since the last one, to interpolate what is
drawn.

After a long pause, such as a breakpoint, one frame accounts for at most
`EngineOptions.MaxFrameTime` (250 ms by default), and a warning is logged.
`EngineOptions.FramePacing` sets how `Run` paces the frames: `Free` for a
client, whose rendering paces the loop, and `Tick` for a dedicated server,
which waits for each tick. `EngineOptions.TimeProvider` replaces the clock,
for tests that move the time themselves.

### Reserved phases and levers

A module reserves a phase by listing the exclusive resource `loop.` and the
name of the phase in lower case, such as `loop.simulation`, in the
`<Reserves>` of its `module.nobara`. Only that module subscribes to the phase;
the others register with it. Discovery refuses two modules that reserve the
same phase. Without a reservation, the phase is open to every module and the
tick runs in real time at the declared rate.

The levers of the core go to the modules that hold the matching reservation:

| Lever | Reservation | What it does |
| --- | --- | --- |
| `context.Loop.GetTickControl()` | a fixed phase, such as `loop.simulation` | `Paused` suspends the fixed phases; `TimeScale` changes how fast time accumulates, so the number of ticks per second, and not the duration of a tick; `TickRate` changes the duration of a tick. The time scale goes up to 100 and the tick rate up to 1000 ticks per second. Changes take effect at the next frame. |
| `context.GetContextControl()` | `core.contexts` | Creates and destroys the server context of an integrated server, from the main client context; see [Integrated server](#integrated-server). |
| `context.InterceptStopRequests(handler)` | `core.contexts` | Hands the stop requests of the context to the module instead of stopping it: Ctrl+C, the cancellation of `Run`, `EngineContext.RequestStop`, and `ModuleContext.ForwardStopRequest`. The handler runs on the loop thread at the start of the next frame; requests made before it runs are merged. The module stops the context with `ModuleContext.RequestStop`, which is never intercepted. Called during registration. |
| `context.GetProcessBridge<TBridge>()` | `core.bridge` | Gives the one object of type `TBridge` that the instances of the module share across every context of the process, created on the first call; see [Process bridge](#process-bridge). |

A module that relays a stop request from outside the game, such as the
player closing the window, calls `context.ForwardStopRequest()`: the request
takes the same path as Ctrl+C, so the module that intercepts stop requests
receives it, and without one the context stops after the frame.
`RequestStop` is for a module that decides that the context stops.

### Integrated server

A client can host the server context of an integrated server, for a solo
game or a listen server. The module that reserves `core.contexts` in the main
client context creates it with `ContextControl.CreateIntegratedServer` and
destroys it with `DestroyIntegratedServer`; the core decides nothing on its
own. Both calls return at once:

1. Creating makes a server context with its own instances of the modules of
   the server side and its own service registry, and starts a second loop
   thread, owned by the core. On that thread, the modules go through steps 2
   to 4, then the loop runs, paced by its ticks. Assemblies, integrity, and
   resources are not loaded again: the decoded resources are shared by the
   process, and a context created after a reload starts from the reloaded
   resources.
2. Destroying hands a stop request to the server context, as Ctrl+C does in
   a dedicated server: the module that intercepts its stop requests, such as
   nContext, ends its world, saves, and stops the context when it is ready;
   without one, the context stops at the end of its current frame. Its jobs
   are waited for, its modules go through steps 6 and 7 in reverse order, and
   its loop thread ends. Destroying, then creating again, leaves nothing
   behind: module instances, threads, setting subscriptions.

The module learns what happens through the notices it passes to
`CreateIntegratedServer(onNotice)`: `Started` once steps 2 to 4 are done,
`StartFailed` with the module, the step, the reason, and the crash report, and
`Stopped`, destroyed (`Requested`), stopped by itself, or stopped on an
error. The server context leaves on its own after a stop: destroying it then
does nothing. When it stops by itself, such as when its world cannot open,
the module that reserves `core.contexts` in the server context explains why
with `ContextControl.SetStopReason`, and `Stopped` gives that reason to the
client. Each notice runs on
the loop thread of the client at the synchronization point of a frame, and
`ContextControl.IntegratedServerState` tells at any time whether the server
context is `Starting`, `Running`, `Stopping`, or absent (`None`).

The rules:

- One integrated server at a time, created only from the main client
  context, and only when the distribution holds modules of the server side
  (`CanCreateIntegratedServer`). A dedicated server cannot host one
  (`NotSupportedException`). Creating while one exists, stopping ones
  included, throws `InvalidOperationException`: wait for its `Stopped` notice.
- A module whose policy is `Stop` that throws in the server context stops that
  context alone, after its emergency hooks and its crash report; the client
  receives `Stopped` or `StartFailed` and goes on. `Stop` in the client
  context stops the process as before.
- Ctrl+C and the other stop requests go to the main context. The integrated
  server follows: when the main context stops, or the engine is disposed, the
  core destroys the integrated server, through the same stop request, and
  waits for it before the modules of the client stop.
- Logs, crash reports, and profiler markers name the context, `client` or
  `server`.

### Process bridge

Contexts are isolated: a service resolves in its own context only. The one
way for two contexts of a process to reach each other is the process bridge,
meant for an in-memory transport between a client and the integrated server
it hosts. The module that reserves `core.bridge` calls
`context.GetProcessBridge<TBridge>()` from registration on, in any context:
the first call creates the bridge with `new TBridge()`, and every later call,
in the main context or in any server context, gets that same object, which
outlives the integrated servers destroyed and created again. Asking for
another type throws `InvalidOperationException`. The loop threads of both
contexts use the bridge at the same time, so it must be thread-safe. When it
implements `IDisposable`, `Engine.Dispose` disposes it once every context has
stopped. Like every exclusive resource, `core.bridge` goes to one module per
distribution.

### Synchronization point

Code that runs on another thread, such as a library that has its own
threads, hands its result to the loop thread with
`context.Post(callback, state)`. The callback runs at the start of the next
frame; a callback posted while the synchronization point runs waits for the
frame after.

`context.SynchronizationContext` is the same queue for `await`. The core
makes it the current synchronization context while it calls the lifecycle
methods of the module and the callbacks it posted, so every `await` there
resumes on the loop thread:

```csharp
public void Initialize(ModuleContext context) => _loading = LoadAsync();

private async Task LoadAsync()
{
    byte[] data = await File.ReadAllBytesAsync(_path);
    // Here the code runs on the loop thread again, at the start of a frame.
}
```

An exception thrown by a posted callback or a continuation is charged to the
module that posted it. The callbacks of a disabled module are dropped.
Phase handlers do not use `async`.

### Jobs

No module creates threads. A module that has work to spread over the
processors schedules jobs with `context.Jobs`, and the worker threads of the
process run them. A job is a struct: scheduling copies it and allocates
nothing.

```csharp
public struct ScaleJob : IJobFor
{
    public NativeArray<float> Heights;
    public float Factor;

    public void Execute(int index) => Heights[index] *= Factor;
}

JobHandle scale = context.Jobs.ScheduleFor(new ScaleJob { Heights = _heights, Factor = 2 }, _heights.Length, batchSize: 256);
JobHandle sum = context.Jobs.Schedule(new SumJob { Heights = _heights, Total = _total }, dependsOn: scale);
sum.Complete();
```

- `IJob` runs once; `IJobFor` runs once per index of a range, in batches that
  run in parallel, each on its own copy of the struct. `Execute` is hot path
  code, checked by the engine analyzers. A job that runs rarely and cannot do
  without allocations calls a method marked `[AllocatingWork]`, with the reason.
- A job runs once the job it depends on is done. `Combine` makes one handle
  of several.
- `Complete` waits on the loop thread. While it waits, the loop thread runs
  ready tick jobs itself, starting with the one it waits for. `IsCompleted`
  tests without waiting, for a background job polled from frame to frame.
- `JobPriority.Tick`, the default, is for the work of the frame that runs.
  `JobPriority.Background` is for work that spans frames, such as generating
  chunks: tick jobs run first, and background jobs never take every worker
  thread when there are several.
- Jobs neither schedule nor wait for other jobs: they declare dependencies
  instead. Schedule and wait from the loop thread of the context.

The worker threads are shared by every context of the process, in one pool:
about one per processor, minus the loop threads the process can run, two for
a client that can host an integrated server and one otherwise
(`EngineOptions.WorkerCount`). Tick jobs of both contexts share one queue in
the order they are scheduled, without priority between contexts, and the
same goes for background jobs. Once the jobs
of a frame are stable, scheduling and waiting allocate nothing: the tests
measure it.

A job that throws fails. The jobs that depend on it, directly or not, do not
run. `Complete` does not throw: the exception is charged, at the next
synchronization point, to the module whose code is closest to the throw
point, under its error policy, as `JobFailedException`. A job that its waiter
must know failed catches the exception in `Execute` and records it in its
result.

Before a module is released, when its context stops or when its error policy
disables it, the core waits for its jobs. It schedules no more of them.

#### Declared accesses

A job that shares data with other jobs declares what it reads and writes. The
data is named by a `JobData`, which the module creates once per piece of data:

```csharp
_heightData = context.Jobs.CreateData("heights");
context.Jobs.ScheduleFor(job, length, 256, new JobAccess(reads: [_terrainData], writes: [_heightData]));
```

The job system runs a job that reads a piece of data after the earlier job
that writes it, and a job that writes it after the earlier jobs that read or
write it. Jobs that only read the same data run together.

In development mode (`EngineOptions.DevelopmentMode`), the code that owns the
data calls `CheckRead` or `CheckWrite` where it reads or writes it. They throw
`JobAccessException`, with the names of the job, its module, and the data,
when a job touches data it did not declare, or declares as read only data it
writes, and when a loop thread touches data that an unfinished job writes, or
writes data that an unfinished job reads. Outside development mode, they
return at once.

Code that runs on the loop thread can declare its accesses too, such as a
system of the simulation tick. The module declares them once, then runs the
code inside the declaration:

```csharp
_access = context.Jobs.DeclareLoopAccess("tick system 'example.farm.growth'", reads: [_terrainData], writes: [_heightData]);

using (_access.Enter())
{
    Grow();
}
```

In development mode, inside the scope, `CheckRead` and `CheckWrite` on that
thread throw `JobAccessException` for data that the declaration does not
name, or names as read only and that is written, and scheduling a job that
declares data outside the declaration throws too. Scopes nest. Outside
development mode, `Enter` does nothing.

Data that one job prepares for the loop thread, such as a chunk generated in
the background, needs no declaration: the job works on its own copy, and the
loop thread applies the result once `IsCompleted` is true, or the job posts it
to the synchronization point.

### Profiler

The profiler measures, for each context, module, phase, and job, the time
spent on the thread that ran the code, the managed memory it allocated, and
the pauses of the garbage collector during it. Turn it on with
`EngineOptions.Profiling`, or at any time with `Engine.Profiler.Enabled`.

| Kind | What it measures |
| --- | --- |
| `Phase` | A whole phase, or the start of the frame, every module included. |
| `Handler` | The handlers of one module in one phase. |
| `Synchronization` | The callbacks of one module at the synchronization point. |
| `Job` | The batches of one job type of one module. |
| `Scope` | A scope that a module measures itself. |

A module measures its own scopes, such as each of its systems, with a marker
it creates once:

```csharp
_growth = context.Profiler.CreateMarker("Crop growth");

using (_growth.Begin())
{
    GrowCrops();
}
```

`Engine.Profiler.Snapshot()` returns the measures since the last `Reset()`, as
`ProfileEntry` records; `FormatReport()` formats them as a table. A disabled
profiler costs one test per measured scope. An enabled one allocates nothing.
Measures include the scopes nested in them; a pause of the garbage collector
counts for every scope it falls in.

A module reads the profiler of the process through `context.Profiler`:
`Enabled` turns it on and off, `Snapshot()`, `FormatReport()`, and `Reset()`
work as on `Engine.Profiler`. Every module may do so, since the measures
change nothing in the game; turning the profiler on or resetting it applies
to the whole process. A debug tool such as [nDebug](../nDebug/README.md)
shows the measures this way. The executable of a game turns the profiler on
from start-up with the launch option `--profile`, in every build.

### Low-level foundations

The core provides the low-level types that several modules use. Their
methods that hot path code calls are marked `[HotPath]` and allocate nothing.

| Type | Use |
| --- | --- |
| `NativeArray<T>` | A fixed-length array of unmanaged values outside the managed heap, for large data such as the cells of a grid. Dispose it when it is no longer used. |
| `ObjectPool<T>` | Objects kept to be used again instead of allocated, with a fixed capacity. It is not thread-safe. |
| `BitSet` | A set of small integers, one bit per value, such as the members of a tag: membership, union, intersection, and enumeration without allocating. |
| `IntMath` | Division rounded down or up, and a remainder that is never negative, for grid coordinates and batch counts. |
| `WorldPosition` | A position with the same precision everywhere in the world: whole chunk coordinates on 32 bits, and a position in the chunk of 32 blocks, in single precision. `RelativeTo` gives the offset between two positions, exact near the origin it is given. |
| `WorldTransform` | A position, a rotation, and a scale. `Combine` places a transform given relative to it, such as a child entity; `TransformPoint` and `InverseTransformPoint` convert points; `ToMatrix` gives a matrix relative to an origin, such as the camera. |

### Discovery checks

First, `AssemblyModuleSource` checks the SHA-256 of each file of `lib/` that
the distribution records, symbol files included, and lets modules load only
the assemblies (`.dll`) among them, contract assemblies included. Then,
for each module of the distribution, it finds its assembly in `system/` or
`game/` (the file name is compared without case), checks its SHA-256 against
the hash that the distribution records, and reads `nobara/module.pb` from its
metadata without loading it. The core then checks,
on each side the process may host (both for a client, which may host an
integrated server; the server for a dedicated server):

- the manifest matches the distribution: identifier, version, format;
- every required dependency is present and runs on the sides of its
  dependent;
- every present dependency, optional or not, is in its version range;
- no dependency cycle, optional dependencies included;
- no platform module depends on a game module;
- no two active modules conflict or reserve the same exclusive resource;
- every base module has an active backend on the sides where it requires one.

Every problem is reported at once in a `ModuleCompositionException`, whose
messages name the module and the cause. A dedicated server does not load
modules that only run on the client.

### Presentation of the modules

A module may declare in [`<About>`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/module-nobara.md#about)
of its `module.nobara` what a list of modules shows. `ModuleInfo.About` gives
the texts and the links, with an empty string for each one that the module
leaves out. `ReadLogo` and `ReadBanner` give the bytes of the PNG images, or
`null` when the module does not have the image: the default image is up to the
screen.

```csharp
// Run by context.Jobs: the logos are read from disk.
private sealed class ReadLogos(IReadOnlyList<ModuleInfo> modules, byte[]?[] logos) : IJobFor
{
    public void Execute(int index) => logos[index] = modules[index].ReadLogo();
}
```

`ProcessModules` holds the modules of both sides in a client, and those that
were disabled after an error. The core neither decodes nor keeps the images:
each call asks the module source again, which reads the file of the module
without running its code. Call them once per screen, from a job.

`AssemblyModuleSource.ReadManifestResource` reads the same images from the bytes
of an assembly that is not part of the distribution, or that was refused.

### Configuration keys

The keys of the modules of this repository are listed in [the configuration
keys reference](https://github.com/NobaraEngine/docs/blob/main/reference/configuration-keys.md).

A module declares its keys in `<Settings>` of its `module.nobara`, and reads
them with `context.Settings`, typed: `GetBool`, `GetInt`, `GetFloat`,
`GetString`, and `GetEnum`. It reads its own keys and those of its declared
dependencies, on the side of its context; any other key throws
`SettingException`, whose `Failure` says why.

```csharp
public void Initialize(ModuleContext context)
{
    _viewRadius = context.Settings.GetInt("voxel.viewRadius");
}
```

The value of a key comes from, in this order:

1. the settings file of the player, for a `user` key that the distribution
   does not lock;
2. the distribution: `<Default>`, `<Lock>`, or `<Set>` in `engine.nobara`;
3. the default the key declares.

The settings file is `config/settings.xml` in the data folders: the user data
of the operating system on a client, the folder of the server on a dedicated
server. It is plain XML that a player or a host can edit:

```xml
<Settings>
  <Setting key="voxel.viewRadius" value="192" />
</Settings>
```

The core reads it once, when the engine loads, before any context starts.
A value of the wrong type or out of bounds, an unknown key, a `distribution`
key, and any other element are ignored with a warning, and the key keeps its
default. A key that the distribution locks ignores the file. A file that
cannot be read gives every key its default.

`Set` gives a `user` key a value chosen by the player, `Reset` gives it its
default back, and `Save` writes the file. Only the values the player chose
are written, so a later default of the distribution applies to the other
keys. `Set` refuses a `distribution` key, a locked key, and a value out of
bounds. Every context of the process sees the same values.

A module learns that values changed with `Subscribe`. The handler receives
the key, on the loop thread of the context, at the start of the next frame,
for each `Set` or `Reset` that gives another value to a key the module can
read, whatever module or context made it. Disposing the returned
`SettingSubscription` removes the handler; the core removes it when the
module stops or is disabled.

```csharp
_changes = context.Settings.Subscribe(key =>
{
    if (key == "voxel.viewRadius")
    {
        _viewRadius = context.Settings.GetInt(key);
    }
});
```

A duplicate key, an invalid default, and an invalid value of the
distribution are refused when the engine loads, with a
`ModuleCompositionException` of kind `InvalidConfiguration`.

### Module configuration

A module that needs structured configuration receives the
`<ModuleConfig module="...">` block of `engine.nobara` that targets it as
`context.ModuleConfig`, a `GenericElement`: the element, its attributes, its
children, their typed values, and their positions in the file. The module
checks the block itself and names the position of an error with
`GenericElement.Source`. Without a block, `ModuleConfig` is `null`.

### Loading resources

The core reads the resources of every loaded module once per process, when
the engine loads and before any module code runs: `nobara/resources.pb` and
`nobara/schemas.pb` from the assembly of each module. It refuses, with a
`ResourceLoadException` that lists every problem:

- two modules that define the same object without `override`;
- a resource whose type no loaded schema defines;
- an override whose target is missing, or a query that selects nothing,
  unless the override is `optional="true"`;
- a tag member that is not defined, unless it is optional, and tags that
  contain each other;
- a qualified free property whose short name no module of the distribution
  has. A module that this process does not load, such as a client module on a
  dedicated server, counts as a module of the distribution.

Overrides of a resource apply in increasing `priority`, then in load order of
their modules, then by module name. Each applies to the result of the ones
before. Simple fields replace the values of the target. A query selects
among the elements under its scope, depth first: the first match, the match
at `index`, or every match. It runs its nested queries in each selected
element, then its operations. The elements that an operation inserts are
fields of the parent of the selected element, or of the selected element for
`<Add>`, whose `index` is a position among the values of the same field. An
element of a field that holds one value replaces that value. The free
properties of an override replace those of the same name, or are added. The
content hash of a resource combines the hash it was compiled with and the
hashes of its overrides.

A tag is the union of the members that every module contributes; a member is
required when one contribution requires it. Its overrides apply like those of
a resource, on its `<Member>` elements. Nested tags are then expanded.

The module whose schemas define a resource type registers its decoder during
registration. The core decodes every resource of the type before that module
initializes, once per process, and every context shares the decoded objects:

```csharp
public void Register(ModuleContext context)
{
    context.Resources.RegisterDecoder("block", data => new BlockType(data.ObjectId, Block.Parser.ParseFrom(data.Content.Span)));
}
```

From initialization on, a module reads the resources of the types defined by
itself and by its declared dependencies: `GetAll<T>`, `Get<T>`, `TryGet<T>`
for decoded objects, `GetData` and `Find` for the loaded resources, `GetTags`
and `TryGetTag` for tags, and `OpenFile` for the binary files that a
resource names. A decoder that throws follows the error policy of its
module.

`GetContentHashes` is the exception to that rule: from initialization on, any
module gets the object identifier, the defining module, and the content hash
of every loaded resource, in definition order, whatever its type. It exposes
neither the content nor the decoded objects, and serves to tell whether two
processes load the same resources, overrides included. After a reload, it
describes the new resources.

A field of a schema marked `(nobara.generic)`, such as a component, is a
`bytes` field that holds an element in the generic representation.
`GenericElement.Parse` reads it, with the positions of its values in the
`.nof` file:

```csharp
foreach (ByteString component in item.Component)
{
    GenericElement element = GenericElement.Parse(component.Span);
}
```

`context.Distribution.Modules` lists every module that the distribution
declares, whether it is active in the context or not: a module of the other
side, one that the target disables, and one disabled after an error are
listed, although the first two are not installed. A qualified free property
may likewise name the short name of a module that the target does not
install. A module that applies
the rule of optional components uses it to tell a module that is declared but
inactive, whose data is ignored, from a name that no module has.

A module declares each free property it reads, with its type, during
registration:

```csharp
_weight = context.Resources.DeclareProperty("Weight", PropertyType.Float);
```

Once every module is registered, the core checks that the modules that read
a property agree on its type, and that every value has it. Otherwise the
context stops with a `ResourceLoadException`. `FreeProperty.TryGetFloat` and
its siblings read the property qualified by the short name of the module
first, such as `Motion.Weight`, then the plain property; `false` means the
resource does not have it and the module applies its own default.

The distribution can protect namespaces (`<ProtectedNamespaces>` of
`project.nobara`, `context.Resources.ProtectedNamespaces`). The protection
applies to modules loaded dynamically, such as mods; the modules of the
distribution are not concerned.

### Reloading resources

In development mode (`EngineOptions.DevelopmentMode`), a development tool
replaces the compiled resources of a loaded module with
`Engine.ReloadResources`, from any thread. The development builds of the
command-line tool do it when a `.nof` file, or a file it references,
changes (see [the hot reload page](../../tools/Nobara.HotReload/README.md)).
The overload that takes files also replaces binary files of the module, by
path relative to its resources folder: from the same synchronization point
on, `ModuleResources.OpenFile` reads them instead of those of the assembly.

At the synchronization point of its next frame, each context takes the new
resources: the core reads them with those of the other modules, applies the
overrides and resolves the tags again, checks the free properties, then hands
each changed type to the module that defines it, on the loop thread, through
the handler that the module registered:

```csharp
public void Register(ModuleContext context)
{
    context.Resources.RegisterDecoder("block", data => new BlockType(data));
    context.Resources.RegisterReloadHandler("block", reload =>
    {
        foreach (ResourceData added in reload.Added)
        {
            reload.Refuse(added.ObjectId, "a new block needs a restart of the context");
        }

        RebuildTables(context.Resources.GetAll<BlockType>("block"));
    });
}
```

`ResourceReload` lists the resources added, changed (content, content hash,
or free properties), and removed, and the tags of the registry that changed.
When the handler runs, `GetAll`, `Get`, and the other reads already return
the new resources. The core logs each change that the handler refuses, and
each changed type without a handler, as warnings. Resources that cannot be
used together, such as an override whose target disappeared, are refused
with an error, and the context keeps the previous ones.

### Services

A module publishes a service under a type, usually an interface, during
registration. From initialization on, it resolves its own services and those
of its declared dependencies:

| Situation | `Resolve` | `TryResolve` |
| --- | --- | --- |
| Published by the module or a declared dependency | The instance | `true` |
| Published by a module that is not a declared dependency | Throws `ServiceResolutionException` | Throws |
| Defined by an inactive optional dependency | Throws | `false` |
| Published by nobody | Throws | `false` |

Each context has its own registry; contexts share no service.

### Error policies

The core intercepts every exception that a module throws when the core calls
it: in a lifecycle step, in a phase handler, in a posted callback, or in a
job. The exception is charged to the module whose code is closest to the
throw point in the stack trace: the called module, or a module whose service
it called. The policy of that module applies:

| Policy | Effect |
| --- | --- |
| `Stop` | The emergency hooks run, a crash report is written to `logs/`, the modules that started are stopped and released, and `EngineStopException` names the module and the step. |
| `Disable` | The module and every module that requires it are stopped, released, their services withdrawn, and their phase handlers removed. Modules that optionally depend on them receive `OnDependencyDisabled` and continue. In the loop, the frame goes on. |
| `Log` | The exception is logged and the module continues. |

The distribution chooses the policy of each module, with `Stop` by default.
Required modules and platform modules always use `Stop`. A cascade that would
disable a module whose policy is `Stop` stops the context instead.

Some errors leave the state of the context unknown: `OutOfMemoryException`,
`InsufficientExecutionStackException`, and `CorruptedStateException`, which a
module throws when it finds the state of its context broken. They stop the
context whatever the policy of the module, after the emergency hooks and the
crash report, also when a job or another exception wraps them. A stack
overflow, an access violation, and `Environment.FailFast` cannot be caught by
.NET: they end the process without hooks nor crash report.

Exceptions thrown during steps 6 and 7, and by emergency hooks, are logged.

A module that calls code of other modules itself, such as the systems of the
simulation tick, catches their exceptions and hands each one to
`ModuleContext.ReportFault` on the context of the module it called, then goes
on. The exception is charged as above, without counting the method that
caught it, and the policy applies before the call returns: `Stop` throws
`EngineStopException`, which the caller lets through.

### States

The module that owns the states of the application calls
`ModuleContext.VerifyStates` with every state registered in code. The core
compares them with the states that the active modules of the context declare
on its side, and throws `StateMismatchException` on any difference.
`context.Distribution.GetInitialState(side)` gives the initial state that
`<States>` of `engine.nobara` declares for a side, or `null`. The module that
does this in a game is [nContext](../nContext/README.md).

## Events

None.

## Configuration

<!-- nobara:generated:begin configuration -->
None.
<!-- nobara:generated:end -->

`EngineOptions.MinimumLogLevel`, `LogToConsole`, and `LogToFile` set the
logging of the process; `TimeProvider`, `FramePacing`, and `MaxFrameTime` set
the loop; `WorkerCount` sets the number of worker threads; `DevelopmentMode`
turns on development mode, its checks and the reloading of resources, and
modules read it with `ModuleContext.DevelopmentMode` to turn on their own
development tools;
`Profiling` turns on the profiler at start-up; `OnLoaded` runs code once the
engine is loaded.

## Resources

The core reads the compiled formats, whose definitions are in
[the resource compiler](../../tools/Nobara.ResourceCompiler/README.md#compiled-formats):

- `nobara/module.pb`, the module manifest, from the assembly of each module;
- `nobara/logo.png` and `nobara/banner.png`, the images of the modules that have
  them, as they are;
- `nobara/resources.pb`, `nobara/schemas.pb`, and `nobara/files/`, the
  resources, schemas, and binary files of each module;
- `nobara/distribution.pb`, the distribution manifest, from the entry
  assembly of the game.

It provides no resource type.

## Constraints

- Lifecycle methods and phase handlers run on the thread that calls `Start`,
  `RunFrame`, and `Stop`: the loop thread of the context. The core runs the
  server context of an integrated server on a second loop thread of its own.
  `ModuleContext` and the service registry are not thread-safe, except
  `Post`, `SynchronizationContext`, and `RequestStop`; loggers and sinks are.
- A frame allocates no managed memory once the subscriptions are stable: the
  tests measure it. The dispatch to handlers is not marked `[HotPath]`, so that
  a handler of a phase that is not fixed does not have to follow the hot path
  rules. With `FramePacing.Tick`, the wait between frames reuses one timer.
- A frame does not run inside another frame, and a context does not stop
  during a frame: a module calls `RequestStop` instead.
- Assemblies are loaded once per process, in a load context named `Nobara
  modules` that shares the core and every assembly of the default context.
- No mutable static state: two contexts of one process each have their own
  instance of every module. The engine analyzers check the core and the
  modules. What the contexts of a process share goes through the
  [process bridge](#process-bridge).
- A message logged with an interpolated string at a disabled level is neither
  formatted nor allocated.
- Jobs run on the worker threads, and on a loop thread that waits for them.
  `JobHandle`, `JobData`, and the profiler can be used from any thread;
  `ModuleJobs` from the loop thread of its context only.
- Scheduling and waiting for jobs, measuring a scope, and the hot path methods
  of the low-level foundations allocate nothing once warm: the tests measure
  it. The bookkeeping of the job system grows when more jobs are in flight than
  ever before, and never shrinks.

## Known limitations

- The levers on the tick and on contexts do not check that they are used
  from the loop thread.
- The worker threads are shared by the contexts of a process first come,
  first served: no share is kept for the tick of a server context. Measured
  with both contexts loaded at 30 ticks per second, each tick stays within
  its budget; the share will be measured again with a full game.
- Stopping the main context, or disposing the engine, waits for the
  integrated server without a time limit: a module of the server context
  that blocks in step 6, or that intercepts the stop request and never stops
  its context, holds the stop of the client. A second Ctrl+C still ends the
  process.
- `IntegratedServerState` is `Stopping` only after a destruction is asked; a
  server context that stops by itself or on an error goes from `Running` to
  `None` once its steps 6 and 7 are done.
- The pool does not change size when an integrated server is created or
  destroyed: a client that can host one keeps one worker fewer even without
  it.
- `Complete` does not tell its caller that a job failed; the error policy of
  the module applies at the next synchronization point. A job that depends on
  a job that already failed when it is scheduled runs.
- Jobs cannot be canceled: the core waits for them before it releases their
  module.
- A job canceled because a job it depends on failed is done without running,
  and nothing tells the module that scheduled it, even when the failed job
  belongs to another module.
- The job system does not check that a module schedules and waits from the
  loop thread of its context; it only refuses calls from inside a job. In
  development mode, any thread that does not run a job is checked as a loop
  thread.
- Accesses are checked only where the code that owns the data calls
  `CheckRead` or `CheckWrite`. `NativeArray<T>` does not check them by itself.
- One lock protects the bookkeeping of the job system, and every completion
  wakes every waiting thread. Very small jobs pay for it: make batches large
  enough.
- The profiler measures elapsed time on the thread that ran the code, not the
  processor time of that thread. It keeps totals since the last reset, not a
  history per frame.
- The low-level foundations hold only what several modules need now: no
  vector math, no growable unmanaged list.
- No module is loaded dynamically yet, so the protected namespaces never
  refuse anything.
- A query selects the elements under the content of its target, never the
  content itself: a field of the content changes with a simple field of the
  override. A field in the generic representation, such as a component, is a
  single value for queries.
- Resources and tags stay loaded when the module that defines them is
  disabled; only its decoders and free properties are withdrawn.
- Free properties that no module reads are not reported.
- The settings file is written only by `Save`, and a change of the file
  while the game runs is not read.
- `Save` writes the keys of the modules that the process loads: a value that
  the file holds for a module absent from the process, such as a client key
  in a server folder, is lost.
- `ProcessModules` leaves out the modules that the target disables, whose
  assemblies are not installed, and, in a dedicated server, those that only run
  on the client.
- The static loading mode is an interface only: no implementation of
  `IModuleSource` loads modules compiled into the executable.
- The core checks the files of `lib/` that the distribution records; a
  native library that a managed library of `lib/` loads itself is checked
  only when the build recorded it.
- A reload replaces the resources of whole modules: schemas and code are not
  reloaded, and binary files only when the tool gives them. A context that a reload finds in the middle of a
  frame takes it at its next frame; contexts created later start from the
  reloaded resources.
- An exception is charged to a module from the stack trace. A method that the
  JIT inlined into its caller is charged to the caller, and an assembly that
  holds several modules is charged to the called module.
- The `Log` policy leaves a module that threw during registration or
  initialization active, whatever state it is in.
- The folder of a module (`system/` or `game/`) is not compared with its
  level.
- Publications and emergency hooks cannot be withdrawn by the module that
  made them; the core withdraws them when it disables the module.
