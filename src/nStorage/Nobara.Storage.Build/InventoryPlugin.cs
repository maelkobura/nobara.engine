// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Xml.Linq;
using Nobara.ResourceCompiler.Plugins;
using Content = Nobara.Storage.Schemas.Inventory;

[assembly: ResourcePlugin(typeof(Nobara.Storage.Build.InventoryPlugin))]

namespace Nobara.Storage.Build;

/// <summary>
/// The resource plugin of the type <c>Inventory</c>: the rules that the schema
/// of the type cannot declare.
/// </summary>
/// <remarks>
/// The rules are those that nStorage applies again when it loads the layouts,
/// overrides applied. The tags and the predicates that a layout names are
/// looked up when the game starts.
/// </remarks>
public sealed class InventoryPlugin : ResourcePlugin
{
    /// <summary>The diagnostic of a section whose <c>layout</c>, <c>size</c>, <c>width</c>, and <c>height</c> describe neither a list nor a grid.</summary>
    public const string InvalidShape = LayoutCheck.InvalidShape;

    /// <summary>The diagnostic of the name of a section: its form, or a name used twice.</summary>
    public const string InvalidName = LayoutCheck.InvalidName;

    /// <summary>The diagnostic of a <c>&lt;Slot&gt;</c>: outside the list, written twice, or in a grid.</summary>
    public const string InvalidSlot = LayoutCheck.InvalidSlot;

    /// <summary>The diagnostic of a rule: the form of a tag or of the name of a predicate.</summary>
    public const string InvalidFilter = LayoutCheck.InvalidFilter;

    /// <summary>The diagnostic of an inventory with more slots than <see cref="InventoryLayout.MaxSlots"/>.</summary>
    public const string TooManySlots = LayoutCheck.TooManySlots;

    /// <inheritdoc/>
    public override IReadOnlyCollection<string> ResourceTypes { get; } = ["Inventory"];

    /// <inheritdoc/>
    public override void Validate(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (LayoutProblem problem in LayoutCheck.Check(context.Parse(Content.Parser)))
        {
            context.Error(problem.Code, problem.Message, Find(context.Content, problem.Place));
        }
    }

    // The closest node to the problem that exists.
    private static XObject Find(XElement content, LayoutPlace place)
    {
        XElement current = content;
        foreach ((string name, int index) in new[] { ("Section", place.Section), ("Slot", place.Slot), (place.Element ?? string.Empty, place.Index) })
        {
            if (name.Length > 0 && index >= 0 && current.Elements(name).ElementAtOrDefault(index) is { } next)
            {
                current = next;
            }
        }

        if (place.Attribute is not { } attribute)
        {
            return current;
        }

        return (XObject?)current.Attribute(attribute) ?? current.Element(char.ToUpperInvariant(attribute[0]) + attribute[1..]) ?? current;
    }
}
