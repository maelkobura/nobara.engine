// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network.Tests;

public sealed class CompatibilityTests
{
    [Fact]
    public void Accepts_identical_modules_without_naming_any_content()
    {
        ModuleFingerprint[] server = [Module("example.core", "1.0.0", Side.Both, 1), Module("example.client", "1.0.0", Side.Client, 2)];
        ModuleFingerprint[] client = [Module("example.client", "1.0.0", Side.Client, 2), Module("example.core", "1.0.0", Side.Both, 1)];

        Refusal? refusal = Compatibility.Compare(server, client, out string? differentContent);

        Assert.Null(refusal);
        Assert.Null(differentContent);
    }

    [Fact]
    public void Refuses_a_shared_module_of_the_client_that_the_server_lacks()
    {
        ModuleFingerprint[] server = [Module("example.core", "1.0.0", Side.Both, 1)];
        ModuleFingerprint[] client = [Module("example.core", "1.0.0", Side.Both, 1), Module("example.extra", "2.0.0", Side.Both, 3)];

        Refusal? refusal = Compatibility.Compare(server, client, out _);

        Assert.NotNull(refusal);
        Assert.Equal(RefusalReason.ModuleMissing, refusal.Value.Reason);
        Assert.Equal("example.extra", refusal.Value.Subject);
        Assert.Contains("example.extra", refusal.Value.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_a_shared_module_of_the_server_that_the_client_lacks()
    {
        ModuleFingerprint[] server = [Module("example.core", "1.0.0", Side.Both, 1), Module("example.extra", "2.0.0", Side.Both, 3)];
        ModuleFingerprint[] client = [Module("example.core", "1.0.0", Side.Both, 1)];

        Refusal? refusal = Compatibility.Compare(server, client, out _);

        Assert.NotNull(refusal);
        Assert.Equal(RefusalReason.ModuleMissing, refusal.Value.Reason);
        Assert.Equal("example.extra", refusal.Value.Subject);
        Assert.Contains("example.extra", refusal.Value.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_a_module_whose_versions_differ_and_names_both_versions()
    {
        ModuleFingerprint[] server = [Module("example.core", "1.2.0", Side.Both, 1)];
        ModuleFingerprint[] client = [Module("example.core", "1.3.0", Side.Both, 1)];

        Refusal? refusal = Compatibility.Compare(server, client, out _);

        Assert.NotNull(refusal);
        Assert.Equal(RefusalReason.ModuleVersionMismatch, refusal.Value.Reason);
        Assert.Equal("example.core", refusal.Value.Subject);
        Assert.Contains("1.2.0", refusal.Value.Message, StringComparison.Ordinal);
        Assert.Contains("1.3.0", refusal.Value.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ignores_modules_that_run_on_one_side_only()
    {
        ModuleFingerprint[] server = [Module("example.core", "1.0.0", Side.Both, 1), Module("example.storage", "4.0.0", Side.Server, 5)];
        ModuleFingerprint[] client = [Module("example.core", "1.0.0", Side.Both, 1), Module("example.hud", "7.0.0", Side.Client, 6)];

        Refusal? refusal = Compatibility.Compare(server, client, out string? differentContent);

        Assert.Null(refusal);
        Assert.Null(differentContent);
    }

    [Fact]
    public void Names_the_shared_module_whose_content_differs_without_refusing()
    {
        ModuleFingerprint[] server = [Module("example.core", "1.0.0", Side.Both, 1), Module("example.blocks", "1.0.0", Side.Both, 2)];
        ModuleFingerprint[] client = [Module("example.core", "1.0.0", Side.Both, 1), Module("example.blocks", "1.0.0", Side.Both, 9)];

        Refusal? refusal = Compatibility.Compare(server, client, out string? differentContent);

        Assert.Null(refusal);
        Assert.Equal("example.blocks", differentContent);
    }

    [Fact]
    public void Names_a_resource_whose_hash_differs()
    {
        ResourceFingerprint[] server = [new("example:stone", 1), new("example:dirt", 2)];
        ResourceFingerprint[] client = [new("example:stone", 1), new("example:dirt", 3)];

        Refusal refusal = Compatibility.CompareResources("example.blocks", server, client);

        Assert.Equal(RefusalReason.ContentMismatch, refusal.Reason);
        Assert.Equal("example:dirt", refusal.Subject);
        Assert.Contains("example.blocks", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_a_resource_that_only_the_server_has()
    {
        ResourceFingerprint[] server = [new("example:stone", 1), new("example:dirt", 2)];
        ResourceFingerprint[] client = [new("example:stone", 1)];

        Refusal refusal = Compatibility.CompareResources("example.blocks", server, client);

        Assert.Equal(RefusalReason.ContentMismatch, refusal.Reason);
        Assert.Equal("example:dirt", refusal.Subject);
        Assert.Contains("on the server but not on the client", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_a_resource_that_only_the_client_has()
    {
        ResourceFingerprint[] server = [new("example:stone", 1)];
        ResourceFingerprint[] client = [new("example:stone", 1), new("example:sand", 4)];

        Refusal refusal = Compatibility.CompareResources("example.blocks", server, client);

        Assert.Equal(RefusalReason.ContentMismatch, refusal.Reason);
        Assert.Equal("example:sand", refusal.Subject);
        Assert.Contains("on the client but not on the server", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_the_module_when_the_same_resources_come_in_another_order()
    {
        ResourceFingerprint[] server = [new("example:stone", 1), new("example:dirt", 2)];
        ResourceFingerprint[] client = [new("example:dirt", 2), new("example:stone", 1)];

        Refusal refusal = Compatibility.CompareResources("example.blocks", server, client);

        Assert.Equal(RefusalReason.ContentMismatch, refusal.Reason);
        Assert.Equal("example.blocks", refusal.Subject);
    }

    private static ModuleFingerprint Module(string id, string version, Side side, byte content)
    {
        byte[] fingerprint = new byte[32];
        fingerprint[0] = content;
        return new ModuleFingerprint(id, version, side, fingerprint);
    }
}
