// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Audio;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Game;

[assembly: ModuleEntry(typeof(Nobara.Voxel.Sound.VoxelSoundModule))]

namespace Nobara.Voxel.Sound;

/// <summary>
/// The extension of nVoxel that plays the sounds of blocks: it reads the
/// properties <c>PlaceSound</c> and <c>BreakSound</c> of every block and
/// plays them, at the position of the block, when the hooks <c>Placed</c> and
/// <c>Broken</c> report it. With nPhysics, its optional dependency, it also
/// plays <c>StepSound</c> when a character walks on a block,
/// <c>FallSound</c> when it lands on one, and <c>ImpactSound</c> when a body,
/// a grid first of all, hits one.
/// </summary>
/// <remarks>
/// Connected to a server, a client plays what it predicts at once, and the
/// changes of blocks the others cause from the display events of
/// nNetwork.Voxel, its other optional dependency. A server plays nothing:
/// it emits the sounds of steps, landings, and impacts it simulates to the
/// clients near them (<see cref="IServerSounds"/>), except the steps and
/// landings of a character to the client that predicts them.
/// </remarks>
public sealed class VoxelSoundModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.voxel.sound";

    private readonly List<BlockHookHandle> _subscriptions = [];
    private FreeProperty? _place;
    private FreeProperty? _break;
    private FreeProperty? _step;
    private FreeProperty? _fall;
    private FreeProperty? _impact;
    private IDisposable? _physics;
    private IDisposable? _display;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _place = context.Resources.DeclareProperty(BlockSounds.PlaceProperty, PropertyType.ObjectId);
        _break = context.Resources.DeclareProperty(BlockSounds.BreakProperty, PropertyType.ObjectId);
        _step = context.Resources.DeclareProperty(BlockSounds.StepProperty, PropertyType.ObjectId);
        _fall = context.Resources.DeclareProperty(BlockSounds.FallProperty, PropertyType.ObjectId);
        _impact = context.Resources.DeclareProperty(BlockSounds.ImpactProperty, PropertyType.ObjectId);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        IBlockRegistry blocks = context.Resolve<IBlockRegistry>();
        IBlockHooks hooks = context.Resolve<IBlockHooks>();
        BlockSounds sounds = BlockSounds.Build(context, blocks, context.Resolve<ISoundRegistry>(), _place!, _break!, _step!, _fall!, _impact!);
        Sounds = sounds;
        if (context.Side == Side.Server)
        {
            InitializeServer(context, sounds);
            return;
        }

        BlockSoundPlayer player = CreatePlayer(context, server: null);
        Player = player;
        var placed = new SoundHandler(player, sounds.Place, oldState: false);
        var broken = new SoundHandler(player, sounds.Break, oldState: true);

        // Only the types that have a sound subscribe, so that a batch of blocks without sound costs nothing.
        foreach (BlockType type in sounds.Types)
        {
            _subscriptions.Add(hooks.Subscribe(context, hooks.Placed, type, placed));
            _subscriptions.Add(hooks.Subscribe(context, hooks.Broken, type, broken));

            // Connected to a server, the client plays at once what it shows ahead; the hooks of actions run on the server alone.
            _subscriptions.Add(hooks.Subscribe(context, hooks.PlacePredicted, type, placed));
            _subscriptions.Add(hooks.Subscribe(context, hooks.BreakPredicted, type, broken));
        }

        context.Logger.Info($"{sounds.Types.Length} types of blocks have a sound when they are placed or broken.");

        // The sounds of steps, landings, and impacts come from nPhysics; without it, they are never asked for.
        if (context.IsModuleActive(PhysicsSounds.PhysicsModuleId))
        {
            _physics = SubscribePhysics(context, sounds, player, CreatePlayer(context, server: null));
        }

        // Connected, the changes of the others arrive as technical writes, with their display events.
        if (context.IsModuleActive(DisplaySounds.NetworkVoxelModuleId))
        {
            _display = SubscribeDisplay(context, sounds, player);
        }
    }

    /// <summary>Gets the sounds of the blocks, once the module initialized.</summary>
    internal BlockSounds? Sounds { get; private set; }

    /// <summary>Gets the player of the sounds of the batches, on a client, once the module initialized.</summary>
    internal BlockSoundPlayer? Player { get; private set; }

    /// <inheritdoc/>
    public void Stop(ModuleContext context)
    {
        foreach (BlockHookHandle subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _physics?.Dispose();
        _physics = null;
        _display?.Dispose();
        _display = null;
    }

    /// <inheritdoc/>
    public void OnDependencyDisabled(ModuleContext context, ModuleInfo dependency)
    {
        if (dependency.Id == PhysicsSounds.PhysicsModuleId)
        {
            _physics?.Dispose();
            _physics = null;
        }
        else if (dependency.Id == DisplaySounds.NetworkVoxelModuleId)
        {
            _display?.Dispose();
            _display = null;
        }
    }

    // A server has no device: the changes of blocks reach its clients with their display events,
    // and it emits the sounds of what it simulates, which the clients do not.
    private void InitializeServer(ModuleContext context, BlockSounds sounds)
    {
        IServerSounds server = context.Resolve<IServerSounds>();
        if (!server.IsAvailable || !context.IsModuleActive(PhysicsSounds.PhysicsModuleId))
        {
            context.Logger.Info("The server emits no sound of blocks: it needs nNetwork and nPhysics.");
            return;
        }

        _physics = SubscribePhysics(context, sounds, CreatePlayer(context, server), CreatePlayer(context, server));
        context.Logger.Info("The server emits the sounds of steps, landings, and impacts to its clients.");
    }

    private static BlockSoundPlayer CreatePlayer(ModuleContext context, IServerSounds? server) => new(
        context.Resolve<IAudioSystem>(),
        context.Resolve<IVoxelWorlds>(),
        context.Resolve<IMultiBlockRegistry>(),
        context.Resolve<IGameTime>(),
        server);

    // A method of its own, so that the types of nNetwork.Voxel load only when it runs.
    private static IDisposable SubscribeDisplay(ModuleContext context, BlockSounds sounds, BlockSoundPlayer player) =>
        DisplaySounds.Subscribe(context, sounds, player);

    // A method of its own, so that the types of nPhysics load only when it runs.
    private static IDisposable SubscribePhysics(ModuleContext context, BlockSounds sounds, BlockSoundPlayer player, BlockSoundPlayer impacts) =>
        PhysicsSounds.Subscribe(context, sounds, player, impacts);

    private sealed class SoundHandler(BlockSoundPlayer player, SoundEvent?[] sounds, bool oldState) : IBlockBatchHandler
    {
        public void Handle(BlockBatchView batch) => player.Play(batch, sounds, oldState);
    }
}
