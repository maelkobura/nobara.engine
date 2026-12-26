# Show the state of a module in a debug window

This guide adds a debug window to a module, so that a developer sees what the
module does while the game runs: counters, lists, buttons that trigger an
action. The window is drawn by [nDebug](../../src/nDebug/README.md) with Dear
ImGui.

Prerequisites:

- a client module, built with `Nobara.Sdk`;
- a distribution that holds nDebug, run in development mode, or whose key
  `debug.tools` is `always`.

## Choose the dependency

A window for developers only is extra code: the module should still run in a
distribution without nDebug. Declare nDebug as an optional dependency of the
module, with `optional="true"` in its `module.nobara`.

A module that cannot run without its windows, such as the menus of a game
before its own user interface exists, declares a required dependency instead.

## Isolate the debug code

With an optional dependency, the types of nDebug and of Dear ImGui may be
absent at run time. Keep every use of them in one class marked
`[UsesOptionalDependency("nobara.debug")]`, and create that class only when
`context.IsModuleActive("nobara.debug")` is true. The engine analyzers refuse
a use of these types outside such a class.

## Register the window

In the isolation class, resolve `IDebugUi` and call `AddWindow` with the
module context, a title, and the content: an `IDebugWindow` whose `Draw`
calls Dear ImGui, written as a private class nested in the isolation class.
The isolation class itself does not implement `IDebugWindow`: the code of the
module that creates it is compiled even when nDebug is absent, and the
runtime would then load the interface of the class. Keep the handle that
`AddWindow` returns, and dispose it when the module stops. A window of kind `Tool` shows while the debug tools are open: press F1,
then pick the window in the `Windows` menu.

The code of both steps is in [the module sheet of
nDebug](../../src/nDebug/README.md#add-a-debug-window-to-a-module).

## Look at the generation of a world

nWorld has a window of its own, `Generation`, to write a
[generator](write-a-generator.md) or to find out why chunks come late. The
server generates and the client shows: the window needs nNetwork, and a server
in development mode. While it is open, it asks the server for what it shows,
and closing it stops everything on the server within 3 seconds.

- **The map** shows the biomes, or one axis of the selector, from above or in a
  vertical cut along X. The pointer gives the block, and its biome or its value.
  `Scale` goes from 1 to 256 blocks for each point. The map is what the selector
  chooses, not what a stage or the game changed afterward.
- **The structures** are drawn over it, up to 32 blocks for each point: the
  whole in red, its pieces in orange. They are plans: their chunks need not exist.
- **The chunks** around the middle are drawn over it too: gray for one that
  waits, from yellow to green stage after stage, white in memory, red for a
  failure.
- **Dimension** gives the biome and the value of each axis where the player is,
  and the number of [proto-chunks](../explanation/glossary.md#proto-chunk) kept.
- **Stages** gives the time of each stage. Turn the profiler of the server on
  first, in the `Profiler` window of a solo game. The chunks generated again to be
  checked count too.
- **Generate a chunk again** generates one twice, apart, and tells whether the
  results are the same, or which stage differs first. The world does not change.

The seed never leaves the server.

## Check the result

Start the game in development mode, press F1, and open the window. Open the
`Profiler` window too: the row `Debug window <title>` of the module gives the
time its window takes at each frame.
