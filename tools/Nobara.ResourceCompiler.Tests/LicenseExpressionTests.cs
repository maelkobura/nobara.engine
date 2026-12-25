// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler.Manifests;

namespace Nobara.ResourceCompiler.Tests;

/// <summary>The syntax check of SPDX license expressions.</summary>
public sealed class LicenseExpressionTests
{
    [Theory]
    [InlineData("MPL-2.0")]
    [InlineData("GPL-2.0+")]
    [InlineData("Some-Unknown-License")]
    [InlineData("LicenseRef-Proprietary")]
    [InlineData("MIT OR Apache-2.0")]
    [InlineData("MIT AND BSD-3-Clause OR  Apache-2.0")]
    [InlineData("GPL-2.0-only WITH Classpath-exception-2.0")]
    [InlineData("GPL-2.0+ WITH Classpath-exception-2.0 OR MIT")]
    [InlineData("(MIT)")]
    [InlineData("(MIT OR Apache-2.0) AND LicenseRef-Assets")]
    [InlineData("((MIT OR (Apache-2.0 AND ISC)) AND Zlib)")]
    public void Accepts_a_valid_expression(string text)
    {
        bool valid = LicenseExpression.TryCheck(text, out string error);

        Assert.Equal(string.Empty, error);
        Assert.True(valid);
    }

    [Theory]
    [InlineData("", "the expression is empty")]
    [InlineData("MIT License", "'License' follows 'MIT' without AND, OR, or WITH")]
    [InlineData("MIT (Apache-2.0)", "'(' follows 'MIT' without AND or OR")]
    [InlineData("(MIT) Apache-2.0", "'Apache-2.0' follows ')' without AND or OR")]
    [InlineData("MIT OR", "a license is missing after 'OR'")]
    [InlineData("MIT OR AND ISC", "'AND' appears where a license is expected")]
    [InlineData("AND", "'AND' appears where a license is expected")]
    [InlineData("()", "')' appears where a license is expected")]
    [InlineData("(", "a license is missing after '('")]
    [InlineData("(MIT", "'(' has no matching ')'")]
    [InlineData("MIT)", "')' has no matching '('")]
    [InlineData("MIT and Apache-2.0", "the operator 'and' must be in uppercase")]
    [InlineData("MIT/Apache", "'MIT/Apache' is not a valid license identifier")]
    [InlineData("+", "'+' is not a valid license identifier")]
    [InlineData("GPL-2.0++", "'GPL-2.0++' is not a valid license identifier")]
    [InlineData("LicenseRef-", "'LicenseRef-' is not a valid license reference")]
    [InlineData("DocumentRef-Example:LicenseRef-Example", "'DocumentRef-Example:LicenseRef-Example' is not a valid license identifier")]
    [InlineData("LicenseRef-Example+", "'LicenseRef-Example+' is not a valid license reference")]
    [InlineData("GPL-2.0-only WITH", "a license exception is missing after 'WITH'")]
    [InlineData("GPL-2.0-only WITH (MIT)", "'(' appears where a license exception is expected")]
    [InlineData("GPL-2.0-only WITH Example+", "'Example+' is not a valid license exception identifier")]
    [InlineData("(GPL-2.0-only) WITH Classpath-exception-2.0", "'WITH' must follow a single license, not ')'")]
    public void Explains_why_an_expression_is_invalid(string text, string expected)
    {
        bool valid = LicenseExpression.TryCheck(text, out string error);

        Assert.False(valid);
        Assert.Equal(expected, error);
    }

    [Fact]
    public void Checks_deeply_nested_parentheses_without_overflowing_the_stack()
    {
        const int Depth = 200_000;
        string open = new('(', Depth);
        string close = new(')', Depth);

        Assert.True(LicenseExpression.TryCheck(open + "MIT" + close, out _));
        Assert.False(LicenseExpression.TryCheck(open + "MIT", out _));
    }
}
