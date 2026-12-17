// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;

namespace Nobara.Save.Disk.Tests;

/// <summary>
/// Commits over several files: a crash after every step of a commit, a
/// failing medium, a damaged journal, and replaying it twice. The world
/// opened again is always the one of the last committed batch.
/// </summary>
public sealed class JournalTests : IDisposable
{
    private static readonly StorageGroup World = StorageGroup.Named("world");
    private static readonly StorageGroup Region = StorageGroup.Indexed("dimensions/overworld/terrain/0.0.0", 512);
    private static readonly StorageGroup Player = StorageGroup.Named("players/7d2c4f9e-2b1a-4c3d-9e8f-0a1b2c3d4e5f");

    private static readonly StorageKey[] Keys =
    [
        StorageKey.Named(World, "a"),
        StorageKey.Named(World, "b"),
        StorageKey.Indexed(Region, 3),
        StorageKey.Indexed(Region, 4),
        StorageKey.Indexed(Region, 5),
        StorageKey.Named(Player, "entity"),
    ];

    /// <summary>State A, committed first: two files, the region new.</summary>
    private static readonly byte[]?[] StateA = [Blob(1, 700), null, Blob(2, 1500), Blob(3, 40), null, null];

    /// <summary>State B, committed over A: a replaced blob, a new one, a deleted one, and a new file.</summary>
    private static readonly byte[]?[] StateB = [Blob(10, 900), Blob(11, 30), null, Blob(3, 40), Blob(12, 2600), Blob(13, 300)];

    /// <summary>State C, committed over B.</summary>
    private static readonly byte[]?[] StateC = [Blob(20, 50), Blob(11, 30), Blob(21, 800), null, Blob(12, 2600), Blob(22, 64)];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-save-journal-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void CommitsOverSeveralFilesAndLaysOutTheFolder()
    {
        using (IStorageWorld world = Backend().CreateWorld("W"))
        {
            Commit(world, StateA);
            Commit(world, StateB);
            Assert.Equal(StateB, Snapshot(world));
        }

        string folder = Path.Combine(_root, "W");
        Assert.True(File.Exists(Path.Combine(folder, "world.nbw")));
        Assert.True(File.Exists(Path.Combine(folder, "dimensions", "overworld", "terrain", "0.0.0.nbr")));
        Assert.True(File.Exists(Path.Combine(folder, "players", "7d2c4f9e-2b1a-4c3d-9e8f-0a1b2c3d4e5f.nbw")));
        Assert.Equal(0, new FileInfo(Path.Combine(folder, "journal.nbj")).Length);
        Assert.True(File.Exists(Path.Combine(folder, "session.lock")));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));

        using IStorageWorld reopened = Backend().OpenWorld("W");
        Assert.Equal(StateB, Snapshot(reopened));
    }

    [Fact]
    public void OpensTheLastCommittedStateAfterACrashAtAnyStep()
    {
        List<CommitStep> steps = RecordSteps();
        int written = steps.IndexOf(CommitStep.JournalWritten);
        int committed = steps.IndexOf(CommitStep.JournalFlushed);
        Assert.True(written > 0 && committed == written + 1);
        Assert.Contains(CommitStep.FileRenamed, steps);
        Assert.Equal(CommitStep.JournalCleared, steps[^1]);

        for (int crash = 0; crash < steps.Count; crash++)
        {
            string name = $"Crash {crash}";
            CrashDuringB(name, crash);

            using IStorageWorld reopened = Backend().OpenWorld(name);
            // A crash between writing the journal and flushing it may leave
            // it on the medium or not: either state is right, never a mix.
            // Here the bytes written are never lost, so the commit lands; a
            // journal that did not reach the medium is a torn journal.
            byte[]?[] state = Snapshot(reopened);
            bool isA = StateA.SequenceEqual(state, BlobComparer.Instance);
            bool isB = StateB.SequenceEqual(state, BlobComparer.Instance);
            Assert.True(crash < written ? isA : crash >= committed ? isB : isA || isB, $"After a crash at step {crash} ({steps[crash]}), the world is not the one of the last commit.");
            Assert.Equal(isB, reopened.ListGroups().Contains(Player));
            Assert.Empty(Directory.GetFiles(Path.Combine(_root, name), "*.tmp", SearchOption.AllDirectories));
            Assert.Equal(0, new FileInfo(Path.Combine(_root, name, "journal.nbj")).Length);

            // The map of free segments is sound: the next commit lands.
            Commit(reopened, StateC);
            Assert.Equal(StateC, Snapshot(reopened));
        }
    }

    [Fact]
    public void WritesNoRootBeforeTheBatchIsCommitted()
    {
        string folder = Path.Combine(_root, "W");
        string[] files = [Path.Combine(folder, "world.nbw"), Path.Combine(folder, "dimensions", "overworld", "terrain", "0.0.0.nbr")];
        var crash = new Crash();
        IStorageWorld world = Backend(crash.At).CreateWorld("W");
        Commit(world, StateA);
        byte[][] before = files.Select(ReadHeader).ToArray();

        crash.Arm(CommitStep.JournalFlushed);
        Assert.Throws<SimulatedCrashException>(() => Commit(world, StateB));

        Assert.Equal(before, files.Select(ReadHeader).ToArray());
        world.Dispose();
    }

    [Fact]
    public void IgnoresAJournalTornAnywhere()
    {
        CrashDuringB("W", RecordSteps().IndexOf(CommitStep.JournalFlushed));
        string folder = Path.Combine(_root, "W");
        string copy = Path.Combine(_root, "copy");
        CopyFolder(folder, copy);
        byte[] journal = File.ReadAllBytes(Path.Combine(folder, "journal.nbj"));
        Assert.NotEmpty(journal);

        for (int length = 0; length < journal.Length; length++)
        {
            Directory.Delete(folder, recursive: true);
            CopyFolder(copy, folder);
            File.WriteAllBytes(Path.Combine(folder, "journal.nbj"), journal[..length]);

            using IStorageWorld reopened = Backend().OpenWorld("W");
            Assert.True(StateA.SequenceEqual(Snapshot(reopened), BlobComparer.Instance), $"A journal cut at {length} of {journal.Length} bytes is not ignored.");
            Assert.DoesNotContain(Player, reopened.ListGroups());
        }
    }

    [Fact]
    public void ReplaysAJournalTwiceToTheSameState()
    {
        CrashDuringB("W", RecordSteps().IndexOf(CommitStep.JournalFlushed));
        string journalPath = Path.Combine(_root, "W", "journal.nbj");
        byte[] journal = File.ReadAllBytes(journalPath);

        using (IStorageWorld first = Backend().OpenWorld("W"))
        {
            Assert.Equal(StateB, Snapshot(first));
        }

        File.WriteAllBytes(journalPath, journal);
        using (IStorageWorld second = Backend().OpenWorld("W"))
        {
            Assert.Equal(StateB, Snapshot(second));
            Commit(second, StateC);
        }

        // A journal older than the files names roots that later commits
        // replaced: replaying it changes nothing.
        File.WriteAllBytes(journalPath, journal);
        using IStorageWorld third = Backend().OpenWorld("W");
        Assert.Equal(StateC, Snapshot(third));
    }

    [Fact]
    public void CommitsTwoBatchesInARow()
    {
        using (IStorageWorld world = Backend().CreateWorld("W"))
        {
            Commit(world, StateA);
            Commit(world, StateB);
            Commit(world, StateC);
        }

        using IStorageWorld reopened = Backend().OpenWorld("W");
        Assert.Equal(StateC, Snapshot(reopened));
    }

    [Fact]
    public void DeletesANewFileThatNoCommitPublished()
    {
        using (IStorageWorld world = Backend().CreateWorld("W"))
        {
            Commit(world, StateA);
            IStorageBatch batch = world.OpenBatch();
            batch.Write(StorageKey.Named(Player, "entity"), Blob(13, 300));
            Assert.Single(Directory.GetFiles(Path.Combine(_root, "W"), "*.tmp", SearchOption.AllDirectories));
            batch.Abandon();
        }

        using IStorageWorld reopened = Backend().OpenWorld("W");
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "W"), "*.tmp", SearchOption.AllDirectories));
        Assert.DoesNotContain(Player, reopened.ListGroups());
        Assert.Equal(StateA, Snapshot(reopened));
    }

    [Fact]
    public void KeepsTheCommittedDataWhenTheMediumFailsBetweenTwoFiles()
    {
        var crash = new Crash();
        using IStorageWorld world = Backend(crash.At).CreateWorld("W");
        Commit(world, StateA);

        crash.Fail(CommitStep.FilePrepared, occurrence: 1);
        IStorageBatch batch = world.OpenBatch();
        Write(batch, StateB);
        Assert.Equal(StorageFailure.IOError, Assert.Throws<StorageException>(batch.Commit).Reason);
        Assert.False(batch.IsOpen);
        Assert.Equal(StorageFailure.IOError, batch.Failure);

        Assert.Equal(StateA, Snapshot(world));
        Commit(world, StateC);
        Assert.Equal(StateC, Snapshot(world));
    }

    [Fact]
    public void DropsTheBatchWhenTheJournalCannotBeWritten()
    {
        var crash = new Crash();
        using (IStorageWorld world = Backend(crash.At).CreateWorld("W"))
        {
            Commit(world, StateA);

            crash.Fail(CommitStep.JournalWritten);
            IStorageBatch batch = world.OpenBatch();
            Write(batch, StateB);
            Assert.Equal(StorageFailure.IOError, Assert.Throws<StorageException>(batch.Commit).Reason);

            Assert.Equal(0, new FileInfo(Path.Combine(_root, "W", "journal.nbj")).Length);
            Assert.Equal(StateA, Snapshot(world));
            Commit(world, StateC);
        }

        using IStorageWorld reopened = Backend().OpenWorld("W");
        Assert.Equal(StateC, Snapshot(reopened));
    }

    [Fact]
    public void CompletesACommitThatFailedAfterTheJournalWhenTheWorldOpensAgain()
    {
        var crash = new Crash();
        using (IStorageWorld world = Backend(crash.At).CreateWorld("W"))
        {
            Commit(world, StateA);

            crash.Fail(CommitStep.RootWritten);
            IStorageBatch batch = world.OpenBatch();
            Write(batch, StateB);
            batch.Commit();
            Assert.False(batch.IsOpen);
            Assert.Equal(StorageFailure.None, batch.Failure);

            // The files disagree with what the world holds: it refuses
            // everything until it is opened again.
            Assert.Equal(StorageReadStatus.Failed, world.Read(Keys[0], new ArrayBufferWriter<byte>()).Status);
            Assert.Equal(StorageFailure.IOError, Assert.Throws<StorageException>(world.OpenBatch).Reason);
        }

        using IStorageWorld reopened = Backend().OpenWorld("W");
        Assert.Equal(StateB, Snapshot(reopened));
    }

    [Fact]
    public void RefusesAWorldThatAnotherBackendHasOpen()
    {
        DiskStorageBackend first = Backend();
        DiskStorageBackend second = Backend();
        IStorageWorld world = first.CreateWorld("W");

        Assert.Equal(StorageFailure.WorldLocked, Assert.Throws<StorageException>(() => second.OpenWorld("w")).Reason);
        Assert.Equal(StorageFailure.WorldLocked, Assert.Throws<StorageException>(() => second.DeleteWorld("W")).Reason);

        world.Dispose();
        using IStorageWorld again = second.OpenWorld("W");
        Assert.Equal("W", again.Name);
    }

    [Fact]
    public void TakesTheLockThatAProcessLeftBehind()
    {
        Backend().CreateWorld("W").Dispose();
        string lockPath = Path.Combine(_root, "W", "session.lock");
        Assert.True(File.Exists(lockPath));
        File.WriteAllText(lockPath, "process 4242 on a machine that crashed\n");

        Backend().OpenWorld("W").Dispose();

        // The file stays, and names the process that held it last.
        Assert.StartsWith($"process {Environment.ProcessId} on ", File.ReadAllText(lockPath), StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAJournalOfAnotherVersion()
    {
        Backend().CreateWorld("W").Dispose();
        byte[] journal = new byte[32];
        JournalFormat.Signature.CopyTo(journal);
        journal[8] = 2;
        File.WriteAllBytes(Path.Combine(_root, "W", "journal.nbj"), journal);

        Assert.Equal(StorageFailure.UnsupportedVersion, Assert.Throws<StorageException>(() => Backend().OpenWorld("W")).Reason);

        // The refusal released the lock.
        File.WriteAllBytes(Path.Combine(_root, "W", "journal.nbj"), []);
        Backend().OpenWorld("W").Dispose();
    }

    private static byte[] Blob(int seed, int length)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static void Commit(IStorageWorld world, byte[]?[] state)
    {
        using IStorageBatch batch = world.OpenBatch();
        Write(batch, state);
        batch.Commit();
    }

    private static void Write(IStorageBatch batch, byte[]?[] state)
    {
        for (int i = 0; i < Keys.Length; i++)
        {
            if (state[i] is { } blob)
            {
                batch.Write(Keys[i], blob);
            }
            else
            {
                batch.Delete(Keys[i]);
            }
        }
    }

    private static byte[]?[] Snapshot(IStorageWorld world)
    {
        var state = new byte[]?[Keys.Length];
        for (int i = 0; i < Keys.Length; i++)
        {
            var buffer = new ArrayBufferWriter<byte>();
            StorageRead read = world.Read(Keys[i], buffer);
            Assert.NotEqual(StorageReadStatus.Failed, read.Status);
            state[i] = read.Status == StorageReadStatus.Found ? buffer.WrittenSpan.ToArray() : null;
        }

        return state;
    }

    private static byte[] ReadHeader(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] header = new byte[ContainerFormat.HeaderLength];
        stream.ReadExactly(header);
        return header;
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private DiskStorageBackend Backend(Action<CommitStep>? afterStep = null) =>
        new(_root, new DiskStorageOptions { SegmentSize = 512, GrowthSegments = 4, AfterStep = afterStep });

    /// <summary>Lists the steps of commit B over state A.</summary>
    private List<CommitStep> RecordSteps()
    {
        var steps = new List<CommitStep>();
        bool recording = false;
        using (IStorageWorld world = Backend(step =>
        {
            if (recording)
            {
                steps.Add(step);
            }
        }).CreateWorld("Steps"))
        {
            Commit(world, StateA);
            recording = true;
            Commit(world, StateB);
        }

        Backend().DeleteWorld("Steps");
        return steps;
    }

    /// <summary>Commits A, then stops the commit of B at a step, as a crash would, and closes the world without writing anything more.</summary>
    private void CrashDuringB(string name, int step)
    {
        var crash = new Crash();
        IStorageWorld world = Backend(crash.At).CreateWorld(name);
        Commit(world, StateA);
        crash.Arm(step);
        Assert.Throws<SimulatedCrashException>(() => Commit(world, StateB));
        world.Dispose();
    }

    private sealed class SimulatedCrashException : Exception
    {
        public SimulatedCrashException()
            : base("A crash simulated by a test.")
        {
        }
    }

    /// <summary>Stops a commit at a step: by a crash, or by a failing medium.</summary>
    private sealed class Crash
    {
        private int _count;
        private int _at = -1;
        private CommitStep? _step;
        private int _occurrence;
        private bool _fail;

        public Action<CommitStep> At => Observe;

        /// <summary>Crashes at the given step of the next commits, counting every step.</summary>
        public void Arm(int index)
        {
            _count = 0;
            _at = index;
        }

        /// <summary>Crashes at the first occurrence of a step.</summary>
        public void Arm(CommitStep step)
        {
            _step = step;
            _occurrence = 0;
            _fail = false;
        }

        /// <summary>Fails the medium at an occurrence of a step, once.</summary>
        public void Fail(CommitStep step, int occurrence = 0)
        {
            _step = step;
            _occurrence = occurrence;
            _fail = true;
        }

        private void Observe(CommitStep step)
        {
            if (_at >= 0 && _count++ == _at)
            {
                _at = -1;
                throw new SimulatedCrashException();
            }

            if (_step == step && _occurrence-- == 0)
            {
                _step = null;
                throw _fail ? new StorageException(StorageFailure.IOError, "A medium failure simulated by a test.") : new SimulatedCrashException();
            }
        }
    }

    private sealed class BlobComparer : IEqualityComparer<byte[]?>
    {
        public static readonly BlobComparer Instance = new();

        public bool Equals(byte[]? x, byte[]? y) => x is null ? y is null : y is not null && x.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[]? obj) => obj?.Length ?? 0;
    }
}
