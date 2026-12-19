// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Game;
using Nobara.Save.Records;

namespace Nobara.Save;

/// <summary>A section read from a save, ready to be given to its participant.</summary>
/// <param name="Participant">The participant.</param>
/// <param name="Domain">The domain.</param>
/// <param name="Version">The version of the participant that wrote the section.</param>
/// <param name="Load">Gives the message to the participant, on the loop thread.</param>
internal sealed record LoadedSection(SaveParticipant Participant, SaveDomain Domain, uint Version, Action<SaveDomain, uint> Load)
{
    /// <summary>Gives the section to its participant.</summary>
    public void Apply()
    {
        try
        {
            Load(Domain, Version);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            throw new InvalidOperationException($"The save participant '{Participant}' failed to load the {Domain}: {exception.Message}", exception);
        }
    }
}

/// <summary>
/// The opening of a world: the backend opens or creates it, and its metadata
/// and the sections of the world and of its dimensions are read. It runs in
/// a background job; the loop thread then takes the results.
/// </summary>
internal sealed class WorldOpening(IStorageBackend backend, string name, bool create, StoredRecords records, DimensionId[] dimensions, SaveParticipant[] participants, ContextModules modules)
{
    /// <summary>Gets the world, open, unless the opening failed.</summary>
    public IStorageWorld? Storage { get; private set; }

    /// <summary>Gets the metadata of the world.</summary>
    public WorldRecord Metadata { get; private set; } = null!;

    /// <summary>Gets the metadata of the dimensions that have some.</summary>
    public Dictionary<DimensionId, DimensionRecord> Dimensions { get; } = [];

    /// <summary>Gets the sections of the world and of the dimensions, in the order of the participants.</summary>
    public List<LoadedSection> Sections { get; } = [];

    /// <summary>Gets the index of the grids of each dimension that has some.</summary>
    public Dictionary<DimensionId, List<GridRecord>> Grids { get; } = [];

    /// <summary>Gets what is wrong in the save without keeping the world from opening, for the log.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>Gets why the opening failed, or <see langword="null"/>.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Gets whether the world is open and read. A job that fails leaves it false.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Gets or sets the job.</summary>
    public JobHandle Handle { get; set; }

    /// <summary>Opens the world, in a job; an exception goes to <see cref="Error"/>, and leaves the world closed.</summary>
    [AllocatingWork("Runs in the background, once per world session; records are protobuf messages.")]
    public void Run()
    {
        try
        {
            if (create)
            {
                Create();
                IsComplete = true;
                return;
            }

            Storage = backend.OpenWorld(name);
            Metadata = records.Read(Storage, SaveKeys.WorldMetadata, WorldRecord.Parser, static r => r.FormatVersion)
                ?? throw new StorageException(StorageFailure.Corrupted, $"World '{name}' has no metadata: its creation was interrupted. Delete it, and create it again.");
            if (Metadata.Uuid.Length != 16 || Metadata.NextPersistentId == 0)
            {
                throw new StorageException(StorageFailure.Corrupted, $"The metadata of world '{name}' are malformed.");
            }

            ReadSections(ReadSection, SaveDomain.World, participants, Sections);
            foreach (DimensionId dimension in dimensions)
            {
                if (records.Read(Storage, SaveKeys.DimensionMetadata(dimension), DimensionRecord.Parser, static r => r.FormatVersion) is { } record)
                {
                    Dimensions.Add(dimension, record);
                }

                ReadSections(ReadSection, SaveDomain.Of(dimension), participants, Sections);
                ReadGrids(dimension);
            }

            IsComplete = true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception;
            Storage?.Dispose();
            Storage = null;
        }
    }

    /// <summary>Reads the sections of a domain that a participant of the context owns; the others stay in the save as they are.</summary>
    /// <exception cref="StorageException">A section is stored and cannot be read.</exception>
    internal static void ReadSections(Func<StorageKey, Section?> read, SaveDomain domain, IReadOnlyList<SaveParticipant> participants, List<LoadedSection> sections)
    {
        foreach (SaveParticipant participant in participants)
        {
            if (participant.Kind != domain.Kind) continue;
            StorageKey key = StorageKey.Named(domain.Group, participant.Slot);
            if (read(key) is not { } section) continue;
            try
            {
                sections.Add(new LoadedSection(participant, domain, section.Version, participant.Parse(section.Data)));
            }
            catch (InvalidProtocolBufferException exception)
            {
                throw new StorageException(StorageFailure.Corrupted, $"The section '{participant}' of the {domain} cannot be read: {exception.Message}", exception);
            }
        }
    }

    // A damaged grid is left out, and stays as it is in the save: its identifier is never given again.
    private void ReadGrids(DimensionId dimension)
    {
        var grids = new List<GridRecord>();
        foreach (StorageKey key in Storage!.ListSlots(SaveKeys.Dimension(dimension)))
        {
            if (key.Name?.StartsWith(SaveKeys.GridPrefix, StringComparison.Ordinal) != true) continue;
            string? problem;
            try
            {
                GridRecord record = records.Read(Storage, key, GridRecord.Parser, static r => r.FormatVersion)!;
                problem = GridRecords.Check(record, key, dimension);
                if (problem is null) grids.Add(record);
            }
            catch (StorageException exception) when (exception.Reason is not (StorageFailure.IOError or StorageFailure.AccessDenied))
            {
                problem = exception.Message;
            }

            if (problem is not null) Problems.Add($"The grid '{key}' is left out, and stays in the save as it is: {problem}");
        }

        if (grids.Count > 0) Grids.Add(dimension, grids);
    }

    private Section? ReadSection(StorageKey key) => records.Read(Storage!, key, Section.Parser, static s => s.FormatVersion);

    private void Create()
    {
        Storage = backend.CreateWorld(name);
        try
        {
            Metadata = new WorldRecord
            {
                FormatVersion = SaveFormat.Version,
                Uuid = ToRecord(Guid.NewGuid()),
                NextPersistentId = 1,
            };
            modules.CopyTo(Metadata);
            using IStorageBatch batch = Storage.OpenBatch();
            batch.Write(SaveKeys.WorldMetadata, records.Encode(Metadata));
            batch.Commit();
        }
        catch
        {
            // A world without metadata cannot be opened: none is left behind.
            DeleteQuietly(backend, Storage);
            Storage = null;
            throw;
        }
    }

    /// <summary>Closes and deletes a world that could not be completed, when the medium allows it.</summary>
    internal static void DeleteQuietly(IStorageBackend backend, IStorageWorld world)
    {
        string name = world.Name;
        try
        {
            world.Dispose();
            backend.DeleteWorld(name);
        }
        catch (StorageException)
        {
            // The first failure is the one to report.
        }
    }

    /// <summary>Gives a UUID as a record holds it, in the byte order of RFC 9562.</summary>
    internal static ByteString ToRecord(Guid uuid) => ByteString.CopyFrom(uuid.ToByteArray(bigEndian: true));

    /// <summary>Reads the UUID of a record.</summary>
    internal static Guid ToGuid(ByteString uuid) => new(uuid.Span, bigEndian: true);
}

/// <summary>The modules of the context and their versions, as the metadata of a world record them.</summary>
internal sealed class ContextModules
{
    private readonly ModuleVersion[] _modules;

    public ContextModules(ModuleContext context)
    {
        _modules = context.ContextModules
            .OrderBy(module => module.Id, StringComparer.Ordinal)
            .Select(module => new ModuleVersion { Id = module.Id, Version = module.Version })
            .ToArray();
    }

    /// <summary>Tells whether the context has a module.</summary>
    public bool Contains(string id) => Array.Exists(_modules, module => module.Id == id);

    /// <summary>Replaces the modules of a record.</summary>
    public void CopyTo(WorldRecord record)
    {
        record.Modules.Clear();
        record.Modules.Add(_modules);
    }
}

/// <summary>The copy of a world into a new one, in a background job.</summary>
internal sealed class WorldDuplication(IStorageBackend backend, IStorageWorld? open, string source, string target, bool keepId, StoredRecords records)
{
    /// <summary>Gets whether the copy is committed. A job that fails leaves it false.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Gets why the copy failed, or <see langword="null"/>.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Copies every committed blob of the source in one batch.</summary>
    [AllocatingWork("Runs in the background, when the game asks for the copy of a world.")]
    public void Run()
    {
        try
        {
            if (open is not null)
            {
                Copy(open);
                return;
            }

            using IStorageWorld world = backend.OpenWorld(source);
            Copy(world);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception;
        }
    }

    private void Copy(IStorageWorld from)
    {
        WorldRecord metadata = records.Read(from, SaveKeys.WorldMetadata, WorldRecord.Parser, static r => r.FormatVersion)
            ?? throw new StorageException(StorageFailure.Corrupted, $"World '{from.Name}' has no metadata.");
        if (!keepId) metadata.Uuid = WorldOpening.ToRecord(Guid.NewGuid());
        IStorageWorld to = backend.CreateWorld(target);
        try
        {
            var buffer = new Voxel.ChunkBuffer();
            using (IStorageBatch batch = to.OpenBatch())
            {
                foreach (StorageGroup group in from.ListGroups())
                {
                    foreach (StorageKey key in from.ListSlots(group))
                    {
                        if (key == SaveKeys.WorldMetadata) continue;
                        buffer.Clear();
                        StorageRead read = from.Read(key, buffer);
                        if (!read.IsFound) throw new StorageException(read.Failure, $"The record '{key}' of world '{from.Name}' cannot be read: {read.Failure}.");
                        batch.Write(key, buffer.WrittenSpan.Slice(read.Offset, read.Length));
                    }
                }

                batch.Write(SaveKeys.WorldMetadata, records.Encode(metadata));
                batch.Commit();
            }

            to.Dispose();
            IsComplete = true;
        }
        catch
        {
            WorldOpening.DeleteQuietly(backend, to);
            throw;
        }
    }
}

/// <summary>The background job of a <see cref="WorldOpening"/>.</summary>
internal readonly struct OpenWorldJob(WorldOpening opening) : IJob
{
    public void Execute() => opening.Run();
}

/// <summary>The background job of a <see cref="WorldDuplication"/>.</summary>
internal readonly struct DuplicateWorldJob(WorldDuplication duplication) : IJob
{
    public void Execute() => duplication.Run();
}

/// <summary>Closes a world in a background job, since closing may wait for the medium.</summary>
internal readonly struct CloseWorldJob(IStorageWorld world) : IJob
{
    public void Execute() => world.Dispose();
}
