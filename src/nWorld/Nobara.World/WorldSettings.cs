// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.World;

/// <summary>The configuration keys of nWorld.</summary>
public static class WorldSettings
{
    /// <summary>
    /// The number of chunks that nWorld keeps outside the world while it
    /// generates, those that wait to be used again included; a
    /// <c>distribution</c> key. One chunk that needs more of them is generated
    /// all the same.
    /// </summary>
    public const string ProtoChunkLimit = "world.protoChunkLimit";

    /// <summary>The number of stage jobs under way, for each worker thread, from which nWorld starts no other chunk; a <c>distribution</c> key.</summary>
    public const string JobsPerWorker = "world.jobsPerWorker";
}
