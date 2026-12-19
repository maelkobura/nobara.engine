// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Save.Tests.Support;

namespace Nobara.Save.Tests;

/// <summary>Chunks that leave memory and come back, on the memory backend.</summary>
public sealed class LoadingTests : LoadingSuite
{
    protected override IStorageBackend Backend { get; } = new MemoryStorageBackend();
}
