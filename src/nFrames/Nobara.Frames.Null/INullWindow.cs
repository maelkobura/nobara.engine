// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Frames.Null;

/// <summary>
/// The window of the null backend, as tests and scripted clients drive it.
/// A module resolves it with <c>context.Resolve&lt;INullWindow&gt;()</c>,
/// after declaring a dependency on <c>nobara.frames.null</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each call queues an event as if it came from the operating system. nFrames
/// receives the queued events at the start of the next frame, in the order
/// they were queued, and handles them as it handles those of any backend: it
/// updates the window, calls its subscribers, hands a close request to the
/// context, and fills the raw input of the frame.
/// </para>
/// <para>
/// Every member can be called from any thread. An event queued while the
/// backend waits between two frames ends the wait.
/// </para>
/// </remarks>
public interface INullWindow
{
    /// <summary>
    /// Gets whether nFrames uses the null backend: from the start of nFrames
    /// on, until it is released. When nFrames uses another backend, queued
    /// events are never delivered.
    /// </summary>
    bool InUse { get; }

    /// <summary>Resizes the window, as the player or the operating system would.</summary>
    /// <param name="size">The new size, in logical units.</param>
    /// <param name="scale">The number of pixels per logical unit.</param>
    /// <exception cref="ArgumentOutOfRangeException">A dimension or the scale is not positive.</exception>
    void Resize(WindowSize size, float scale = 1f);

    /// <summary>Gives the keyboard focus to the window, or takes it away.</summary>
    /// <param name="focused"><see langword="true"/> to give it.</param>
    void SetFocus(bool focused);

    /// <summary>Minimizes the window, or restores it.</summary>
    /// <param name="minimized"><see langword="true"/> to minimize it.</param>
    void SetMinimized(bool minimized);

    /// <summary>Asks to close the window, as the close button of a real window would.</summary>
    void RequestClose();

    /// <summary>Reports an event of the life cycle of the application.</summary>
    /// <param name="kind">
    /// <see cref="WindowEventKind.Suspending"/>, <see cref="WindowEventKind.Resumed"/>,
    /// <see cref="WindowEventKind.SurfaceLost"/>, or <see cref="WindowEventKind.SurfaceRecreated"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not an event of the life cycle.</exception>
    void SendLifecycle(WindowEventKind kind);

    /// <summary>Queues a raw input event.</summary>
    /// <param name="e">The event, made with the factory methods of <see cref="RawInputEvent"/>.</param>
    /// <param name="text">The characters of a text or composition event; <see langword="null"/> for the others.</param>
    void Input(RawInputEvent e, string? text = null);

    /// <summary>Queues a key going down or up.</summary>
    /// <param name="scancode">The physical key.</param>
    /// <param name="down"><see langword="true"/> for a key going down.</param>
    /// <param name="modifiers">The modifier keys held.</param>
    void Key(Scancode scancode, bool down, KeyModifiers modifiers = KeyModifiers.None);

    /// <summary>Queues typed text.</summary>
    /// <param name="text">The characters.</param>
    void Text(string text);
}
