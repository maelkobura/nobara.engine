// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nobara.Save.Disk;

/// <summary>
/// The session lock of a world: its file <c>session.lock</c>, held open
/// without sharing while the world is open, so that no other process, and no
/// other backend of this one, opens the world.
/// </summary>
/// <remarks>
/// The system releases the lock when the process ends, even when it crashes:
/// the file of a process that died is taken again by the next opening, with
/// nothing to clean. The file stays in the folder of the world; it records
/// which process holds it, for people who look at the folder.
/// </remarks>
internal sealed class SessionLock : IDisposable
{
    /// <summary>The name of the file in the folder of the world.</summary>
    public const string FileName = "session.lock";

    private readonly SafeFileHandle _handle;

    private SessionLock(SafeFileHandle handle) => _handle = handle;

    /// <summary>Takes the lock of a world.</summary>
    /// <param name="folder">The folder of the world.</param>
    /// <param name="world">The name of the world, for the message.</param>
    /// <returns>The lock, held until it is disposed.</returns>
    /// <exception cref="StorageException">The world is open elsewhere (<see cref="StorageFailure.WorldLocked"/>), or the file cannot be opened.</exception>
    public static SessionLock Acquire(string folder, string world)
    {
        string path = Path.Combine(folder, FileName);
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (IsHeldElsewhere(exception))
        {
            throw new StorageException(StorageFailure.WorldLocked, $"World '{world}' is open in another process.", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw StorageErrors.Wrap(path, exception);
        }

        try
        {
            byte[] holder = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"process {Environment.ProcessId} on {Environment.MachineName}, since {DateTime.UtcNow:O}\n"));
            StorageErrors.Run(path, () =>
            {
                RandomAccess.SetLength(handle, 0);
                RandomAccess.Write(handle, holder, 0);
            });
        }
        catch
        {
            handle.Dispose();
            throw;
        }

        return new SessionLock(handle);
    }

    /// <inheritdoc/>
    public void Dispose() => _handle.Dispose();

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION on Windows; on Linux
    // and macOS, .NET locks a file opened without sharing with flock, which
    // fails with EWOULDBLOCK (11 on Linux, 35 on macOS).
    private static bool IsHeldElsewhere(IOException exception)
    {
        int code = exception.HResult & 0xFFFF;
        return OperatingSystem.IsWindows() ? code is 32 or 33 : code is 11 or 35;
    }
}
