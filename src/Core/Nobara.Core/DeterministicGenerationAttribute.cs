// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Core;

/// <summary>
/// Marks an assembly whose code generates the world, so that the engine
/// analyzers report every operation whose result can differ between
/// processors, machines, or runs.
/// </summary>
/// <remarks>
/// On an interface or a class, the attribute marks a contract of world
/// generation: an assembly that implements or derives from it must carry the
/// attribute itself, and the analyzers report the one that does not. The
/// attribute has no effect at run time.
/// </remarks>
/// <example>
/// <code>
/// [assembly: DeterministicGeneration]
/// </code>
/// </example>
[AttributeUsage(
    AttributeTargets.Assembly | AttributeTargets.Interface | AttributeTargets.Class,
    AllowMultiple = false,
    Inherited = false)]
public sealed class DeterministicGenerationAttribute : Attribute
{
}
