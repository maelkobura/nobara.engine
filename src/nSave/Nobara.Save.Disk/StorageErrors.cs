// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Save.Disk;

/// <summary>Turns the exceptions of the file system into the named failures of the storage contract.</summary>
internal static class StorageErrors
{
    /// <summary>Runs an action on a file, turning its exceptions into a <see cref="StorageException"/>.</summary>
    /// <param name="path">The file, for the message.</param>
    /// <param name="action">The action.</param>
    public static void Run(string path, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Wrap(path, exception);
        }
    }

    /// <summary>Runs a function on a file, turning its exceptions into a <see cref="StorageException"/>.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="path">The file, for the message.</param>
    /// <param name="function">The function.</param>
    /// <returns>The result.</returns>
    public static T Run<T>(string path, Func<T> function)
    {
        try
        {
            return function();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Wrap(path, exception);
        }
    }

    /// <summary>Wraps an exception of the file system.</summary>
    /// <param name="path">The file, for the message.</param>
    /// <param name="exception">The exception.</param>
    /// <returns>The exception of the storage contract.</returns>
    public static StorageException Wrap(string path, Exception exception)
    {
        StorageFailure failure = Classify(exception);
        string what = failure switch
        {
            StorageFailure.OutOfSpace => "the disk is full",
            StorageFailure.AccessDenied => "access is denied",
            _ => exception.Message,
        };
        return new StorageException(failure, $"'{path}': {what}.", exception);
    }

    /// <summary>Tells which failure an exception of the file system is.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>The failure.</returns>
    public static StorageFailure Classify(Exception exception)
    {
        if (exception is UnauthorizedAccessException)
        {
            return StorageFailure.AccessDenied;
        }

        // ERROR_HANDLE_DISK_FULL and ERROR_DISK_FULL on Windows, ENOSPC and EDQUOT elsewhere.
        int code = exception.HResult & 0xFFFF;
        bool windows = OperatingSystem.IsWindows();
        bool full = windows ? code is 0x27 or 0x70 : code is 28 or 122;
        return full ? StorageFailure.OutOfSpace : StorageFailure.IOError;
    }
}
