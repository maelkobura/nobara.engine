// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Frames.Null;

/// <summary>
/// The window of the null backend: sizes and states that only the queued
/// events and the display requests of nFrames change, on no display.
/// </summary>
internal sealed class NullWindow(string title, WindowSize size) : IBackendWindow
{
    private WindowSize _windowed = size;
    private float _scale = 1f;
    private WindowMode _mode;

    public string Title { get; private set; } = title;

    public WindowSize Size { get; private set; } = size;

    public WindowSize PixelSize { get; private set; } = size;

    public int Monitor => 0;

    public bool HasFocus { get; set; } = true;

    public bool IsMinimized { get; set; }

    public bool HasDisplay => false;

    public NativeSurface Surface => default;

    public IOpenGLSurface? OpenGL => null;

    /// <summary>Gets whether the window was destroyed.</summary>
    public bool Disposed { get; private set; }

    public void SetTitle(string title) => Title = title;

    public string? ApplyDisplay(in DisplayRequest request)
    {
        _mode = request.Mode;
        WindowSize size = request.Mode switch
        {
            WindowMode.Windowed => _windowed,
            WindowMode.Borderless => new WindowSize(NullBackend.Display.Bounds.Width, NullBackend.Display.Bounds.Height),
            _ => new WindowSize(request.Exclusive.Width, request.Exclusive.Height),
        };
        SetSize(size);
        return null;
    }

    /// <summary>Changes the size and the scale, as a resize from the operating system would.</summary>
    [HotPath]
    public void Resize(WindowSize size, float scale)
    {
        _scale = scale;
        if (_mode == WindowMode.Windowed)
        {
            _windowed = size;
        }

        SetSize(size);
    }

    public void SetCursorVisible(bool visible)
    {
    }

    public void SetCursorShape(CursorShape shape)
    {
    }

    public void SetCursorConfined(bool confined)
    {
    }

    public void SetRelativeMouseMode(bool relative)
    {
    }

    public void SetTextInput(bool active)
    {
    }

    public void SetTextInputArea(WindowRect area, int cursor)
    {
    }

    public void Dispose() => Disposed = true;

    [HotPath]
    private void SetSize(WindowSize size)
    {
        Size = size;
        PixelSize = new WindowSize((int)MathF.Round(size.Width * _scale), (int)MathF.Round(size.Height * _scale));
    }
}
