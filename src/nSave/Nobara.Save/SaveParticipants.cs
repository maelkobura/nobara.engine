// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Game;

namespace Nobara.Save;

/// <summary>What the data of a save participant belongs to.</summary>
public enum SaveDomainKind
{
    /// <summary>The world: one section, such as global quests.</summary>
    World,

    /// <summary>A dimension: one section per dimension, such as its weather.</summary>
    Dimension,

    /// <summary>A player: one section per player, such as an inventory kept outside the components.</summary>
    Player,
}

/// <summary>The world, one dimension, or one player, whose data a save participant captures or loads.</summary>
public readonly record struct SaveDomain
{
    private SaveDomain(SaveDomainKind kind, DimensionId dimension, Guid player)
    {
        Kind = kind;
        Dimension = dimension;
        Player = player;
    }

    /// <summary>Gets the domain of the world.</summary>
    public static SaveDomain World => default;

    /// <summary>Gets what the domain is.</summary>
    public SaveDomainKind Kind { get; }

    /// <summary>Gets the dimension of a domain of the kind <see cref="SaveDomainKind.Dimension"/>.</summary>
    public DimensionId Dimension { get; }

    /// <summary>Gets the UUID of the player of a domain of the kind <see cref="SaveDomainKind.Player"/>.</summary>
    public Guid Player { get; }

    /// <summary>Gets the group of the storage that holds the sections of the domain.</summary>
    internal StorageGroup Group => Kind switch
    {
        SaveDomainKind.Dimension => SaveKeys.Dimension(Dimension),
        SaveDomainKind.Player => SaveKeys.Player(Player),
        _ => SaveKeys.World,
    };

    /// <summary>Gets the domain of a dimension.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns>The domain.</returns>
    public static SaveDomain Of(DimensionId dimension) => new(SaveDomainKind.Dimension, dimension, default);

    /// <summary>Gets the domain of a player.</summary>
    /// <param name="player">The UUID of the player.</param>
    /// <returns>The domain.</returns>
    public static SaveDomain Of(Guid player) => new(SaveDomainKind.Player, default, player);

    /// <inheritdoc/>
    public override string ToString() => Kind switch
    {
        SaveDomainKind.Dimension => Dimension.ToString(),
        SaveDomainKind.Player => $"player {Player}",
        _ => "world",
    };
}

/// <summary>
/// Data of a module that a save keeps and that is neither a component nor in
/// a chunk: global quests, the weather of a dimension, the inventory of a
/// player. The module registers it with <see cref="ISaveParticipants.Add"/>
/// for a kind of domain, and nSave keeps one section per domain.
/// </summary>
/// <typeparam name="TState">The frozen copy of the data that <see cref="Capture"/> takes.</typeparam>
/// <typeparam name="TMessage">The protobuf message of the section.</typeparam>
public interface ISaveParticipant<TState, TMessage>
    where TMessage : IMessage<TMessage>, new()
{
    /// <summary>
    /// Copies the data of a domain. The simulation is frozen while it runs:
    /// copy, and leave the rest to <see cref="Serialize"/>.
    /// </summary>
    /// <param name="domain">The domain.</param>
    /// <returns>A copy that the game never changes afterwards.</returns>
    /// <remarks>
    /// It runs on the loop thread, between two ticks. The domain of a player
    /// is also captured when they leave, before the modules that depend on
    /// nSave hear of it; <see cref="Unload"/> then tells to forget them.
    /// </remarks>
    TState Capture(SaveDomain domain);

    /// <summary>Turns a copy into the message of the section.</summary>
    /// <param name="state">The copy.</param>
    /// <returns>The message.</returns>
    /// <remarks>It runs in a background job while the game goes on: it reads the copy, and nothing else.</remarks>
    TMessage Serialize(TState state);

    /// <summary>
    /// Takes the data of a domain from a save, when the domain loads. It is
    /// not called for a domain that the save has no section for, such as in a
    /// new world: the module then keeps its initial data. The world and its
    /// dimensions load when the world opens; a player loads when they
    /// connect, before the modules that depend on nSave hear of it.
    /// </summary>
    /// <param name="domain">The domain.</param>
    /// <param name="message">The message of the section.</param>
    /// <param name="version">The version of the participant that wrote the message (<see cref="SaveParticipantOptions.Version"/>), which may differ from the current one.</param>
    /// <remarks>It runs on the loop thread. An exception keeps the domain from loading: for the world or a dimension, the session is canceled; a player is disconnected. The save stays as it is.</remarks>
    void Load(SaveDomain domain, TMessage message, uint version);

    /// <summary>
    /// Tells that a player leaves memory: what the module holds of them was
    /// captured, and <see cref="Load"/> gives it back when they return. The
    /// module forgets it there rather than when the player disconnects: a
    /// module may keep their entity, and their data with it, for longer.
    /// Does nothing by default.
    /// </summary>
    /// <param name="domain">The domain of the player. The world and its dimensions leave memory with the session, which nSave does not repeat here.</param>
    /// <remarks>It runs on the loop thread, before the modules that depend on nSave hear that the player left when nothing keeps their entity.</remarks>
    void Unload(SaveDomain domain)
    {
    }
}

/// <summary>How the data of a participant is saved.</summary>
public sealed class SaveParticipantOptions
{
    /// <summary>
    /// Gets the version of the section, at least 1, stored with it. Raise it
    /// when the meaning of the message changes, so that
    /// <see cref="ISaveParticipant{TState, TMessage}.Load"/> can tell old sections apart.
    /// </summary>
    public uint Version { get; init; } = 1;
}

/// <summary>
/// A registered save participant, as <see cref="ISaveParticipants.Add"/>
/// returned it: the module tells through it that its data changed.
/// </summary>
public abstract class SaveParticipant
{
    private readonly HashSet<SaveDomain> _changed = [];

    private protected SaveParticipant(ModuleContext module, SaveDomainKind kind, string name, uint version)
    {
        Module = module;
        Kind = kind;
        Name = name;
        Version = version;
        Slot = SaveKeys.SectionSlot(module.Module.Id, name);
    }

    /// <summary>Gets the identifier of the module that registered the participant.</summary>
    public string ModuleId => Module.Module.Id;

    /// <summary>Gets the name of the section in its module.</summary>
    public string Name { get; }

    /// <summary>Gets the kind of domain that the data belongs to.</summary>
    public SaveDomainKind Kind { get; }

    /// <summary>Gets the version of the section.</summary>
    public uint Version { get; }

    internal ModuleContext Module { get; }

    /// <summary>Gets the slot of the section in the group of its domain.</summary>
    internal string Slot { get; }

    /// <summary>
    /// Tells that the data of a domain changed: the next save point captures
    /// it. Data that did not change keeps the section it has in the save, and
    /// nothing is written for it.
    /// </summary>
    /// <param name="domain">The domain, of the kind of the participant; the default value is the world.</param>
    /// <remarks>Call it on the loop thread, as often as the data changes: marking again costs next to nothing.</remarks>
    /// <exception cref="ArgumentException">The domain is of another kind.</exception>
    public void MarkChanged(SaveDomain domain = default)
    {
        if (domain.Kind != Kind)
        {
            throw new ArgumentException($"The save participant '{this}' belongs to the domain {Kind}, not to the {domain}.", nameof(domain));
        }

        _changed.Add(domain);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{ModuleId}/{Name}";

    /// <summary>Tells whether a domain changed, and forgets it.</summary>
    internal bool TakeChanged(SaveDomain domain) => _changed.Remove(domain);

    /// <summary>Forgets every change, as the world closes or has loaded.</summary>
    internal void ForgetChanges() => _changed.Clear();

    /// <summary>Copies the data of a domain, on the loop thread.</summary>
    /// <returns>What turns the copy into the bytes of the message, in a job.</returns>
    internal abstract Func<ByteString> Capture(SaveDomain domain);

    /// <summary>Reads the message of a section, on any thread.</summary>
    /// <returns>What gives the message to the participant, on the loop thread.</returns>
    internal abstract Action<SaveDomain, uint> Parse(ByteString data);

    /// <summary>Tells the module that a player leaves memory; what it throws follows its error policy.</summary>
    internal abstract void Unload(SaveDomain domain);
}

/// <summary>
/// The data that modules save beside components and chunks. A module
/// registers a participant for a kind of domain: nSave captures it at each
/// save point where it changed, and gives it back when the domain loads.
/// Resolve it with <c>context.Resolve&lt;ISaveParticipants&gt;()</c>.
/// </summary>
/// <remarks>nSave runs on servers only: a module that runs on both sides registers its participants on the server, where nSave is active.</remarks>
public interface ISaveParticipants
{
    /// <summary>Gets the participants, in the order of their registration.</summary>
    IReadOnlyList<SaveParticipant> Participants { get; }

    /// <summary>Registers a participant. Call it while the module initializes.</summary>
    /// <typeparam name="TState">The frozen copy that the participant captures.</typeparam>
    /// <typeparam name="TMessage">The message of the section.</typeparam>
    /// <param name="module">The module that registers it; its exceptions are charged to the module.</param>
    /// <param name="kind">The kind of domain that the data belongs to.</param>
    /// <param name="name">The name of the section in the module, such as <c>weather</c>; it identifies the section in every save, with the module.</param>
    /// <param name="participant">The participant.</param>
    /// <param name="options">The version of the section; the defaults when <see langword="null"/>.</param>
    /// <returns>The registered participant, which the module tells when its data changes.</returns>
    /// <exception cref="ArgumentException">The module has a participant of that name for that kind already, the name is not valid, or the version is 0.</exception>
    /// <exception cref="InvalidOperationException">The context started: register participants while initializing.</exception>
    SaveParticipant Add<TState, TMessage>(ModuleContext module, SaveDomainKind kind, string name, ISaveParticipant<TState, TMessage> participant, SaveParticipantOptions? options = null)
        where TMessage : IMessage<TMessage>, new();

    /// <summary>
    /// Registers what a module does just before nSave looks at what changed:
    /// it writes what it put off, so that neither a save point nor a chunk
    /// that leaves memory misses it. Call it while the module initializes.
    /// </summary>
    /// <param name="module">The module that registers it; its exceptions are charged to the module.</param>
    /// <param name="handler">The handler. It runs on the loop thread, outside any tick, at the start of each frame, again before a save point, and as the session ends, while a world is open.</param>
    /// <exception cref="InvalidOperationException">The context started: register handlers while initializing.</exception>
    void AddSettling(ModuleContext module, Action handler);

    /// <summary>Registers data that a module saves with each chunk of the terrains. Call it while the module initializes.</summary>
    /// <typeparam name="TContent">What the contributor prepares in a job for the loop thread.</typeparam>
    /// <typeparam name="TMessage">The message of the section.</typeparam>
    /// <param name="module">The module that registers it; its exceptions are charged to the module.</param>
    /// <param name="name">The name of the section in the module, such as <c>light</c>.</param>
    /// <param name="contributor">The contributor.</param>
    /// <param name="options">The version of the section and the data it reads; the defaults when <see langword="null"/>.</param>
    /// <returns>What the module tells of the chunks whose data changed without their blocks. One that only saves what can be computed again ignores it.</returns>
    /// <exception cref="ArgumentException">The module has a contributor of that name already, the name is not valid, or the version is 0.</exception>
    /// <exception cref="InvalidOperationException">The context started: register contributors while initializing.</exception>
    ChunkContribution AddToChunks<TContent, TMessage>(ModuleContext module, string name, IChunkContributor<TContent, TMessage> contributor, ChunkContributorOptions? options = null)
        where TContent : class
        where TMessage : class, IMessage<TMessage>, new();

    /// <summary>Registers data that a module saves with each grid other than the terrains. Call it while the module initializes.</summary>
    /// <typeparam name="TMessage">The message of the section.</typeparam>
    /// <param name="module">The module that registers it; its exceptions are charged to the module.</param>
    /// <param name="name">The name of the section in the module, such as <c>motion</c>.</param>
    /// <param name="contributor">The contributor.</param>
    /// <param name="version">The version of the section, at least 1, stored with it. Raise it when the meaning of the message changes.</param>
    /// <exception cref="ArgumentException">The module has a contributor of that name already, the name is not valid, or the version is 0.</exception>
    /// <exception cref="InvalidOperationException">The context started: register contributors while initializing.</exception>
    void AddToGrids<TMessage>(ModuleContext module, string name, IGridContributor<TMessage> contributor, uint version = 1)
        where TMessage : class, IMessage<TMessage>, new();
}

/// <summary>A participant, typed.</summary>
internal sealed class SaveParticipant<TState, TMessage>(ModuleContext module, SaveDomainKind kind, string name, uint version, ISaveParticipant<TState, TMessage> participant)
    : SaveParticipant(module, kind, name, version)
    where TMessage : IMessage<TMessage>, new()
{
    private static readonly MessageParser<TMessage> Parser = new(static () => new TMessage());

    internal override Func<ByteString> Capture(SaveDomain domain)
    {
        TState state = participant.Capture(domain);
        return () => participant.Serialize(state).ToByteString();
    }

    internal override Action<SaveDomain, uint> Parse(ByteString data)
    {
        TMessage message = Parser.ParseFrom(data);
        return (domain, version) => participant.Load(domain, message, version);
    }

    internal override void Unload(SaveDomain domain)
    {
        try
        {
            participant.Unload(domain);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            Module.ReportFault(exception);
        }
    }
}

/// <summary>The registry of the participants of a context.</summary>
internal sealed class SaveParticipantRegistry : ISaveParticipants
{
    private readonly List<SaveParticipant> _participants = [];
    private readonly List<ChunkContributor> _contributors = [];
    private readonly List<GridContributor> _gridContributors = [];
    private readonly List<(ModuleContext Module, Action Handler)> _settling = [];

    /// <summary>Gets what modules save with each grid.</summary>
    public IReadOnlyList<GridContributor> GridContributors => _gridContributors;

    /// <summary>Gets what modules save with each chunk.</summary>
    public IReadOnlyList<ChunkContributor> Contributors => _contributors;

    public IReadOnlyList<SaveParticipant> Participants => _participants;

    /// <summary>Gets or sets the chunks in memory, which the modules mark.</summary>
    public ChunkTracker? Chunks { get; set; }

    /// <summary>Gets or sets whether registration is over: set when nSave starts.</summary>
    public bool Closed { get; set; }

    public SaveParticipant Add<TState, TMessage>(ModuleContext module, SaveDomainKind kind, string name, ISaveParticipant<TState, TMessage> participant, SaveParticipantOptions? options = null)
        where TMessage : IMessage<TMessage>, new()
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(participant);
        if (!Enum.IsDefined(kind)) throw new ArgumentException($"'{kind}' is not a kind of save domain.", nameof(kind));
        options ??= new SaveParticipantOptions();
        if (options.Version == 0) throw new ArgumentException("The version of a save participant is 1 or more.", nameof(options));
        if (Closed) throw new InvalidOperationException($"Module '{module.Module.Id}' registers the save participant '{name}' after nSave started: register participants while the module initializes.");
        var added = new SaveParticipant<TState, TMessage>(module, kind, name, options.Version, participant);
        if (_participants.Exists(p => p.Kind == kind && p.Slot == added.Slot))
        {
            throw new ArgumentException($"Module '{module.Module.Id}' has a save participant named '{name}' for the domain {kind} already.", nameof(name));
        }

        _participants.Add(added);
        return added;
    }

    public void AddSettling(ModuleContext module, Action handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        if (Closed) throw new InvalidOperationException($"Module '{module.Module.Id}' registers a settling handler after nSave started: register handlers while the module initializes.");
        _settling.Add((module, handler));
    }

    public ChunkContribution AddToChunks<TContent, TMessage>(ModuleContext module, string name, IChunkContributor<TContent, TMessage> contributor, ChunkContributorOptions? options = null)
        where TContent : class
        where TMessage : class, IMessage<TMessage>, new()
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(contributor);
        options ??= new ChunkContributorOptions();
        if (options.Version == 0) throw new ArgumentException("The version of a chunk contributor is 1 or more.", nameof(options));
        if (Closed) throw new InvalidOperationException($"Module '{module.Module.Id}' registers the chunk contributor '{name}' after nSave started: register contributors while the module initializes.");

        // The same rules as the name of a participant, though the section is in the record of the chunk.
        _ = SaveKeys.SectionSlot(module.Module.Id, name);
        if (_contributors.Exists(c => c.Module.Module.Id == module.Module.Id && c.Name == name))
        {
            throw new ArgumentException($"Module '{module.Module.Id}' has a chunk contributor named '{name}' already.", nameof(name));
        }

        _contributors.Add(new ChunkContributor<TContent, TMessage>(module, name, options, contributor));
        return new ChunkContribution(this);
    }

    public void AddToGrids<TMessage>(ModuleContext module, string name, IGridContributor<TMessage> contributor, uint version = 1)
        where TMessage : class, IMessage<TMessage>, new()
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(contributor);
        if (version == 0) throw new ArgumentException("The version of a grid contributor is 1 or more.", nameof(version));
        if (Closed) throw new InvalidOperationException($"Module '{module.Module.Id}' registers the grid contributor '{name}' after nSave started: register contributors while the module initializes.");

        // The same rules as the name of a participant, though the section is in the record of the grid.
        _ = SaveKeys.SectionSlot(module.Module.Id, name);
        if (_gridContributors.Exists(c => c.Module.Module.Id == module.Module.Id && c.Name == name))
        {
            throw new ArgumentException($"Module '{module.Module.Id}' has a grid contributor named '{name}' already.", nameof(name));
        }

        _gridContributors.Add(new GridContributor<TMessage>(module, name, version, contributor));
    }

    /// <summary>Finds the participant of a section.</summary>
    internal bool TryGet(SaveDomainKind kind, string slot, [NotNullWhen(true)] out SaveParticipant? participant)
    {
        participant = _participants.Find(p => p.Kind == kind && p.Slot == slot);
        return participant is not null;
    }

    /// <summary>Lets the modules write what they put off.</summary>
    internal void Settle()
    {
        foreach ((ModuleContext module, Action handler) in _settling)
        {
            if (!module.IsModuleActive(module.Module.Id)) continue;
            try
            {
                handler();
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                module.ReportFault(exception);
            }
        }
    }

    /// <summary>Forgets the changes of every participant.</summary>
    internal void ForgetChanges()
    {
        foreach (SaveParticipant participant in _participants) participant.ForgetChanges();
    }
}
