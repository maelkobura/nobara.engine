// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>Runs alone: it counts the allocations of every thread, the workers of the jobs that write the snapshots included.</summary>
[CollectionDefinition(nameof(AllocationTests), DisableParallelization = true)]
public sealed class AllocationCollection
{
}

[Collection(nameof(AllocationTests))]
public sealed class AllocationTests
{
    [Fact]
    public void Steady_replication_allocates_nothing()
    {
        using var session = ReplicationSession.Start();
        var pigs = new EntityId[200];
        for (int i = 0; i < pigs.Length; i++)
        {
            pigs[i] = session.Spawn(ReplicationEngine.PigId, WorldPosition.FromBlocks(i % 20, 0, i / 20));
        }

        session.PumpUntil(() => Received(session.Client).Entities == pigs.Length);
        int frame = 0;
        void Step()
        {
            frame++;
            for (int p = 0; p < pigs.Length; p++)
            {
                EntityId pig = pigs[p];
                session.Server.World.Write(pig, session.Server.Game.Health).Mood = frame % 100;
                WorldPosition position = session.Server.World.Read(pig, session.Server.Game.Worlds.WorldTransform).Position.Offset(new System.Numerics.Vector3(0.01f, 0, 0));
                Move(session, pig, position);

                // Some carry a box, as grids do: one of a cell, or one of many cells, which takes the other path.
                if (p % 4 == 0)
                {
                    float length = p % 8 == 0 ? 2 : 5 * WorldPosition.ChunkSize;
                    session.Server.Entities.SetBounds(DimensionId.Default, pig, position, position.Offset(new System.Numerics.Vector3(length, 2, 2)));
                }
            }

            session.Frame();
        }

        for (int i = 0; i < 120; i++)
        {
            Step();
        }

        // A collection or a lazy initialization of the runtime may land in a round: up to ten rounds.
        long server = 0, client = 0, receipt = 0;
        TestGame.CountEveryThread = true;
        try
        {
            for (int round = 0; round < 10; round++)
            {
                Measure(session, true);
                for (int i = 0; i < 30; i++)
                {
                    Step();
                }

                Measure(session, false);
                server = session.Server.Game.Allocated;
                client = session.Client.Game.Allocated;
                receipt = session.Client.Game.ReceiptAllocated;
                if (server == 0 && client == 0 && receipt == 0)
                {
                    break;
                }
            }
        }
        finally
        {
            TestGame.CountEveryThread = false;
        }

        Assert.True(server == 0 && client == 0 && receipt == 0, $"server {server}, client {client}, receipt {receipt}");
    }

    private static void Measure(ReplicationSession session, bool on)
    {
        foreach (ReplicationEngine engine in session.Clients.Append(session.Server))
        {
            if (on)
            {
                engine.Game.Allocated = 0;
                engine.Game.ReceiptAllocated = 0;
            }

            engine.Game.Measuring = on;
        }
    }

    private static void Move(ReplicationSession session, EntityId entity, WorldPosition position)
    {
        ref WorldTransform transform = ref session.Server.World.Write(entity, session.Server.Game.Worlds.WorldTransform);
        transform = transform with { Position = position };
    }

    private static EntityReceiveStatistics Received(ReplicationEngine client)
    {
        Assert.True(client.Entities.TryGetReceiveStatistics(out EntityReceiveStatistics statistics));
        return statistics;
    }
}
