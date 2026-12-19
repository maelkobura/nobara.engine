// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Save.Tests.Support;

namespace Nobara.Save.Disk.Tests;

/// <summary>Chunks that leave memory and come back, in real files.</summary>
public sealed class DiskLoadingTests : LoadingSuite, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-loading-tests", Guid.NewGuid().ToString("N"));
    private DiskStorageBackend? _backend;

    protected override IStorageBackend Backend => _backend ??= new DiskStorageBackend(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
