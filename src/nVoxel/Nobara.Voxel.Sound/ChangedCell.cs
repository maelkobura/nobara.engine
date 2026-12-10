// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Voxel.Sound;

/// <summary>A cell of a chunk that changed, as a display event of a server lists it.</summary>
/// <param name="LocalIndex">The index of the cell in its chunk.</param>
/// <param name="OldState">The state before the change, on the client.</param>
/// <param name="NewState">The state after the change, on the client.</param>
[HotPath]
internal readonly record struct ChangedCell(int LocalIndex, uint OldState, uint NewState);
