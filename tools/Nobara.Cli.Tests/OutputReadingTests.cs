// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Cli.Tests;

/// <summary>The tests that take every thread of the thread pool: no other test runs meanwhile.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class StarvedThreadPoolCollection
{
    public const string Name = "starved thread pool";
}

/// <summary>
/// <c>nobara test</c> reads the output of its processes while the thread
/// pool of the tool has no free thread: a game blocks on a full pipe, and must
/// not wait for the pool to grow.
/// </summary>
[Collection(StarvedThreadPoolCollection.Name)]
public sealed class OutputReadingTests : IDisposable
{
    private readonly GameFolder _game = new();

    public OutputReadingTests()
    {
        _game.Project("""<Local path="src/Example.Mobs" />""").Engine("""<Loop tickRate="20"><Phase name="Simulation" fixed="true" /></Loop>""").Build();
        _game.Module("src/Example.Mobs", "Example.Mobs");
        TestCommandTests.InstallFake(_game, "server", "Example GameServer.exe");
    }

    public void Dispose() => _game.Dispose();

    [Fact]
    public void Reads_a_flood_of_output_while_the_thread_pool_is_busy()
    {
        _game.Write("scenarios/flood/scenario.nobara", """
            <NobaraScenario format="1">
            <Timeout>30</Timeout>
            <Run>
              <Process name="server" target="server">
                <Environment name="FAKE_FLOOD" value="2000" />
                <Expect>flood written</Expect>
              </Process>
            </Run>
            </NobaraScenario>
            """);

        ThreadPool.GetMaxThreads(out int workers, out int ports);
        ThreadPool.GetMinThreads(out int minimum, out _);
        using var release = new ManualResetEventSlim();
        int started = 0;
        CliResult result;
        try
        {
            // Every worker the pool may have is busy until the run ends: the test runner holds some,
            // blockers take the others, and the last blockers wait in the queue.
            Assert.True(ThreadPool.SetMaxThreads(minimum, ports));
            for (int i = 0; i < minimum; i++)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Interlocked.Increment(ref started);
                    release.Wait();
                });
            }

            Assert.True(SpinWait.SpinUntil(() => ThreadPool.PendingWorkItemCount > 0 || Volatile.Read(ref started) == minimum, TimeSpan.FromSeconds(30)));
            Thread.Sleep(500);

            // On a thread of its own, so that a run stuck on the starved pool fails the test instead of hanging it.
            CliResult? run = null;
            var runner = new Thread(() => run = _game.Run("test", "--no-build", "flood"));
            runner.Start();
            bool ended = runner.Join(TimeSpan.FromSeconds(60));
            release.Set();
            runner.Join();
            Assert.True(ended, "the run did not end while the thread pool was busy");
            result = run!;
        }
        finally
        {
            release.Set();
            ThreadPool.SetMaxThreads(workers, ports);
        }

        Assert.True(result.ExitCode == 0, result.ToString());
        Assert.Contains("flood written", _game.Read("out/test/flood/server.log"), StringComparison.Ordinal);
    }
}
