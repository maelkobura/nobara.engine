// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Frames.Null;

/// <summary>The names of the configuration keys of nFrames.Null.</summary>
public static class NullSettings
{
    /// <summary>
    /// The highest number of frames per second while the null backend is in
    /// use; 0 for no limit. It applies from the next frame on.
    /// </summary>
    public const string FrameRate = "framesnull.frameRate";
}
