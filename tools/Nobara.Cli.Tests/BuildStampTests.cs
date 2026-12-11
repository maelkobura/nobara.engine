// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler;

namespace Nobara.Cli.Tests;

/// <summary>What tells <c>nobara test</c> that a target is out of date.</summary>
public sealed class BuildStampTests : IDisposable
{
    private readonly GameFolder _game = new();
    private readonly GameFolder _shared = new();

    public void Dispose()
    {
        _game.Dispose();
        _shared.Dispose();
    }

    [Fact]
    public void A_target_is_out_of_date_when_an_input_changes_or_the_kind_of_build_differs()
    {
        _game.Project("""<Local path="src/Example.Mobs" />""").Engine().Build();
        _game.Module("src/Example.Mobs", "Example.Mobs");
        _shared.Module("Example.Shared", "Example.Shared");
        GameFiles files = GameFiles.Read(_game.Root, engine: true, build: true, new DiagnosticBag())!;
        var resolution = new Resolution
        {
            Modules =
            [
                Module(Path.Combine(_game.Root, "src", "Example.Mobs", "Example.Mobs.csproj")),
                Module(Path.Combine(_shared.Root, "Example.Shared", "Example.Shared.csproj")),
            ],
        };

        Assert.False(BuildStamp.IsUpToDate(files, resolution, "server", development: false));
        BuildStamp.Record(files, resolution, "server", development: false);
        Assert.True(BuildStamp.IsUpToDate(files, resolution, "server", development: false));
        Assert.False(BuildStamp.IsUpToDate(files, resolution, "server", development: true));
        Assert.False(BuildStamp.IsUpToDate(files, resolution, "client", development: false));

        // Outputs and scenarios are not inputs.
        _game.Write("out/server/log.txt", "x");
        _game.Write("scenarios/walk/scenario.nobara", "x");
        _game.Write("src/Example.Mobs/obj/cache.txt", "x");
        Assert.True(BuildStamp.IsUpToDate(files, resolution, "server", development: false));

        // A file of a module outside the game is.
        _shared.Write("Example.Shared/Mob.cs", "class Mob;");
        Assert.False(BuildStamp.IsUpToDate(files, resolution, "server", development: false));
        BuildStamp.Record(files, resolution, "server", development: false);
        _game.Write("src/Example.Mobs/Resources/mob.nof", "x");
        Assert.False(BuildStamp.IsUpToDate(files, resolution, "server", development: false));

        BuildStamp.Clear(files, "server");
        Assert.False(BuildStamp.IsUpToDate(files, resolution, "server", development: false));
    }

    private static ResolvedModule Module(string project) => new()
    {
        Manifest = new ResourceCompiler.Manifests.ModuleManifest { Id = Path.GetFileNameWithoutExtension(project) },
        Origin = ModuleOrigin.Local,
        ProjectFile = project,
    };
}
