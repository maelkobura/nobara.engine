// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Game;
using static Nobara.Network.Tests.InputTests;

namespace Nobara.Network.Tests;

/// <summary>The game time of the server, which has authority, and its clients that follow it.</summary>
public sealed class GameTimeSyncTests
{
    [Fact]
    public void The_client_takes_the_clock_of_its_dimension_ahead_of_the_server()
    {
        using var rig = new InputRig();
        rig.SetLatency(TimeSpan.FromMilliseconds(50));
        IGameTime server = ServerTime(rig);
        IGameTime client = ClientTime(rig);
        server.Jump(DimensionId.Default, 5000);
        rig.Run(120);

        // The client lives ahead of the server by the round trip and the margin: so does its clock.
        long ahead = (long)client.GetClock(DimensionId.Default) - (long)server.GetClock(DimensionId.Default);
        long ticksAhead = (long)rig.Client.Network.Inputs.Tick - (long)server.Tick;
        Assert.InRange(ahead, ticksAhead - 2, ticksAhead + 2);
        Assert.True(ahead > 0);
    }

    [Fact]
    public void A_jump_reaches_the_client_at_once()
    {
        using var rig = new InputRig();
        IGameTime server = ServerTime(rig);
        IGameTime client = ClientTime(rig);
        rig.Run(60);
        ulong before = client.GetClock(DimensionId.Default);

        server.Jump(DimensionId.Default, 12_000);
        rig.Run(3);

        Assert.InRange(client.GetClock(DimensionId.Default), before + 12_000, before + 12_010);
    }

    [Fact]
    public void Pause_scale_rate_and_freezes_of_the_server_apply_to_the_client()
    {
        using var rig = new InputRig();
        IGameTime server = ServerTime(rig);
        IGameTime client = ClientTime(rig);
        rig.Run(30);

        server.TickRate = 60;
        server.TimeScale = 2;
        server.SetFrozen(DimensionId.Default, true);
        rig.Run(3);
        Assert.Equal(60, client.TickRate);
        Assert.Equal(2, client.TimeScale);
        Assert.True(client.IsFrozen(DimensionId.Default));

        server.Paused = true;
        rig.Run(3);
        Assert.True(client.Paused);
        ulong tick = client.Tick;
        rig.Run(5);
        Assert.Equal(tick, client.Tick);

        server.Paused = false;
        server.SetFrozen(DimensionId.Default, false);
        rig.Run(3);
        Assert.False(client.Paused);
        Assert.False(client.IsFrozen(DimensionId.Default));
    }

    [Fact]
    public void A_connected_client_has_no_levers_until_it_leaves()
    {
        using var rig = new InputRig(connect: false);
        IGameTime client = ClientTime(rig);

        // Not connected: the context has authority.
        Assert.True(client.HasAuthority);
        client.TimeScale = 1.5;
        client.TimeScale = 1;

        rig.Connect();
        rig.Run(2);
        Assert.False(client.HasAuthority);
        Assert.Throws<InvalidOperationException>(() => client.TimeScale = 2);
        Assert.Throws<InvalidOperationException>(() => client.TickRate = 20);
        Assert.Throws<InvalidOperationException>(() => client.Jump(DimensionId.Default, 10));
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => client.SetFrozen(DimensionId.Default, true));
        Assert.Contains("server", refused.Message, StringComparison.Ordinal);

        rig.Client.Network.Disconnect(rig.Client.Network.Connections[0]);
        rig.Run(3);
        Assert.True(client.HasAuthority);
        client.TimeScale = 2;
        Assert.Equal(2, client.TimeScale);
    }

    [Fact]
    public void The_host_pauses_and_resumes_its_server_through_its_own_lever()
    {
        using var rig = new InputRig();
        IGameTime server = ServerTime(rig);
        IGameTime client = ClientTime(rig);
        rig.Run(30);
        Assert.True(client.CanPause);
        long jumps = rig.Clock.Jumps;

        // The lever asks the server: the client pauses when the server answers.
        client.Paused = true;
        Assert.False(client.Paused);
        rig.Run(3);
        Assert.True(server.Paused);
        Assert.True(client.Paused);
        ulong serverTick = server.Tick;
        ulong clientTick = client.Tick;
        rig.Run(10);
        Assert.Equal(serverTick, server.Tick);
        Assert.Equal(clientTick, client.Tick);

        client.Paused = false;
        rig.Run(3);
        Assert.False(server.Paused);
        Assert.False(client.Paused);

        // The inputs go on reaching the server at their tick, without a jump of the clock.
        int applied = rig.Applied.Count;
        rig.Run(30);
        Assert.True(rig.Applied.Count > applied);
        Assert.Equal(jumps, rig.Clock.Jumps);
        Assert.Equal(0, rig.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void A_server_that_cannot_pause_refuses_the_lever_of_its_host()
    {
        using var rig = new InputRig();
        IGameTime client = ClientTime(rig);
        rig.Run(30);

        using PauseBlock block = ServerTime(rig).BlockPause("a test that forbids it");
        rig.Run(3);
        Assert.False(client.CanPause);
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => client.Paused = true);
        Assert.Contains("server", refused.Message, StringComparison.Ordinal);

        block.Dispose();
        rig.Run(3);
        Assert.True(client.CanPause);
    }

    [Fact]
    public void A_client_of_another_process_cannot_pause_the_server()
    {
        using var rig = new InputRig(encrypt: false, inProcess: false);
        IGameTime server = ServerTime(rig);
        IGameTime client = ClientTime(rig);
        rig.Run(30);

        // The server listens beyond its process: it cannot pause, and says so.
        Assert.False(client.CanPause);
        Assert.Throws<InvalidOperationException>(() => client.Paused = true);

        // A client that asks anyway is rejected: only the host may ask, and a block does not decide that.
        uint id = MessageType.Hash(NetworkGameTime.PauseRequestName);
        rig.SendRaw(id, [1], NetworkChannel.Messages);
        rig.SendRaw(id, [7], NetworkChannel.Messages);
        rig.Run(3);
        Assert.False(server.Paused);
        Assert.Equal(2, rig.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void A_server_keeps_its_levers()
    {
        using var rig = new InputRig();
        IGameTime server = ServerTime(rig);
        rig.Run(5);

        Assert.True(server.HasAuthority);
        server.TimeScale = 3;
        server.Jump(DimensionId.Default, 1);
        Assert.Equal(3, server.TimeScale);
    }

    private static IGameTime ServerTime(InputRig rig) => rig.Server.Probe.Context.Resolve<IGameTime>();

    private static IGameTime ClientTime(InputRig rig) => rig.Client.Probe.Context.Resolve<IGameTime>();
}
