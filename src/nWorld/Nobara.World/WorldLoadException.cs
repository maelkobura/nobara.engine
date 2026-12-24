// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Core;

namespace Nobara.World;

/// <summary>One reason why a resource of world generation cannot be loaded.</summary>
/// <param name="ObjectId">The object identifier of the resource.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="Source">Where the resource is written.</param>
public sealed record WorldProblem(string ObjectId, string Message, SourcePosition Source)
{
    /// <summary>Returns the problem as a compiler writes it.</summary>
    /// <returns>For example <c>worlds.nof(3,5): generator:example.worlds.overworld: ...</c>.</returns>
    public override string ToString() =>
        string.IsNullOrEmpty(Source.File) ? $"{ObjectId}: {Message}" : $"{Source}: {ObjectId}: {Message}";
}

/// <summary>
/// Thrown when the biomes or the generators cannot be loaded: an override
/// broke a rule, a type of generator is not registered, or a resource names
/// another that does not exist. The start of the context fails.
/// </summary>
public sealed class WorldLoadException : Exception
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="problems">Every problem found, at least one.</param>
    public WorldLoadException(IReadOnlyList<WorldProblem> problems)
        : base(Describe(problems))
    {
        Problems = problems;
    }

    /// <summary>Gets every problem found.</summary>
    public IReadOnlyList<WorldProblem> Problems { get; }

    private static string Describe(IReadOnlyList<WorldProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var text = new StringBuilder("The resources of world generation cannot be loaded:");
        foreach (WorldProblem problem in problems)
        {
            text.AppendLine().Append("- ").Append(problem.ToString());
        }

        return text.ToString();
    }
}
