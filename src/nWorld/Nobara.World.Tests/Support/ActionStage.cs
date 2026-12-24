// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.World.Tests.Support;

/// <summary>What an <see cref="ActionStage"/> does.</summary>
internal delegate void ChunkAction(in StageChunk chunk);

/// <summary>A stage that a test writes in place.</summary>
internal sealed class ActionStage(ChunkAction action) : IGenerationStage
{
    [HotPath]
    public void Run(in StageChunk chunk) => action(chunk);
}
