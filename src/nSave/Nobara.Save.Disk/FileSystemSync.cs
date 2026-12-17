// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;

namespace Nobara.Save.Disk;

/// <summary>
/// Makes the entries of folders durable: a file that is created or renamed
/// is only sure to be found after a crash once the folder that holds it is
/// flushed to the medium.
/// </summary>
/// <remarks>
/// On Linux and macOS, a folder is flushed with <c>fsync</c>, as a file is.
/// On Windows, NTFS records the entries of folders in its metadata journal,
/// which flushing a file of the volume writes: there is nothing more to do.
/// </remarks>
internal static partial class FileSystemSync
{
    /// <summary>Flushes the entries of a folder to the medium.</summary>
    /// <param name="folder">The folder.</param>
    /// <exception cref="StorageException">The folder cannot be flushed.</exception>
    public static void FlushFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        int descriptor = Open(folder, 0);
        if (descriptor < 0)
        {
            throw Failure(folder, "cannot be opened");
        }

        try
        {
            if (Sync(descriptor) != 0)
            {
                throw Failure(folder, "cannot be flushed");
            }
        }
        finally
        {
            _ = Close(descriptor);
        }
    }

    /// <summary>
    /// Creates a folder and the folders above it that are missing, and
    /// flushes the folder that holds each one it created.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <exception cref="StorageException">A folder cannot be created or flushed.</exception>
    public static void CreateFolder(string folder)
    {
        string full = Path.GetFullPath(folder);
        var missing = new Stack<string>();
        for (string? current = full; current is not null && !System.IO.Directory.Exists(current); current = Path.GetDirectoryName(current))
        {
            missing.Push(current);
        }

        if (missing.Count == 0)
        {
            return;
        }

        StorageErrors.Run(full, () => System.IO.Directory.CreateDirectory(full));
        while (missing.TryPop(out string? created))
        {
            FlushFolder(Path.GetDirectoryName(created)!);
        }
    }

    private static StorageException Failure(string folder, string what)
    {
        int error = Marshal.GetLastPInvokeError();
        return new StorageException(error is 13 or 1 ? StorageFailure.AccessDenied : StorageFailure.IOError, $"'{folder}' {what} (error {error}).");
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int Sync(int descriptor);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int descriptor);
}
