// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The inputs of the players: what a client wants at each tick, numbered by
/// tick and carried to the server, and the clock of the client that keeps
/// those numbers ahead of the server. Reach it with
/// <see cref="INetwork.Inputs"/>.
/// </summary>
/// <remarks>
/// <para>
/// A module, the controller of the player, declares the type of the inputs at
/// its initialization, on both sides, with <see cref="Declare{TInput}"/>. Each
/// tick, the client gives the input of that tick with
/// <see cref="Submit{TInput}"/>; nNetwork sends it with the inputs of the last
/// ticks the server has not acknowledged, so that a lost packet costs nothing.
/// The server keeps a small queue for each client and gives the input of the
/// tick that runs with <see cref="TryGet{TInput}"/>; when one is missing, it
/// repeats the last one received.
/// </para>
/// <para>
/// The simulation of a client runs ahead of the server, by about half the
/// round trip and a margin, so that the input of tick T reaches the server
/// before the server runs T. The server tells each client how early its
/// inputs arrive, and the client speeds up or slows down its ticks a little
/// to keep that margin. <see cref="Tick"/> is the number of the tick on the
/// network: on a client, it differs from the tick of the context.
/// </para>
/// <para>
/// The inputs need the game time module, which runs the ticks: without it,
/// <see cref="IsAvailable"/> is <see langword="false"/> and
/// <see cref="Declare{TInput}"/> throws. Use the service on the loop thread
/// of the context.
/// </para>
/// </remarks>
public interface INetworkInputs
{
    /// <summary>
    /// The qualified name of the stage of the inputs, which nNetwork inserts in
    /// the tick: on a server, before <c>Intents</c>, where the input of each
    /// client for the tick is put in place; on a client, after
    /// <c>Intents</c>, once the controller of the player wrote the input.
    /// </summary>
    const string Stage = "nobara.network.inputs";

    /// <summary>The qualified name of the tick system of the stage that moves the queues of a server to the tick that starts. A system that reads the inputs in the stage runs after it.</summary>
    const string QueueSystem = "nobara.network.inputs.queues";

    /// <summary>Gets whether the inputs work in this context: the game time module is active.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Gets the number of the tick that runs, or of the last tick that ran, on
    /// the network. On a server, it is the tick of the context. On a client,
    /// it is ahead of the server and set once the clock is synchronized; 0
    /// before.
    /// </summary>
    ulong Tick
    {
        [HotPath]
        get;
    }

    /// <summary>
    /// Gets whether the clock of this client is synchronized with its server,
    /// so that <see cref="Submit{TInput}"/> sends. Always
    /// <see langword="true"/> on a server.
    /// </summary>
    bool IsSynchronized { get; }

    /// <summary>Gets what the clock of this client measures; all zero on a server.</summary>
    ClientClockStatistics Clock { get; }

    /// <summary>
    /// Declares the type of the inputs, at the initialization of the module
    /// that writes them, with the same name on both sides. A context has one
    /// type of inputs.
    /// </summary>
    /// <typeparam name="TInput">A struct marked <see cref="NetSerializableAttribute"/>: the state the player wants at a tick, such as a movement and held buttons.</typeparam>
    /// <param name="name">The name of the type, unique in the distribution, starting with the short name of the module, such as <c>example.move</c>.</param>
    /// <returns>The declared type.</returns>
    /// <exception cref="InvalidOperationException">The inputs are not available, a type is declared already, or the declarations are closed.</exception>
    /// <exception cref="ArgumentException">The name is empty, or a message type has it already.</exception>
    InputType<TInput> Declare<TInput>(string name)
        where TInput : unmanaged, INetSerializable<TInput>;

    /// <summary>
    /// Gives the input of the tick that runs, on a client, during that tick,
    /// such as in the stage where the controller of the player writes it. A
    /// second call in the same tick replaces the first. nNetwork sends it at
    /// the end of the frame, and keeps it as the server reads it: quantized,
    /// which <see cref="TryGetSubmitted"/> gives back.
    /// </summary>
    /// <typeparam name="TInput">The type of the inputs.</typeparam>
    /// <param name="type">The declared type.</param>
    /// <param name="input">The input.</param>
    /// <returns><see langword="false"/> when the input is not sent: this context is not the client of a connection, or its clock is not synchronized yet.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> was not declared by this context.</exception>
    [HotPath]
    bool Submit<TInput>(InputType<TInput> type, in TInput input)
        where TInput : unmanaged, INetSerializable<TInput>;

    /// <summary>
    /// Gets, on a client, the input it submitted for exactly a tick on the
    /// network, while it is still kept: the last 64 ticks up to the newest
    /// submitted. A prediction replays with them the ticks its server has not
    /// confirmed yet. Unlike the server, the client never repeats an input: a
    /// tick without one gives <see langword="false"/>.
    /// </summary>
    /// <typeparam name="TInput">The type of the inputs.</typeparam>
    /// <param name="type">The declared type.</param>
    /// <param name="tick">The number of the tick on the network, as <see cref="Tick"/> gave it when the input was submitted.</param>
    /// <param name="input">The input; the last one submitted in that tick, or the default value when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when no input was submitted for that tick, the tick is too old to be kept, the connection ended, or this context is a server.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> was not declared by this context.</exception>
    [HotPath]
    bool TryGetSubmitted<TInput>(InputType<TInput> type, ulong tick, out TInput input)
        where TInput : unmanaged, INetSerializable<TInput>;

    /// <summary>
    /// Gets, on a server, the input of a client for the tick that runs: the
    /// one the client sent for that tick, or the last one received when it is
    /// missing.
    /// </summary>
    /// <typeparam name="TInput">The type of the inputs.</typeparam>
    /// <param name="type">The declared type.</param>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="input">The input; the default value when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when the client has sent no input yet, or this context is not a server.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> was not declared by this context.</exception>
    [HotPath]
    bool TryGet<TInput>(InputType<TInput> type, NetworkConnection connection, out TInput input)
        where TInput : unmanaged, INetSerializable<TInput>;

    /// <summary>Gets, on a server, what happened to the inputs of a client.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <returns>The measurements; all zero for a connection that sent no input, or on a client.</returns>
    InputStatistics GetStatistics(NetworkConnection connection);
}

/// <summary>The type of the inputs of a context, declared with <see cref="INetworkInputs.Declare{TInput}"/>.</summary>
/// <typeparam name="TInput">The struct of an input.</typeparam>
public sealed class InputType<TInput>
    where TInput : unmanaged, INetSerializable<TInput>
{
    internal InputType(string name, object owner)
    {
        Name = name;
        Owner = owner;
    }

    /// <summary>Gets the name of the type.</summary>
    public string Name { get; }

    /// <summary>Gets the inputs of the context that declared it.</summary>
    internal object Owner { get; }

    /// <inheritdoc/>
    public override string ToString() => $"input type '{Name}'";
}

/// <summary>What a server measured about the inputs of one client.</summary>
/// <param name="Received">The inputs received in time for their tick, each counted once.</param>
/// <param name="Repeated">The ticks that ran without the input of the client, with the last one received repeated.</param>
/// <param name="Late">The packets that arrived after the server ran all their ticks.</param>
/// <param name="Rejected">The inputs too far ahead of the server to be queued.</param>
/// <param name="Queued">The inputs waiting for their tick now.</param>
/// <param name="NewestTick">The newest tick of an input received, or 0.</param>
public readonly record struct InputStatistics(
    long Received,
    long Repeated,
    long Late,
    long Rejected,
    int Queued,
    ulong NewestTick);

/// <summary>What the clock of a client measured.</summary>
/// <param name="RoundTripTime">The round trip to the server, as the transport measures it.</param>
/// <param name="Lead">How many ticks before their tick the inputs reach the server, smoothed: the clock keeps it near its target.</param>
/// <param name="TargetLead">The lead the clock aims for, in ticks.</param>
/// <param name="Cadence">The factor on the speed of the ticks that the clock applies now: below 1, it slows down to lose lead.</param>
/// <param name="Jumps">How many times the clock jumped to a new tick number, the first synchronization included.</param>
public readonly record struct ClientClockStatistics(
    TimeSpan RoundTripTime,
    double Lead,
    double TargetLead,
    double Cadence,
    long Jumps);
