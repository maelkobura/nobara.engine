// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core;
using Nobara.Game;
using Nobara.Save;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>What keeps the structures that a world has started.</summary>
internal interface IStructureStore
{
    /// <summary>Gets the structures that a dimension has started.</summary>
    ImmutableArray<StartedStructure> Find(DimensionId dimension);

    /// <summary>Records a structure once a chunk that holds a part of it enters the world.</summary>
    void Add(DimensionId dimension, StructurePlan plan);

    /// <summary>Forgets the world, once the session ended.</summary>
    void Clear();
}

/// <summary>Keeps the started structures of saved worlds. Created only when nSave is active.</summary>
[UsesOptionalDependency(SavedGeneration.SaveModuleId)]
internal static class SavedStructures
{
    /// <summary>Follows the worlds of a context.</summary>
    /// <param name="context">The context of nWorld, which initializes.</param>
    public static IStructureStore Follow(ModuleContext context) => new Store(context);

    private sealed class Store : IStructureStore, ISaveParticipant<ImmutableArray<StartedStructure>, StartedStructures>
    {
        // The list of a dimension is replaced, never changed: a point serializes it while the game goes on.
        private readonly Dictionary<DimensionId, ImmutableArray<StartedStructure>> _structures = [];
        private readonly HashSet<(DimensionId Dimension, string Id, int X, int Y, int Z)> _known = [];
        private readonly IWorldSaves _saves;
        private readonly SaveParticipant _participant;

        public Store(ModuleContext context)
        {
            _saves = context.Resolve<IWorldSaves>();
            _participant = context.Resolve<ISaveParticipants>().Add(context, SaveDomainKind.Dimension, "structures", this);
        }

        public ImmutableArray<StartedStructure> Find(DimensionId dimension) => _structures.GetValueOrDefault(dimension, []);

        public void Add(DimensionId dimension, StructurePlan plan)
        {
            if (_saves.Current is null || !_known.Add((dimension, plan.Structure.ObjectId, plan.Origin.X, plan.Origin.Y, plan.Origin.Z))) return;
            _structures[dimension] = Find(dimension).Add(plan.ToRecord());
            _participant.MarkChanged(SaveDomain.Of(dimension));
        }

        public void Clear()
        {
            _structures.Clear();
            _known.Clear();
        }

        public ImmutableArray<StartedStructure> Capture(SaveDomain domain) => Find(domain.Dimension);

        public StartedStructures Serialize(ImmutableArray<StartedStructure> state) => new() { Structures = { state } };

        public void Load(SaveDomain domain, StartedStructures message, uint version)
        {
            _structures[domain.Dimension] = [.. message.Structures];
            foreach (StartedStructure structure in message.Structures) _known.Add((domain.Dimension, structure.Id, structure.X, structure.Y, structure.Z));
        }
    }
}
