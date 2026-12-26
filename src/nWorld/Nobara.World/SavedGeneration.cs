// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Save;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>What a saved world tells of its generation, and what it records of it. A session that keeps no world tells nothing.</summary>
internal interface IGenerationStore
{
    /// <summary>Gets whether the session is opening a world, whose generation is not known yet.</summary>
    bool IsOpening { get; }

    /// <summary>Gets whether a world is open, which keeps the chunks.</summary>
    bool HasWorld { get; }

    /// <summary>Tells which chunks of a dimension the world holds, on any thread.</summary>
    void FindSaved(DimensionId dimension, ReadOnlySpan<ChunkCoordinate> chunks, Span<bool> saved);

    /// <summary>Asks for a save point, after the one under way if there is one: that one may not hold the last chunks.</summary>
    void RequestPoint();

    /// <summary>Tells why the last point asked for failed, once.</summary>
    /// <returns><see langword="null"/> while it is under way, and when it succeeded.</returns>
    string? TakePointFailure();

    /// <summary>Finds how a dimension was generated until now.</summary>
    /// <returns>The record, or <see langword="null"/> for a dimension that nWorld never generated.</returns>
    GenerationRecord? Find(DimensionId dimension);

    /// <summary>Finds the seed of a dimension that was generated.</summary>
    GenerationSeed? FindSeed(DimensionId dimension);

    /// <summary>Records how a dimension is generated from now on.</summary>
    void Record(DimensionGeneration generation, GenerationRecord record);

    /// <summary>Forgets the world, once the session ended.</summary>
    void Clear();
}

/// <summary>Keeps the generation of each dimension in the save of its world. Used only when nSave is active.</summary>
[UsesOptionalDependency(SavedGeneration.SaveModuleId)]
internal static class SavedGeneration
{
    /// <summary>The identifier of nSave, an optional dependency.</summary>
    public const string SaveModuleId = "nobara.save";

    /// <summary>Follows the worlds of a context.</summary>
    /// <param name="context">The context of nWorld, which initializes.</param>
    /// <param name="opened">Called once the generation of a world is known.</param>
    public static IGenerationStore Follow(ModuleContext context, Action opened) => new Store(context, opened);

    private sealed class Store : IGenerationStore, ISaveParticipant<GenerationRecord, GenerationRecord>
    {
        // The records are replaced, never changed: a point serializes them while the game goes on.
        private readonly Dictionary<DimensionId, GenerationRecord> _records = [];
        private readonly IWorldSaves _saves;
        private readonly SaveParticipant _participant;
        private Task<SavePointResult>? _point;

        public Store(ModuleContext context, Action opened)
        {
            _saves = context.Resolve<IWorldSaves>();
            _participant = context.Resolve<ISaveParticipants>().Add(context, SaveDomainKind.Dimension, "generation", this);
            _saves.SubscribeOpened(context, _ => opened());
        }

        public bool IsOpening => _saves.IsOpening;

        public bool HasWorld => _saves.Current is not null;

        public void FindSaved(DimensionId dimension, ReadOnlySpan<ChunkCoordinate> chunks, Span<bool> saved) => _saves.FindSavedChunks(dimension, chunks, saved);

        public void RequestPoint() => _point = _saves.RequestPoint();

        public string? TakePointFailure()
        {
            if (_point is not { IsCompleted: true } point) return null;
            _point = null;
            return point.IsCompletedSuccessfully && !point.Result.Succeeded ? point.Result.Message ?? point.Result.Failure.ToString() : null;
        }

        public GenerationRecord? Find(DimensionId dimension) =>
            _records.TryGetValue(dimension, out GenerationRecord? record) && record.Settings is not null ? record : null;

        public GenerationSeed? FindSeed(DimensionId dimension) =>
            _saves.TryGetGenerator(dimension, out SavedGenerator generator) ? new GenerationSeed(generator.Seed) : null;

        public void Record(DimensionGeneration generation, GenerationRecord record)
        {
            if (_saves.Current is null) return;
            if (!record.Equals(Find(generation.Dimension)))
            {
                _records[generation.Dimension] = record;
                _participant.MarkChanged(SaveDomain.Of(generation.Dimension));
            }

            _saves.SetGenerator(generation.Dimension, new SavedGenerator(generation.Generator.ObjectId, generation.Seed.Value));
        }

        public void Clear()
        {
            _records.Clear();
            _point = null;
        }

        public GenerationRecord Capture(SaveDomain domain) => _records.GetValueOrDefault(domain.Dimension) ?? new GenerationRecord();

        public GenerationRecord Serialize(GenerationRecord state) => state;

        public void Load(SaveDomain domain, GenerationRecord message, uint version) => _records[domain.Dimension] = message;
    }
}
