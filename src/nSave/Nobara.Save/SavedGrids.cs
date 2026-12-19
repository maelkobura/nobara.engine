// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// A module whose grids a save brings back. It registers with
/// <see cref="ISavedGrids.AddOwner"/>.
/// </summary>
public interface IGridOwner
{
    /// <summary>Takes a grid that the module created in an earlier session, or before it left memory, or one that stays although <see cref="OnUnloading"/> announced that it leaves. The module owns it again: it must destroy it when the session ended.</summary>
    /// <param name="grid">The grid, with its blocks, its persistent components, and what other modules attached to it, such as its body.</param>
    /// <remarks>It runs on the loop thread, between two ticks.</remarks>
    void OnLoaded(Grid grid);

    /// <summary>Tells that a grid of the module leaves memory: nSave saves it, then destroys it. The module forgets the grid, and stops changing it.</summary>
    /// <param name="grid">The grid, still whole: what the module changes now, batches included, is saved with it.</param>
    /// <remarks>
    /// It runs on the loop thread, between two ticks. The grid leaves at once,
    /// or once the batches that change it have applied; a session that ends
    /// before does without them. A module that also adds data to its grids
    /// (<see cref="IGridContributor{TMessage}"/>) keeps that data until the
    /// grid is destroyed, since nSave asks for it once more. The method is not
    /// called for a grid that the module destroys itself, nor when the session
    /// ends.
    /// </remarks>
    void OnUnloading(Grid grid);
}

/// <summary>
/// The grids other than the terrains in a save: ships, vehicles, trees that
/// fall. nSave saves every one that keeps its chunks, without being asked;
/// a grid destroyed, split, or merged is so in the save from the next save
/// point on. Resolve it with <c>context.Resolve&lt;ISavedGrids&gt;()</c>.
/// </summary>
/// <remarks>
/// Destroy the grids of a session in a <c>SessionEnded</c> handler, not in a
/// <c>SessionEnding</c> one: a last save point may follow the latter, and
/// would remove them from the save.
/// </remarks>
public interface ISavedGrids
{
    /// <summary>
    /// Registers a module that creates grids: nSave gives it back those of
    /// the save as they load, and unloads its grids when no loaded chunk of
    /// the terrain is near. Call it while the module initializes.
    /// </summary>
    /// <param name="module">The module.</param>
    /// <param name="owner">What hears of its grids.</param>
    /// <remarks>
    /// The grids of a module that did not register are saved as well. nSave
    /// cannot destroy them, so they stay in memory until the module does, and
    /// when they load again nSave holds them.
    /// </remarks>
    /// <exception cref="ArgumentException">The module is registered already.</exception>
    /// <exception cref="InvalidOperationException">The context started: register while initializing.</exception>
    void AddOwner(ModuleContext module, IGridOwner owner);

    /// <summary>Keeps a grid out of the save, such as one that lasts for a moment. The next save point removes a grid that was saved before.</summary>
    /// <param name="grid">The grid. A grid split from it is another one: exclude it too.</param>
    /// <remarks>Call it on the loop thread. nSave never unloads such a grid.</remarks>
    void Exclude(Grid grid);
}

/// <summary>
/// Data of a module that a save keeps with each grid, beside its blocks and
/// the components of its entity: its motion, for example. The module
/// registers it with <see cref="ISaveParticipants.AddToGrids"/>.
/// </summary>
/// <typeparam name="TMessage">The protobuf message of the section.</typeparam>
/// <remarks>An exception is charged to the module. The save then keeps the section it had, and a grid loads without the section, which stays in the save until the module makes another.</remarks>
public interface IGridContributor<TMessage>
    where TMessage : class, IMessage<TMessage>, new()
{
    /// <summary>Makes the section of a grid.</summary>
    /// <param name="grid">The grid.</param>
    /// <returns>The message, or <see langword="null"/> for no section.</returns>
    /// <remarks>It runs on the loop thread while the simulation is frozen, for each grid in memory: keep it short. nSave writes the section only when it changed.</remarks>
    TMessage? Capture(Grid grid);

    /// <summary>Takes the section of a grid that was just created with its blocks and its components, before its owner hears of it.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="message">The message.</param>
    /// <param name="version">The version of the contributor that wrote it.</param>
    /// <remarks>It runs on the loop thread, between two ticks. It is not called for a grid without a section.</remarks>
    void Load(Grid grid, TMessage message, uint version);
}

/// <summary>A registered contributor to the grids.</summary>
internal abstract class GridContributor(ModuleContext module, string name, uint version)
{
    public ModuleContext Module { get; } = module;

    public string Name { get; } = name;

    public uint Version { get; } = version;

    /// <summary>Tells whether a section is the one of this contributor.</summary>
    public bool Owns(Section section) => section.Name == Name && section.Module == Module.Module.Id;

    /// <summary>Makes the message of a grid, or <see langword="null"/> for no section.</summary>
    public abstract ByteString? Capture(Grid grid);

    /// <summary>Gives a section to the module.</summary>
    public abstract void Load(Grid grid, Section section);

    public override string ToString() => $"{Module.Module.Id}/{Name}";
}

/// <summary>A contributor to the grids, typed.</summary>
internal sealed class GridContributor<TMessage>(ModuleContext module, string name, uint version, IGridContributor<TMessage> contributor)
    : GridContributor(module, name, version)
    where TMessage : class, IMessage<TMessage>, new()
{
    private static readonly MessageParser<TMessage> Parser = new(static () => new TMessage());

    public override ByteString? Capture(Grid grid) => contributor.Capture(grid)?.ToByteString();

    public override void Load(Grid grid, Section section) => contributor.Load(grid, Parser.ParseFrom(section.Data), section.Version);
}

/// <summary>Which grids of a context are saved, and for whom.</summary>
internal sealed class SavedGrids(ModuleContext context) : ISavedGrids
{
    private readonly Dictionary<string, Registration> _owners = new(StringComparer.Ordinal);
    private readonly HashSet<Grid> _excluded = new(ReferenceEqualityComparer.Instance);
    private bool _warnedOfTickets;

    /// <summary>Gets or sets whether registration is over: set when nSave starts.</summary>
    public bool Closed { get; set; }

    public void AddOwner(ModuleContext module, IGridOwner owner)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(owner);
        if (Closed) throw new InvalidOperationException($"Module '{module.Module.Id}' registers as an owner of grids after nSave started: register while the module initializes.");
        if (!_owners.TryAdd(module.Module.Id, new Registration(module, owner))) throw new ArgumentException($"Module '{module.Module.Id}' is registered as an owner of grids already.", nameof(module));
    }

    public void Exclude(Grid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        _excluded.RemoveWhere(static excluded => excluded.IsDestroyed);
        if (!grid.IsDestroyed) _excluded.Add(grid);
    }

    /// <summary>Tells whether the save holds a grid, once it has blocks.</summary>
    public bool IsSaved(Grid grid)
    {
        if (grid.IsTerrain || _excluded.Contains(grid)) return false;
        if (grid.Residency == GridResidency.Kept) return true;
        if (!_warnedOfTickets)
        {
            _warnedOfTickets = true;
            context.Logger.Warning($"The grid {grid.Identifier} of module '{grid.OwnerModuleId}' loads its chunks through tickets, so it is not saved: only a grid that keeps its chunks is.");
        }

        return false;
    }

    /// <summary>Tells whether an entity is the one of a grid that is saved.</summary>
    public bool IsSaved(IVoxelWorlds voxels, EntityWorld world, EntityId entity) =>
        world.Has(entity, voxels.GridComponent)
        && voxels.TryGet(world.Dimension, world.Read(entity, voxels.GridComponent).Handle, out Grid? grid)
        && IsSaved(grid!);

    /// <summary>Finds a module that takes its grids back.</summary>
    public bool TryGetOwner(string id, [NotNullWhen(true)] out Registration? owner)
    {
        if (_owners.TryGetValue(id, out owner) && context.IsModuleActive(id)) return true;
        owner = null;
        return false;
    }

    /// <summary>A module that takes its grids back.</summary>
    internal sealed record Registration(ModuleContext Module, IGridOwner Owner);
}
