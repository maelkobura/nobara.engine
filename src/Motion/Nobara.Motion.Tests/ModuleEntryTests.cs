// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;
using Nobara.Core;

namespace Nobara.Motion.Tests;

/// <summary>
/// The core creates a module from the entry class its assembly names: the
/// harness of the other tests creates <see cref="MotionModule"/> itself, and
/// would not see it missing.
/// </summary>
public sealed class ModuleEntryTests
{
    [Fact]
    public void TheAssemblyNamesMotionModuleAsItsEntry()
    {
        ModuleEntryAttribute? entry = typeof(MotionModule).Assembly.GetCustomAttribute<ModuleEntryAttribute>();

        Assert.NotNull(entry);
        Assert.Equal(typeof(MotionModule), entry.ModuleType);
    }
}
