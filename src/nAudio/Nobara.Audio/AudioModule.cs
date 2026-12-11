// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Configuration;
using Nobara.Core.Loop;
using Nobara.Core.Resources;

[assembly: ModuleEntry(typeof(Nobara.Audio.AudioModule))]

namespace Nobara.Audio;

/// <summary>
/// The audio module: it defines the resource types <c>Sound</c> and
/// <c>Bus</c>, provides the default tree of buses, numbers the sound events,
/// and, on a client, decodes them with NVorbis in background jobs and plays
/// them on the device of the chosen backend. It publishes
/// <see cref="ISoundRegistry"/>, <see cref="IAudioSystem"/>,
/// <see cref="IAudioBackends"/>, and <see cref="IServerSounds"/>, the
/// emission service by which a server plays sounds to its clients.
/// </summary>
public sealed class AudioModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.audio";

    /// <summary>The type prefix of the sound identifiers: <c>sound</c>.</summary>
    public const string SoundType = AudioRules.SoundType;

    /// <summary>The type prefix of the bus identifiers: <c>bus</c>.</summary>
    public const string BusType = AudioRules.BusType;

    /// <summary>The identifier of the master bus, the root of the tree.</summary>
    public const string MasterBus = AudioRules.MasterBus;

    private SoundRegistry? _registry;
    private AudioMixer? _mixer;
    private ServerSounds? _serverSounds;
    private ISoundLink? _network;
    private SettingSubscription? _settings;
    private LoopSubscription? _render;
    private IDisposable? _debug;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _registry = new SoundRegistry(context.Jobs, context.Logger, decodes: context.Side == Side.Client);
        ModuleResources resources = context.Resources;
        resources.RegisterDecoder(SoundType, data => SoundDefinition.Decode(resources, data));
        resources.RegisterDecoder(BusType, BusDefinition.Decode);
        resources.RegisterReloadHandler(SoundType, reload => _registry.ReloadSounds(reload, resources.GetAll<SoundDefinition>(SoundType)));
        resources.RegisterReloadHandler(BusType, RefuseBuses);
        context.Publish<ISoundRegistry>(_registry);
        _mixer = new AudioMixer(context, _registry);
        context.Publish<IAudioSystem>(_mixer);
        context.Publish<IAudioBackends>(_mixer);
        _serverSounds = new ServerSounds(_registry);
        context.Publish<IServerSounds>(_serverSounds);

        // The mixer runs in the phase where frames are drawn; it does nothing before the device opens.
        if (context.Side == Side.Client && context.Loop.FindPhase(AudioMixer.Phase) is not null)
        {
            _render = context.Loop.Subscribe(AudioMixer.Phase, _mixer);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The registry is built here, before the modules that depend on nAudio
    /// initialize. On a client, the sounds that do not stream start decoding
    /// in background jobs; nothing waits for them.
    /// </remarks>
    public void Initialize(ModuleContext context)
    {
        _registry!.Freeze(context.Resources.GetAll<BusDefinition>(BusType), context.Resources.GetAll<SoundDefinition>(SoundType));
        context.Logger.Info($"The sound registry holds {_registry.Sounds.Count} sounds and {_registry.Buses.Count} buses.");
        _mixer!.Initialize(context.IsModuleActive(GamePause.GameModuleId) ? CreatePause(context) : null);
        if (context.IsModuleActive(NetworkSounds.NetworkModuleId))
        {
            SoundRegistry registry = _registry;
            bool entities = context.IsModuleActive(NetworkSounds.EntitiesModuleId) && context.IsModuleActive(NetworkSounds.EntityModuleId);
            _network = CreateNetwork(context, registry, _mixer, () => registry.Sounds.Select(sound => sound.ObjectId).ToArray(), entities);
            _serverSounds!.Connect(_network, emits: context.Side == Side.Server);
        }

        if (context.Side == Side.Client)
        {
            _settings = context.Settings.Subscribe(_mixer.SettingChanged);
            if (context.IsModuleActive(AudioDebugWindow.DebugModuleId))
            {
                _debug = AddDebugWindow(context, _mixer, _registry, context.IsModuleActive(AudioDebugWindow.RendererModuleId));
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>On a client, chooses the backend from <c>audio.backend</c> and opens its device.</remarks>
    public void Start(ModuleContext context) => _mixer!.Start();

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _debug?.Dispose();
        _render?.Dispose();
        _serverSounds?.Disconnect();
        _network?.Dispose();
        _network = null;
        _settings?.Dispose();
        _mixer?.Release();
    }

    /// <inheritdoc/>
    public void OnDependencyDisabled(ModuleContext context, ModuleInfo dependency)
    {
        if (dependency.Id is NetworkSounds.NetworkModuleId or NetworkSounds.EntitiesModuleId or NetworkSounds.EntityModuleId)
        {
            _serverSounds?.Disconnect();
            _network?.Dispose();
            _network = null;
        }
        else if (dependency.Id == GamePause.GameModuleId)
        {
            _mixer?.DropPause();
        }
        else if (dependency.Id == AudioDebugWindow.DebugModuleId)
        {
            _debug?.Dispose();
            _debug = null;
        }
    }

    // Methods of their own, so that the types of the optional dependencies load only when they run.
    private static IPauseSource? CreatePause(ModuleContext context) => GamePause.Create(context);

    private static ISoundLink CreateNetwork(ModuleContext context, SoundRegistry registry, AudioMixer mixer, Func<IReadOnlyList<string>> identifiers, bool entities) =>
        NetworkSounds.Create(context, registry, mixer, identifiers, entities);

    private static IDisposable? AddDebugWindow(ModuleContext context, AudioMixer mixer, SoundRegistry registry, bool hasRenderer) =>
        AudioDebugWindow.Add(context, mixer, registry, hasRenderer);

    private static void RefuseBuses(ResourceReload reload)
    {
        const string Reason = "the tree of buses takes effect at the next start";
        foreach (ResourceData data in reload.Added.Concat(reload.Changed))
        {
            reload.Refuse(data.ObjectId, Reason);
        }

        foreach (string removed in reload.Removed)
        {
            reload.Refuse(removed, Reason);
        }
    }
}
