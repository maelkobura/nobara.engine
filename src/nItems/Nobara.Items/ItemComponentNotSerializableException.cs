// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Items;

/// <summary>
/// Thrown when a value of an item component type is written or read as
/// bytes but the type was registered without a converter.
/// </summary>
/// <remarks>
/// Register the type with a converter to save its values and send them over
/// the network: see <see cref="IItemComponentConverter{T, TMessage}"/>.
/// </remarks>
public sealed class ItemComponentNotSerializableException : InvalidOperationException
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="componentName">The qualified name of the component type.</param>
    public ItemComponentNotSerializableException(string componentName)
        : base($"The item component '{componentName}' has no converter: register it with one to save or send its values.")
    {
        ComponentName = componentName;
    }

    /// <summary>Gets the qualified name of the component type.</summary>
    public string ComponentName { get; }
}
