// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Tests;

public sealed class SessionTableTests
{
    [Fact]
    public void Maps_the_indices_of_a_client_both_ways_and_reports_an_unknown_identifier()
    {
        string[] server = ["block:example.stone", "block:example.dirt", "block:example.grass"];
        string[] local = ["block:example.grass", "block:example.stone", "block:example.sand"];

        SessionTable table = SessionTable.ForClient("example.blocks", server, local, out string? unknown);

        Assert.Equal("block:example.dirt", unknown);
        Assert.Equal("example.blocks", table.Name);
        Assert.Equal(3, table.Count);
        Assert.Equal(3, table.LocalCount);
        Assert.Equal(1, table.ToLocal(0));
        Assert.Equal(-1, table.ToLocal(1));
        Assert.Equal(0, table.ToLocal(2));
        Assert.Equal(2, table.ToServer(0));
        Assert.Equal(0, table.ToServer(1));
        Assert.Equal(-1, table.ToServer(2));
        Assert.Equal("block:example.dirt", table.GetIdentifier(1));
    }

    [Fact]
    public void Reports_no_unknown_identifier_when_the_client_has_every_entry_and_more()
    {
        string[] server = ["a", "b"];
        string[] local = ["b", "c", "a", "d"];

        SessionTable table = SessionTable.ForClient("example.items", server, local, out string? unknown);

        Assert.Null(unknown);
        Assert.Equal(2, table.Count);
        Assert.Equal(4, table.LocalCount);
        Assert.Equal(2, table.ToLocal(0));
        Assert.Equal(0, table.ToLocal(1));
        Assert.Equal(-1, table.ToServer(1));
        Assert.Equal(-1, table.ToServer(3));
    }

    [Fact]
    public void Maps_the_indices_of_a_server_to_themselves()
    {
        SessionTable table = SessionTable.ForServer("example.items", ["a", "b", "c"]);

        Assert.Equal(3, table.Count);
        Assert.Equal(3, table.LocalCount);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(i, table.ToLocal(i));
            Assert.Equal(i, table.ToServer(i));
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void Returns_minus_one_for_an_index_out_of_the_table(int index)
    {
        SessionTable table = SessionTable.ForClient("example.items", ["a", "b", "c"], ["c", "b", "a"], out _);

        Assert.Equal(-1, table.ToLocal(index));
        Assert.Equal(-1, table.ToServer(index));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void Throws_for_the_identifier_of_an_index_out_of_the_table(int index)
    {
        SessionTable table = SessionTable.ForServer("example.items", ["a", "b"]);

        Assert.Throws<ArgumentOutOfRangeException>(() => table.GetIdentifier(index));
    }

    [Fact]
    public void Copies_the_identifiers_of_a_valid_table()
    {
        string[] identifiers = ["a", "b", new string('x', ISessionTables.MaxIdentifierBytes)];

        string[] copy = SessionTable.Snapshot(Registration(() => identifiers));

        Assert.Equal(identifiers, copy);
        Assert.NotSame(identifiers, copy);
    }

    [Fact]
    public void Refuses_an_empty_entry()
    {
        Assert.Throws<InvalidOperationException>(() => SessionTable.Snapshot(Registration(() => ["a", string.Empty])));
    }

    [Fact]
    public void Refuses_a_null_entry()
    {
        Assert.Throws<InvalidOperationException>(() => SessionTable.Snapshot(Registration(() => ["a", null!])));
    }

    [Fact]
    public void Refuses_an_entry_longer_than_the_limit_in_utf8_bytes()
    {
        // 129 characters, but 258 bytes in UTF-8.
        string tooLong = new('é', 129);

        Assert.Throws<InvalidOperationException>(() => SessionTable.Snapshot(Registration(() => [tooLong])));
    }

    [Fact]
    public void Refuses_a_repeated_entry()
    {
        Assert.Throws<InvalidOperationException>(() => SessionTable.Snapshot(Registration(() => ["a", "b", "a"])));
    }

    [Fact]
    public void Refuses_a_provider_that_returns_null()
    {
        Assert.Throws<InvalidOperationException>(() => SessionTable.Snapshot(Registration(() => null!)));
    }

    private static SessionTableRegistration Registration(Func<IReadOnlyList<string>> identifiers) =>
        new(null!, "example.items", identifiers, 0);
}
