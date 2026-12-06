// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Configuration;

[assembly: ModuleEntry(typeof(Nobara.Network.MemoryTransport.MemoryTransportModule))]

namespace Nobara.Network.MemoryTransport;

/// <summary>
/// The entry of the extension that carries packets in memory between the two
/// contexts of a process. In each context, it registers the transport
/// <see cref="TransportName"/> with nNetwork. The server context of an
/// integrated server listens with it on <see cref="DefaultAddress"/> as it
/// starts, and the client context of the same process connects to it.
/// </summary>
/// <example>
/// <code>
/// // In the client, once IIntegratedServer.State is Running:
/// network.Connect(MemoryTransportModule.DefaultAddress, MemoryTransportModule.TransportName);
/// </code>
/// </example>
public sealed class MemoryTransportModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.network.memorytransport";

    /// <summary>The name of the transport: <c>memory</c>.</summary>
    public const string TransportName = "memory";

    /// <summary>The address an integrated server listens on, by convention: <c>local</c>. Any name works, as long as client and server agree.</summary>
    public const string DefaultAddress = "local";

    private MemoryNetworkTransport? _transport;
    private SettingSubscription? _settings;
    private bool _warned;

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        var transport = new MemoryNetworkTransport(context.GetProcessBridge<MemoryBridge>());
        _transport = transport;
        context.Resolve<INetwork>().Transports.Register(context, transport);
        ApplyConditions(context);
        _settings = context.Settings.Subscribe(key =>
        {
            if (key is MemoryTransportSettings.Latency or MemoryTransportSettings.Loss)
            {
                ApplyConditions(context);
            }
        });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// In the server context of an integrated server, listens on
    /// <see cref="DefaultAddress"/>, unless a module listened with the
    /// transport already: the listening is up before the client learns that
    /// the server started, so the client never connects too early.
    /// </remarks>
    public void Start(ModuleContext context)
    {
        if (context.Resolve<IIntegratedServer>().IsIntegratedServer && !_transport!.IsListening)
        {
            context.Resolve<INetwork>().Listen(TransportName, DefaultAddress);
        }
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _settings?.Dispose();
        _transport?.Dispose();
    }

    /// <summary>Reads the simulated conditions, honored in development mode only.</summary>
    private void ApplyConditions(ModuleContext context)
    {
        int latency = context.Settings.GetInt(MemoryTransportSettings.Latency);
        int loss = context.Settings.GetInt(MemoryTransportSettings.Loss);
        if (!context.DevelopmentMode)
        {
            if ((latency != 0 || loss != 0) && !_warned)
            {
                _warned = true;
                context.Logger.Warning($"'{MemoryTransportSettings.Latency}' and '{MemoryTransportSettings.Loss}' simulate a network in development mode only; they are ignored.");
            }

            return;
        }

        _transport!.Conditions = new MemoryConditions(TimeSpan.FromMilliseconds(latency), loss / 100.0);
        if (latency != 0 || loss != 0)
        {
            context.Logger.Info($"The memory transport simulates {latency} ms of latency each way and {loss} % of loss on unreliable channels.");
        }
    }
}

/// <summary>The names of the configuration keys of the memory transport.</summary>
public static class MemoryTransportSettings
{
    /// <summary>
    /// The time, in milliseconds, that each packet waits before the other
    /// context receives it, each way: 0 by default. A development setting,
    /// ignored outside development mode. Scope <c>user</c>, both sides; a
    /// change applies to the packets sent from then on.
    /// </summary>
    public const string Latency = "memorytransport.latency";

    /// <summary>
    /// The percentage of the packets of unreliable channels that are lost,
    /// each way: 0 by default. Reliable channels lose nothing. A development
    /// setting, ignored outside development mode. Scope <c>user</c>, both
    /// sides; a change applies to the packets sent from then on.
    /// </summary>
    public const string Loss = "memorytransport.loss";
}
