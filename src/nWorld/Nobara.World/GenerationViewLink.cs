// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>
/// What the generation window of a client knows of the server: the client
/// subscribes while its window is open, and a server in development mode sends
/// what the window shows, and nothing else. The seed never leaves the server.
/// </summary>
/// <remarks>
/// The subscription is a request that the client repeats: a window that closes,
/// or a client that disappears, needs no message to end it.
/// </remarks>
[UsesOptionalDependency(TemplateExportLink.NetworkModuleId)]
internal sealed class GenerationViewLink : IDisposable, ITickSystem
{
    private const string AskName = "world.view";
    private const string ReplyName = "world.viewed";
    private const int MaximumRequest = 128;
    private const int MaximumReply = NetworkChannels.MaxReliableMessageSize;

    /// <summary>The seconds after which the client asks again.</summary>
    private const double Renewal = 1;

    /// <summary>The seconds after which the server forgets a client that does not ask again.</summary>
    private const double Lease = 3;

    /// <summary>The seconds between two descriptions of the generation.</summary>
    private const double StatusPeriod = 0.5;

    /// <summary>The seconds between two pictures.</summary>
    private const double PicturePeriod = 0.25;

    private readonly ModuleContext _module;
    private readonly INetwork _network;
    private readonly ByteMessageType _ask;
    private readonly ByteMessageType _reply;
    private readonly NetworkSubscription _subscription;

    // On a server.
    private readonly WorldGeneration? _generation;
    private readonly GenerationObserver? _observer;
    private readonly List<Viewer> _viewers = [];

    // On a client.
    private GenerationViewWatch? _watched;
    private double _sinceAsked;

    private GenerationViewLink(ModuleContext module, INetwork network, WorldGeneration? generation)
    {
        // Both sides declare the messages whatever their mode: their tables must agree.
        (_module, _network, _generation) = (module, network, generation);
        _ask = network.DeclareBytes(AskName, NetworkChannel.Messages, MessageDirection.ClientToServer, MaximumRequest, new MessageRate(10, 20));
        _reply = network.DeclareBytes(ReplyName, NetworkChannel.Messages, MessageDirection.ServerToClient, MaximumReply);
        if (generation is null)
        {
            _subscription = network.Subscribe(module, _reply, (_, payload) => Take(payload));
            return;
        }

        _observer = new GenerationObserver(module, generation);
        generation.Ended += End;
        _subscription = network.Subscribe(module, _ask, (sender, payload) => Answer(sender, payload));
        if (module.DevelopmentMode) module.Resolve<ITickSchedule>().AddSystem(module, "nobara.world.view", TickStages.World, this, new TickSystemOptions { After = ["nobara.world.generation"] });
    }

    /// <summary>Gets what the server last told of the generation, or <see langword="null"/>.</summary>
    public GenerationViewStatus? Status { get; private set; }

    /// <summary>Gets the last picture, or <see langword="null"/>.</summary>
    public GenerationViewPicture? Picture { get; private set; }

    /// <summary>Gets the result of the last chunk generated again, or <see langword="null"/> since it was asked for.</summary>
    public GenerationViewRegeneration? Regeneration { get; private set; }

    /// <summary>Declares the messages. Call it during initialization, only when nNetwork is active.</summary>
    /// <param name="module">The context of nWorld.</param>
    /// <param name="generation">The generation, on a server; <see langword="null"/> on a client.</param>
    /// <returns>The link, or <see langword="null"/> without the service of nNetwork.</returns>
    public static GenerationViewLink? Create(ModuleContext module, WorldGeneration? generation) =>
        module.TryResolve(out INetwork? network) ? new GenerationViewLink(module, network, generation) : null;

    /// <summary>Subscribes the client to a view, for as long as it is called at each frame.</summary>
    /// <param name="watch">What to show.</param>
    /// <param name="elapsed">The seconds since the last call.</param>
    /// <returns><see langword="false"/> without a server.</returns>
    public bool Watch(GenerationViewWatch watch, double elapsed)
    {
        _sinceAsked += elapsed;
        if (_network.Connections is not [{ State: ConnectionState.Connected }, ..])
        {
            (_watched, Status, Picture, Regeneration) = (null, null, null, null);
            return false;
        }

        // A slider that moves asks for less than what the server accepts.
        double period = watch.Equals(_watched) ? Renewal : PicturePeriod;
        if (_watched is not null && _sinceAsked < period) return true;
        if (!Send(new GenerationViewRequest { Watch = watch })) return false;
        (_watched, _sinceAsked) = (watch.Clone(), 0);
        return true;
    }

    /// <summary>Asks the server to generate a chunk again.</summary>
    /// <returns><see langword="false"/> without a server.</returns>
    public bool Regenerate(ChunkCoordinate chunk)
    {
        Regeneration = null;
        return Send(new GenerationViewRequest { Regenerate = ToMessage(chunk) });
    }

    /// <summary>Forgets the clients, once the session of the server ended.</summary>
    private void End()
    {
        foreach (Viewer viewer in _viewers) viewer.Drawing.Complete();
        _viewers.Clear();
    }

    /// <summary>Stops listening to the messages.</summary>
    public void Dispose()
    {
        _subscription.Dispose();
        if (_generation is not null) _generation.Ended -= End;
        End();
    }

    [HotPath]
    void ITickSystem.Run(in TickTime time)
    {
        if (_viewers.Count > 0) Serve(time.Delta.TotalSeconds);
    }

    private static GenerationViewChunk ToMessage(ChunkCoordinate chunk) => new() { X = chunk.X, Y = chunk.Y, Z = chunk.Z };

    private bool Send(GenerationViewRequest request) =>
        _network.Connections is [{ State: ConnectionState.Connected } server, ..] && _network.Send(server, _ask, request.ToByteArray());

    private void Take(ReadOnlySpan<byte> payload)
    {
        GenerationViewReply reply;
        try
        {
            reply = GenerationViewReply.Parser.ParseFrom(payload);
        }
        catch (InvalidProtocolBufferException)
        {
            return;
        }

        switch (reply.ReplyCase)
        {
            case GenerationViewReply.ReplyOneofCase.Status: Status = reply.Status; break;
            case GenerationViewReply.ReplyOneofCase.Picture: Picture = reply.Picture; break;
            case GenerationViewReply.ReplyOneofCase.Regeneration: Regeneration = reply.Regeneration; break;
        }
    }

    private void Answer(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        // A player learns nothing of the generation outside development.
        if (!_module.DevelopmentMode) return;
        GenerationViewRequest request;
        try
        {
            request = GenerationViewRequest.Parser.ParseFrom(payload);
        }
        catch (InvalidProtocolBufferException)
        {
            return;
        }

        Viewer? viewer = _viewers.Find(v => ReferenceEquals(v.Connection, sender));
        if (request.Watch is { } watch)
        {
            if (watch.Step is 0 or > GenerationPicture.MaxStep || watch.Layer > BiomeSelectorSettings.MaxAxes) return;
            if (viewer is null) _viewers.Add(viewer = new Viewer(sender));
            (viewer.Watch, viewer.Left) = (watch, Lease);
        }
        else if (request.Regenerate is { } chunk && viewer is { Regeneration: null } && _network.Areas.TryGet(sender, out InterestArea? area))
        {
            var coordinate = new ChunkCoordinate(chunk.X, chunk.Y, chunk.Z);
            try
            {
                viewer.Regeneration = _generation!.RegenerateAsync(area.Dimension, coordinate);
            }
            catch (ArgumentException exception)
            {
                Reply(viewer, new GenerationViewReply { Regeneration = new GenerationViewRegeneration { Chunk = chunk, Problem = exception.Message } });
            }
        }
    }

    [AllocatingWork("Runs while a developer has the generation window open.")]
    private void Serve(double elapsed)
    {
        for (int i = _viewers.Count - 1; i >= 0; i--)
        {
            Viewer viewer = _viewers[i];
            viewer.Left -= elapsed;
            if (viewer.Left <= 0 || viewer.Connection.State != ConnectionState.Connected)
            {
                // Its picture is still being drawn: it goes at a later tick.
                if (viewer.Drawing.IsCompleted) _viewers.RemoveAt(i);
                continue;
            }

            if (_network.Areas.TryGet(viewer.Connection, out InterestArea? area)) Serve(viewer, area, elapsed);
        }
    }

    private void Serve(Viewer viewer, InterestArea area, double elapsed)
    {
        GenerationViewWatch watch = viewer.Watch;
        BlockCoordinate player = ToBlock(area.Position);
        BlockCoordinate middle = watch.Middle is { } asked ? new BlockCoordinate(asked.X, asked.Y, asked.Z) : player;
        viewer.SinceStatus += elapsed;
        viewer.SincePicture += elapsed;
        if (viewer.SinceStatus >= StatusPeriod)
        {
            viewer.SinceStatus = 0;
            Reply(viewer, new GenerationViewReply { Status = _observer!.Describe(area.Dimension, player, middle, watch.Vertical) });
        }

        if (viewer.Regeneration is { IsCompleted: true } done)
        {
            viewer.Regeneration = null;
            if (done.IsCompletedSuccessfully) Reply(viewer, new GenerationViewReply { Regeneration = ToMessage(done.Result) });
        }

        if (!viewer.Drawing.IsCompleted) return;
        if (viewer.Picture is { IsSent: false } drawn)
        {
            if (drawn.Picture.Result is { } result && !Reply(viewer, new GenerationViewReply { Picture = result })) return;
            viewer.Picture = drawn with { IsSent = true };
        }

        if (viewer.SincePicture < PicturePeriod || !_generation!.TryGet(area.Dimension, out DimensionGeneration? generation)) return;
        var key = new PictureKey(generation, watch.Vertical, (int)watch.Step, (int)watch.Layer, GenerationPicture.CornerAround(middle, watch.Vertical, (int)watch.Step));
        if (key == viewer.Picture?.Picture.Key) return;
        var picture = new GenerationPicture(key);
        (viewer.Picture, viewer.Drawing, viewer.SincePicture) = (new SentPicture(picture, false), picture.Schedule(_module), 0);
    }

    // What is too long never goes: another try would not change it.
    private bool Reply(Viewer viewer, GenerationViewReply reply)
    {
        byte[] payload = reply.ToByteArray();
        return payload.Length > MaximumReply || _network.Send(viewer.Connection, _reply, payload);
    }

    // A position may be out of the coordinates of blocks.
    internal static BlockCoordinate ToBlock(in WorldPosition position)
    {
        return new BlockCoordinate(Along(position.ChunkX, position.Local.X), Along(position.ChunkY, position.Local.Y), Along(position.ChunkZ, position.Local.Z));

        static int Along(int chunk, float local) => (int)Math.Clamp(((long)chunk * VoxelCoordinates.ChunkSize) + (long)Math.Floor(local), int.MinValue, int.MaxValue);
    }

    private static GenerationViewRegeneration ToMessage(ChunkRegeneration regeneration)
    {
        var message = new GenerationViewRegeneration
        {
            Chunk = ToMessage(regeneration.Chunk),
            IsIdentical = regeneration.IsIdentical,
            Stage = regeneration.DivergentStage ?? string.Empty,
            IsLoaded = regeneration.DifferentBlocks is not null,
            DifferentBlocks = (uint)(regeneration.DifferentBlocks ?? 0),
            Problem = regeneration.Problem ?? string.Empty,
        };
        if (regeneration.DivergentChunk is { } chunk) message.StageChunk = ToMessage(chunk);
        return message;
    }

    private sealed record SentPicture(GenerationPicture Picture, bool IsSent);

    /// <summary>A client whose window is open.</summary>
    private sealed class Viewer(NetworkConnection connection)
    {
        public readonly NetworkConnection Connection = connection;
        public GenerationViewWatch Watch = new();
        public double Left;
        public double SinceStatus = StatusPeriod;
        public double SincePicture = PicturePeriod;
        public SentPicture? Picture;
        public JobHandle Drawing;
        public Task<ChunkRegeneration>? Regeneration;
    }
}
