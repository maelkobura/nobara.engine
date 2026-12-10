// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Tests;

public sealed class OfflineIdentityTests
{
    [Fact]
    public void Matches_a_reference_implementation_of_name_based_uuids()
    {
        // The offline UUID of a player named Notch in Minecraft, made by UUID.nameUUIDFromBytes in Java.
        Assert.Equal(new Guid("b50ad385-829d-3141-a216-7e7d7539ba7f"), OfflineIdentity.NameUuid("OfflinePlayer:Notch"u8));
    }

    [Theory]
    [InlineData("Ada", "f328bd23-48ec-31fe-b7cb-0e316c215033")]
    [InlineData("ada", "bca79f87-033f-3946-acb9-37d5a00b4c00")]
    [InlineData("Player", "118477d7-c9ef-39de-a68e-7a02dcdd59a3")]
    public void Derives_a_fixed_version_3_uuid_from_the_name(string name, string expected)
    {
        Guid uuid = OfflineIdentity.DeriveUuid(name);

        Assert.Equal(new Guid(expected), uuid);
        Assert.Equal(3, uuid.Version);
        Assert.Equal(OfflineIdentity.NameUuid(System.Text.Encoding.UTF8.GetBytes("nobara:offline:" + name)), uuid);
    }

    [Fact]
    public void Gives_the_same_name_the_same_uuid_and_another_case_another_one()
    {
        Assert.Equal(OfflineIdentity.DeriveUuid("Grace"), OfflineIdentity.DeriveUuid("Grace"));
        Assert.NotEqual(OfflineIdentity.DeriveUuid("Grace"), OfflineIdentity.DeriveUuid("grace"));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Ada Lovelace")]
    [InlineData("Ådå_ß")]
    [InlineData("a-player-name-of-exactly-sixty-four-characters-long-for-the-test")]
    public void Accepts_a_valid_name(string name) => Assert.Null(OfflineIdentity.Validate(name));

    [Theory]
    [InlineData("")]
    [InlineData(" Ada")]
    [InlineData("Ada ")]
    [InlineData("\tAda")]
    [InlineData("A\nda")]
    [InlineData("A\u0007da")]
    [InlineData("a-player-name-of-sixty-five-characters-long-one-too-many-for-test")]
    public void Refuses_an_invalid_name(string name) => Assert.NotNull(OfflineIdentity.Validate(name));

    [Fact]
    public void Compares_identities_by_uuid_only()
    {
        var uuid = Guid.NewGuid();
        var before = new PlayerIdentity(uuid, "Ada");
        var after = new PlayerIdentity(uuid, "Ada Lovelace");

        Assert.Equal(before, after);
        Assert.Equal(before.GetHashCode(), after.GetHashCode());
        Assert.NotEqual(before, new PlayerIdentity(Guid.NewGuid(), "Ada"));
        Assert.Contains(uuid.ToString(), before.ToString(), StringComparison.Ordinal);
        Assert.False(new PlayerIdentity(Guid.Empty, "Ada").IsValid);
        Assert.False(new PlayerIdentity(uuid, string.Empty).IsValid);
    }
}
