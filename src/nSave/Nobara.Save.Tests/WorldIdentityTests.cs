// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Tests;

/// <summary>The UUID of a world, given to the server so that it sends it to its clients.</summary>
public sealed class WorldIdentityTests : IDisposable
{
    private readonly SaveHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void TheServerReceivesTheUuidOfItsWorldUntilTheRegistrationEnds()
    {
        _harness.Backends.Add(new MemoryStorageBackend());
        _harness.Modules.Add((NetworkModule.ModuleId, typeof(NetworkModule)));
        using Engine engine = _harness.Start();
        var world = new Guid("9a8b7c6d-5e4f-4a3b-8c2d-1e0f9a8b7c6d");
        INetworkPlayers players = _harness.Context.Resolve<INetwork>().Players;

        using (IDisposable? registration = NetworkWorldIdentity.Publish(_harness.Context, world))
        {
            Assert.NotNull(registration);
            Assert.Equal(world, players.WorldId);
        }

        Assert.Equal(Guid.Empty, players.WorldId);
    }

    [Fact]
    public void WithoutTheNetworkThereIsNothingToGive()
    {
        _harness.Backends.Add(new MemoryStorageBackend());
        using Engine engine = _harness.Start();

        Assert.Null(NetworkWorldIdentity.Publish(_harness.Context, Guid.NewGuid()));
    }
}
