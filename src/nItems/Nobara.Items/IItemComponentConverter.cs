// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;

namespace Nobara.Items;

/// <summary>
/// Converts the values of an item component type to and from a protobuf
/// message. The same message carries the value to the disk and over the
/// network, so a component type gives one message for both.
/// </summary>
/// <remarks>
/// The converter may run in a job, away from the loop thread: it reads only
/// its arguments, never the state of a module or of the context.
/// </remarks>
/// <typeparam name="T">The type of the values.</typeparam>
/// <typeparam name="TMessage">The protobuf message that carries a value.</typeparam>
public interface IItemComponentConverter<T, TMessage>
    where T : notnull
    where TMessage : IMessage<TMessage>, new()
{
    /// <summary>Converts a value to its message.</summary>
    /// <param name="value">The value.</param>
    /// <returns>A message that <see cref="Read"/> turns back into an equal value.</returns>
    TMessage Write(T value);

    /// <summary>Converts a message back to a value.</summary>
    /// <param name="message">The message.</param>
    /// <param name="version">
    /// The version of the component type that wrote the message, from 1 on.
    /// It can be older than the current version: the converter then upgrades
    /// the value.
    /// </param>
    /// <returns>The value.</returns>
    T Read(TMessage message, uint version);
}
