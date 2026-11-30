// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Frames;

// The events nFrames emits on the event bus, in the contract assembly of
// nFrames: a module listens to them without depending on nFrames.

/// <summary>
/// Emitted on the event bus when the window gains or loses the keyboard focus,
/// for a game that pauses when the player leaves it.
/// </summary>
/// <param name="HasFocus"><see langword="true"/> when the window got the focus.</param>
public readonly record struct WindowFocusChanged(bool HasFocus);

/// <summary>
/// Emitted on the event bus when a close of the window was requested and no
/// handler of <c>IWindowSystem.SubscribeCloseRequested</c> cancelled
/// it, just before nFrames hands the stop request to the context.
/// </summary>
/// <remarks>
/// It only informs: to keep the window open, cancel the
/// <c>CloseRequest</c> through <c>IWindowSystem</c>.
/// </remarks>
public readonly record struct WindowCloseRequested;
