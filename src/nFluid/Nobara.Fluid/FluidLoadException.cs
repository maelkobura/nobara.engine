// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Core;

namespace Nobara.Fluid;

/// <summary>One reason why the fluids cannot be loaded.</summary>
/// <param name="ObjectId">The object identifier of the resource.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="Source">Where the resource is written.</param>
public sealed record FluidProblem(string ObjectId, string Message, SourcePosition Source)
{
    /// <summary>Returns the problem as a compiler writes it.</summary>
    /// <returns>For example <c>fluids.nof(3,5): fluid:example.water: ...</c>.</returns>
    public override string ToString() =>
        string.IsNullOrEmpty(Source.File) ? $"{ObjectId}: {Message}" : $"{Source}: {ObjectId}: {Message}";
}

/// <summary>
/// Thrown when the fluids cannot be loaded: an override broke a rule, or
/// there are more than a cell can name. The start of the context fails.
/// </summary>
public sealed class FluidLoadException : Exception
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="problems">Every problem found, at least one.</param>
    public FluidLoadException(IReadOnlyList<FluidProblem> problems)
        : base(Describe(problems))
    {
        Problems = problems;
    }

    /// <summary>Gets every problem found.</summary>
    public IReadOnlyList<FluidProblem> Problems { get; }

    private static string Describe(IReadOnlyList<FluidProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var text = new StringBuilder("The fluids cannot be loaded:");
        foreach (FluidProblem problem in problems)
        {
            text.AppendLine().Append("- ").Append(problem.ToString());
        }

        return text.ToString();
    }
}
