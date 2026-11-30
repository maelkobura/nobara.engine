// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Sdk.Tests;

/// <summary>Contract assemblies: the <c>.Contracts</c> project next to a module, which holds its events.</summary>
public sealed class ContractsTests : IDisposable
{
    private const string MobEvents = "namespace Nobara.Mobs; public readonly record struct MobSpawned(int Id);";

    private readonly SdkWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private static string[] Identities(IEnumerable<System.Text.Json.JsonElement> items) =>
        items.Select(i => i.GetProperty("Identity").GetString()!).ToArray();

    [Fact]
    public void Versions_the_contract_assembly_with_its_module_which_references_it()
    {
        string module = _workspace.WriteModule(
            "Nobara.Mobs",
            "<Id>nobara.mobs</Id><Version>2.1.0</Version>",
            "namespace Nobara.Mobs; public static class Spawner { public static MobSpawned Spawn(int id) => new(id); }");
        string contracts = _workspace.WriteAuxiliary("Nobara.Mobs.Contracts", source: MobEvents);

        Evaluation contractsEvaluation = _workspace.Evaluate(contracts, ["NobaraProjectKind", "Version", "PackageVersion", "NobaraEngineAnalyzers"], ["PackageReference"]);
        Evaluation moduleEvaluation = _workspace.Evaluate(module, [], ["ProjectReference"]);
        DotnetResult result = _workspace.Build(module);

        Assert.Equal("Contracts", contractsEvaluation.Property("NobaraProjectKind"));
        Assert.Equal("2.1.0", contractsEvaluation.Property("Version"));
        Assert.Equal("2.1.0", contractsEvaluation.Property("PackageVersion"));
        Assert.Equal("true", contractsEvaluation.Property("NobaraEngineAnalyzers"));
        Assert.Equal(["Nobara.Core"], Identities(contractsEvaluation.Items("PackageReference")));
        Assert.Equal([contracts], Identities(moduleEvaluation.Items("ProjectReference")));
        Assert.True(result.ExitCode == 0, result.Output);
        string assembly = Path.Combine(_workspace.Root, "Nobara.Mobs.Contracts", "bin", "Debug", "net10.0", "Nobara.Mobs.Contracts.dll");
        Assert.Equal(new Version(2, 1, 0, 0), System.Reflection.AssemblyName.GetAssemblyName(assembly).Version);
    }

    [Fact]
    public void Lets_a_module_use_the_events_of_an_optional_dependency_outside_isolation_classes()
    {
        string mobs = _workspace.WriteModule("Nobara.Mobs", "<Id>nobara.mobs</Id><Version>1.0.0</Version>");
        _workspace.WriteAuxiliary("Nobara.Mobs.Contracts", source: MobEvents);
        string arena = _workspace.WriteModule(
            "Nobara.Arena",
            """<Id>nobara.arena</Id><Version>1.0.0</Version><Dependencies><Module id="nobara.mobs" version="^1.0" optional="true" /></Dependencies>""",
            "namespace Nobara.Arena; public static class Score { public static int Of(in Nobara.Mobs.MobSpawned e) => e.Id; }");
        _workspace.MapModules(("nobara.mobs", mobs));

        DotnetResult result = _workspace.Build(arena);

        Assert.True(result.ExitCode == 0, result.Output);
    }

    [Fact]
    public void Refuses_a_contract_assembly_without_a_module_next_to_it()
    {
        string contracts = _workspace.WriteAuxiliary("Nobara.Mobs.Contracts", source: MobEvents);

        string output = _workspace.EvaluateFailure(contracts);

        Assert.Contains("NSDK006", output);
        Assert.Contains("has no module next to it", output);
    }

    [Fact]
    public void Refuses_a_contract_assembly_that_references_a_module()
    {
        _workspace.WriteModule("Nobara.Mobs", "<Id>nobara.mobs</Id><Version>1.0.0</Version>");
        _workspace.WriteModule("Nobara.Lighting", "<Id>nobara.lighting</Id><Version>1.0.0</Version>");
        string contracts = _workspace.WriteAuxiliary(
            "Nobara.Mobs.Contracts",
            """<ItemGroup><ProjectReference Include="..\Nobara.Lighting\Nobara.Lighting.csproj" /></ItemGroup>""",
            MobEvents);

        DotnetResult result = _workspace.Build(contracts);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("error NSDK007", result.Output);
        Assert.Contains("references 'Nobara.Lighting'", result.Output);
    }

    [Fact]
    public void Refuses_a_service_in_a_contract_assembly()
    {
        _workspace.WriteModule("Nobara.Mobs", "<Id>nobara.mobs</Id><Version>1.0.0</Version>");
        string contracts = _workspace.WriteAuxiliary(
            "Nobara.Mobs.Contracts",
            source: MobEvents + " public sealed class MobService { }");

        DotnetResult result = _workspace.Build(contracts);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("error NOB501", result.Output);
    }
}
