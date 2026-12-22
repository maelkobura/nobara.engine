// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Storage.Schemas;

namespace Nobara.Storage;

/// <summary>Where a problem is in the content of an <c>Inventory</c>: a section, one of its slots, and an attribute.</summary>
/// <param name="Section">The section, from 0, or -1 for the whole content.</param>
/// <param name="Slot">The position of the <c>&lt;Slot&gt;</c> element in the section, or -1.</param>
/// <param name="Element">The filter element at fault, <c>Accept</c> or <c>Refuse</c>, or <see langword="null"/>.</param>
/// <param name="Index">The position of that element among those of the same name.</param>
/// <param name="Attribute">The attribute at fault, or <see langword="null"/>.</param>
internal readonly record struct LayoutPlace(int Section = -1, int Slot = -1, string? Element = null, int Index = 0, string? Attribute = null);

/// <summary>A problem in the content of an <c>Inventory</c>.</summary>
/// <param name="Code">The diagnostic code.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="Place">Where.</param>
internal sealed record LayoutProblem(string Code, string Message, LayoutPlace Place);

/// <summary>
/// The rules of an <c>Inventory</c> that its schema cannot declare. The
/// plugin applies them when the resource is built, and the module when it is
/// loaded, since an override may break them.
/// </summary>
internal static class LayoutCheck
{
    public const string InvalidShape = "NSTO001";
    public const string InvalidName = "NSTO002";
    public const string InvalidSlot = "NSTO003";
    public const string InvalidFilter = "NSTO004";
    public const string TooManySlots = "NSTO005";

    private const string ItemPrefix = "item:";

    /// <summary>Finds every problem.</summary>
    public static List<LayoutProblem> Check(Schemas.Inventory content)
    {
        var problems = new List<LayoutProblem>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        long slots = 0;
        if (content.Section.Count == 0)
        {
            problems.Add(new LayoutProblem(InvalidShape, "an inventory has at least one <Section>", new LayoutPlace()));
        }

        for (int i = 0; i < content.Section.Count; i++)
        {
            Section section = content.Section[i];
            var place = new LayoutPlace(i);
            if (!IsSectionName(section.Name))
            {
                problems.Add(new LayoutProblem(InvalidName, $"'{section.Name}' is not the name of a section: lowercase letters, digits, and underscores, such as 'main'", place with { Attribute = "name" }));
            }
            else if (!names.Add(section.Name))
            {
                problems.Add(new LayoutProblem(InvalidName, $"two sections have the name '{section.Name}'", place with { Attribute = "name" }));
            }

            slots += CheckShape(section, place, problems);
            CheckRules(section.HasMaxStack ? section.MaxStack : null, section.Predicate, section.Accept, section.Refuse, place, problems);
            CheckSlots(section, place, problems);
        }

        if (slots > InventoryLayout.MaxSlots)
        {
            problems.Add(new LayoutProblem(TooManySlots, $"the sections have {slots} slots together; an inventory has at most {InventoryLayout.MaxSlots}, the cells of its grids included", new LayoutPlace()));
        }

        return problems;
    }

    /// <summary>Tells whether a text is a name of section.</summary>
    public static bool IsSectionName(string name) =>
        name.Length > 0 && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    // The number of slots, 0 when the shape is not valid.
    private static long CheckShape(Section section, LayoutPlace place, List<LayoutProblem> problems)
    {
        switch (section.Layout)
        {
            case "list" when section.Size >= 1 && section.Width == 0 && section.Height == 0:
                return section.Size;
            case "grid" when section.Size == 0 && section.Width >= 1 && section.Height >= 1:
                return (long)section.Width * section.Height;
            case "list":
                problems.Add(new LayoutProblem(InvalidShape, $"the list '{section.Name}' declares its number of slots with 'size', of at least 1, and neither 'width' nor 'height'", place with { Attribute = "layout" }));
                return 0;
            case "grid":
                problems.Add(new LayoutProblem(InvalidShape, $"the grid '{section.Name}' declares its cells with 'width' and 'height', of at least 1, and no 'size'", place with { Attribute = "layout" }));
                return 0;
            default:
                problems.Add(new LayoutProblem(InvalidShape, $"'{section.Layout}' is not a layout of section: 'list' or 'grid'", place with { Attribute = "layout" }));
                return 0;
        }
    }

    private static void CheckSlots(Section section, LayoutPlace place, List<LayoutProblem> problems)
    {
        var indices = new HashSet<int>();
        for (int i = 0; i < section.Slot.Count; i++)
        {
            Slot slot = section.Slot[i];
            LayoutPlace at = place with { Slot = i };
            if (section.Layout == "grid")
            {
                problems.Add(new LayoutProblem(InvalidSlot, $"the grid '{section.Name}' has rules for the whole section only, not for a <Slot>", at));
                continue;
            }

            if (slot.Index < 0 || slot.Index >= section.Size)
            {
                problems.Add(new LayoutProblem(InvalidSlot, $"the section '{section.Name}' has no slot {slot.Index}: its slots go from 0 to {section.Size - 1}", at with { Attribute = "index" }));
            }
            else if (!indices.Add(slot.Index))
            {
                problems.Add(new LayoutProblem(InvalidSlot, $"the rules of the slot {slot.Index} of '{section.Name}' are written twice", at with { Attribute = "index" }));
            }

            CheckRules(slot.HasMaxStack ? slot.MaxStack : null, slot.Predicate, slot.Accept, slot.Refuse, at, problems);
        }
    }

    private static void CheckRules(int? maxStack, string predicate, IReadOnlyList<TagFilter> accept, IReadOnlyList<TagFilter> refuse, LayoutPlace place, List<LayoutProblem> problems)
    {
        // The schema checks the bounds of what is written, not of what an override sets.
        if (maxStack < 1)
        {
            problems.Add(new LayoutProblem(InvalidFilter, $"the maximum of a stack is at least 1, not {maxStack}", place with { Attribute = "maxStack" }));
        }

        if (predicate.Length > 0 && !IsQualifiedName(predicate))
        {
            problems.Add(new LayoutProblem(InvalidFilter, $"'{predicate}' is not the name of a predicate: the identifier of a module, a dot, and a lowercase name, such as 'example.arms.wearable'", place with { Attribute = "predicate" }));
        }

        CheckTags(accept, place with { Element = "Accept" }, problems);
        CheckTags(refuse, place with { Element = "Refuse" }, problems);
    }

    private static void CheckTags(IReadOnlyList<TagFilter> filters, LayoutPlace place, List<LayoutProblem> problems)
    {
        for (int i = 0; i < filters.Count; i++)
        {
            string tag = filters[i].Tag;
            string name = tag.StartsWith('#') ? tag[1..] : string.Empty;
            if (name.StartsWith(ItemPrefix, StringComparison.Ordinal))
            {
                name = name[ItemPrefix.Length..];
            }

            if (!IsQualifiedName(name))
            {
                problems.Add(new LayoutProblem(InvalidFilter, $"'{tag}' is not a tag of items, such as '#example.helmets'", place with { Index = i, Attribute = "tag" }));
            }
        }
    }

    // Lowercase words separated by dots, two at least.
    private static bool IsQualifiedName(string name) => name.Contains('.', StringComparison.Ordinal) && name.Split('.').All(IsSectionName);
}
