# Save a world from a game module

This guide opens, saves, copies, and closes the world of the server of a
fictional farming game. The code excerpts come from
`src/nSave/Nobara.Save.Tests/Samples/FarmWorld.cs`, which the tests of nSave
compile and run.

Prerequisites:

- a server module with a dependency on `nobara.save` and `nobara.context`;
- a storage backend in the distribution, such as `nobara.save.disk`;
- the components worth saving marked: see [Make a component
  persistent](make-a-component-persistent.md).

nSave never decides when to save: the game does, through `IWorldSaves`. The one
exception is a dedicated server asked to stop from outside, which saves its
world a last time.

## 1. Choose the world of the session

A world is open for the length of a [world
session](../explanation/glossary.md#world-session). Choose it, then start the
session:

```csharp
public void Open(string name)
{
    if (_backends.Active.WorldExists(name)) _saves.OpenInNextSession(name);
    else _saves.CreateInNextSession(name);
    _sessions.Start();
}
```

The world opens as a loading task of the session. When it cannot be opened,
the session is canceled, the world stays as it is, and
`WorldSession.Failure` holds a `StorageException`: show its message to the
player. `IWorldSaves.Current` gives the open world, with its name and its UUID.

## 2. Save when the game sees fit

Ask for a [save point](../explanation/glossary.md#save-point), for example when
every player sleeps:

```csharp
public async Task<bool> Save()
{
    SavePointResult point = await _saves.RequestPoint();
    if (!point.Succeeded) context.Logger.Error($"The farm is not saved: {point.Message}");
    return point.Succeeded;
}
```

The point is the world at one tick. The simulation freezes while what changed
since the last point is copied, then goes on while it is written. The task never
fails: `SavePointResult.Succeeded` tells whether the point is committed.
`Failure` names the reason, such as `OutOfSpace`. The last point is then
intact, and the next one writes everything that this one did not.

Requests made while a point is written are served together by the next one:
calling `Save` twice costs at most one more point. The result also gives the
duration of the freeze and the bytes written, to watch them over time.

## 3. Close the world

Ending the session closes the world without saving it: what changed since the
last point is lost. To keep it, ask for a point first; the end of the session
waits for it:

```csharp
public void Close()
{
    _ = _saves.RequestPoint();
    _sessions.End();
}
```

When a dedicated server is asked to stop from outside, such as by Ctrl+C, nSave
does this by itself. A distribution turns it off with `save.saveOnStop`. The
server of a solo game does not: its module decides, by asking for a point in a
`SessionEnding` handler, which runs before nSave closes the world.

## 4. Keep a copy

Duplicating a world copies its last point under another name:

```csharp
public async Task Backup(string copy)
{
    if (await Save()) await _saves.Duplicate(_saves.Current!.Name, copy, new DuplicateWorldOptions { KeepId = true });
}
```

A copy that players will play on separately receives a new UUID, the default: a
client that keeps data per world must not mix the two. A backup that replaces
the world later keeps the UUID, with `KeepId`. `Duplicate` fails with a
`StorageException` when the name is taken, and leaves no world half copied.

## What does not load yet

nSave opens a world with its clocks and the participants of the world and of its
dimensions. It does not load chunks, entities, or players yet: saving a world
that was opened again replaces the records of the chunks and players that the
new session changed. Keep a copy of a world that matters before you open it
again.

## Go further

- Save the data of your module that is not in components: [Write a save
  participant](write-a-save-participant.md).
- What a point captures, and what it does not yet: [the nSave module
  sheet](../../src/nSave/README.md#save-points).
