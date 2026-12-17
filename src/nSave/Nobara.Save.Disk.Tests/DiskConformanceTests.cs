// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Save.Tests.Support;

namespace Nobara.Save.Disk.Tests;

/// <summary>The conformance suite of the storage contract on the disk backend, with small segments so that blobs span several.</summary>
public sealed class DiskConformanceTests : StorageConformanceTests, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-save-disk-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    protected override IStorageBackend CreateBackend(long maxBlobSize = MaxBlobSize) =>
        new DiskStorageBackend(_root, new DiskStorageOptions { SegmentSize = 1024, MaxBlobSize = maxBlobSize });
}
