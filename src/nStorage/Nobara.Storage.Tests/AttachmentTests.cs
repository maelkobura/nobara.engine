// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Save;
using Nobara.Save.Disk;
using Nobara.Save.Tests.Support;
using Nobara.Storage.Tests.Support;

namespace Nobara.Storage.Tests;

/// <summary>The inventories of the owners, in the memory backend.</summary>
public sealed class AttachmentTests : AttachmentSuite
{
    protected override IStorageBackend Backend { get; } = new MemoryStorageBackend();
}

/// <summary>The inventories of the owners, in real files.</summary>
public sealed class DiskAttachmentTests : AttachmentSuite, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-attachment-tests", Guid.NewGuid().ToString("N"));
    private DiskStorageBackend? _backend;

    protected override IStorageBackend Backend => _backend ??= new DiskStorageBackend(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
