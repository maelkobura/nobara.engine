// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// Data of a module that a save keeps with each chunk of the terrain, beside
/// its blocks: the light of the chunk, for example. The module registers it
/// with <see cref="ISaveParticipants.AddToChunks"/>.
/// </summary>
/// <typeparam name="TContent">What <see cref="Read"/> prepares for <see cref="Load"/>.</typeparam>
/// <typeparam name="TMessage">The protobuf message of the section.</typeparam>
/// <remarks>
/// <para>
/// The section lives with the blocks: it is written when the record of the
/// chunk is, because its blocks or its entities changed. A change of the data
/// alone writes nothing, which suits what can be computed again. For data that
/// must not be lost, the module tells of each change with
/// <see cref="ChunkContribution.MarkChanged"/>, and the chunk is written like
/// one whose blocks changed.
/// </para>
/// <para>
/// An exception is charged to the module, and the chunk is saved or loaded
/// without the section.
/// </para>
/// </remarks>
public interface IChunkContributor<TContent, TMessage>
    where TContent : class
    where TMessage : class, IMessage<TMessage>, new()
{
    /// <summary>Makes the section of a chunk.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <returns>The message, or <see langword="null"/> for no section: one that the save held is dropped.</returns>
    /// <remarks>
    /// It runs while the simulation is frozen, in a job that shares the copy
    /// with others, or on the loop thread when the chunk leaves memory. It
    /// reads the chunk and the data declared in
    /// <see cref="ChunkContributorOptions.Reads"/>, and nothing else of the world.
    /// </remarks>
    TMessage? Capture(Grid terrain, Chunk chunk);

    /// <summary>Reads the section of a chunk that loads, in a background job.</summary>
    /// <param name="message">The message.</param>
    /// <param name="version">The version of the contributor that wrote it (<see cref="ChunkContributorOptions.Version"/>).</param>
    /// <param name="content">The content of the chunk, as the save holds it.</param>
    /// <returns>What <see cref="Load"/> receives, or <see langword="null"/> to leave the section out, such as one that does not fit the blocks.</returns>
    TContent? Read(TMessage message, uint version, ChunkContent content);

    /// <summary>Takes the data of a chunk, on the loop thread, just before nVoxel announces that the chunk is loaded.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The coordinate of the chunk.</param>
    /// <param name="content">What <see cref="Read"/> returned.</param>
    /// <remarks>It is not called for a chunk without a section: the module then does as for a new chunk.</remarks>
    void Load(Grid terrain, ChunkCoordinate chunk, TContent content);
}

/// <summary>How the data that a module adds to chunks is saved.</summary>
public sealed class ChunkContributorOptions
{
    /// <summary>Gets the version of the section, at least 1, stored with it. Raise it when the meaning of the message changes.</summary>
    public uint Version { get; init; } = 1;

    /// <summary>Gets the data that <see cref="IChunkContributor{TContent, TMessage}.Capture"/> reads besides the chunk.</summary>
    public IReadOnlyList<JobData> Reads { get; init; } = [];
}

/// <summary>What a module saves with each chunk, once registered with <see cref="ISaveParticipants.AddToChunks"/>.</summary>
public sealed class ChunkContribution
{
    private readonly SaveParticipantRegistry _registry;

    internal ChunkContribution(SaveParticipantRegistry registry) => _registry = registry;

    /// <summary>
    /// Tells that the data of a chunk changed, though its blocks did not: the
    /// next save point writes the chunk, or the cache does if the chunk leaves
    /// memory before. Call it on the loop thread.
    /// </summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk. One that is not in memory is ignored: the save holds its data.</param>
    public void MarkChanged(Grid terrain, ChunkCoordinate chunk)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        _registry.Chunks?.MarkSectionChanged(terrain, chunk);
    }
}

/// <summary>A registered contributor to the chunks.</summary>
internal abstract class ChunkContributor(ModuleContext module, string name, ChunkContributorOptions options)
{
    public ModuleContext Module { get; } = module;

    public string Name { get; } = name;

    public uint Version { get; } = options.Version;

    public IReadOnlyList<JobData> Reads { get; } = options.Reads;

    /// <summary>Tells whether a section is the one of this contributor.</summary>
    public bool Owns(Section section) => section.Name == Name && section.Module == Module.Module.Id;

    /// <summary>Makes the message of a chunk, or <see langword="null"/> for no section.</summary>
    public abstract ByteString? Capture(Grid terrain, Chunk chunk);

    /// <summary>Reads a section in a job.</summary>
    /// <returns>What gives it to the module on the loop thread, or <see langword="null"/> when it is left out.</returns>
    public abstract Action<Grid, ChunkCoordinate>? Read(Section section, ChunkContent content);

    public override string ToString() => $"{Module.Module.Id}/{Name}";
}

/// <summary>A contributor, typed.</summary>
internal sealed class ChunkContributor<TContent, TMessage>(ModuleContext module, string name, ChunkContributorOptions options, IChunkContributor<TContent, TMessage> contributor)
    : ChunkContributor(module, name, options)
    where TContent : class
    where TMessage : class, IMessage<TMessage>, new()
{
    private static readonly MessageParser<TMessage> Parser = new(static () => new TMessage());

    public override ByteString? Capture(Grid terrain, Chunk chunk) => contributor.Capture(terrain, chunk)?.ToByteString();

    public override Action<Grid, ChunkCoordinate>? Read(Section section, ChunkContent content) =>
        contributor.Read(Parser.ParseFrom(section.Data), section.Version, content) is { } loaded
            ? (terrain, chunk) => contributor.Load(terrain, chunk, loaded)
            : null;
}

/// <summary>Writes and reads what modules add to a chunk record.</summary>
/// <param name="contributors">The contributors of the context.</param>
internal sealed class ChunkContributions(IReadOnlyList<ChunkContributor> contributors)
{
    public IReadOnlyList<ChunkContributor> Contributors { get; } = contributors;

    /// <summary>Adds the section of each contributor to the record of a chunk.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="record">The record.</param>
    /// <param name="faults">Receives the exceptions of modules, to charge to them on the loop thread.</param>
    public void Capture(Grid terrain, Chunk chunk, ChunkRecord record, List<(ModuleContext Module, Exception Exception)> faults)
    {
        foreach (ChunkContributor contributor in Contributors)
        {
            try
            {
                if (contributor.Capture(terrain, chunk) is not { } data) continue;
                record.Sections.Add(new Section { Module = contributor.Module.Module.Id, Name = contributor.Name, Version = contributor.Version, Data = data });
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                faults.Add((contributor.Module, Fault(contributor, "save", chunk.Coordinate, exception)));
            }
        }
    }

    /// <summary>Reads the sections of a chunk in a job.</summary>
    /// <param name="sections">The sections of the record.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="content">Its content.</param>
    /// <param name="loads">Receives what gives them to their module, on the loop thread.</param>
    /// <param name="faults">Receives the exceptions of modules.</param>
    /// <returns>The sections of modules absent from the context, which the next write gives back.</returns>
    public List<Section> Read(
        IReadOnlyList<Section> sections,
        ChunkCoordinate chunk,
        ChunkContent content,
        List<(ChunkContributor Contributor, Action<Grid, ChunkCoordinate> Load)> loads,
        List<(ModuleContext Module, Exception Exception)> faults)
    {
        var orphans = new List<Section>();
        foreach (Section section in sections)
        {
            ChunkContributor? owner = null;
            foreach (ChunkContributor contributor in Contributors)
            {
                if (contributor.Owns(section)) owner = contributor;
            }

            if (owner is null)
            {
                orphans.Add(section);
                continue;
            }

            try
            {
                if (owner.Read(section, content) is { } load) loads.Add((owner, load));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                faults.Add((owner.Module, Fault(owner, "read", chunk, exception)));
            }
        }

        return orphans;
    }

    internal static Exception Fault(ChunkContributor contributor, string action, ChunkCoordinate chunk, Exception exception) =>
        new InvalidOperationException($"The chunk contributor '{contributor}' failed to {action} the {chunk}: {exception.Message}", exception);
}
