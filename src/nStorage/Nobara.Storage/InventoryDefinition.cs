// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Storage.Schemas;

namespace Nobara.Storage;

/// <summary>One reason why the layout of an inventory cannot be loaded.</summary>
/// <param name="LayoutId">The object identifier of the layout.</param>
/// <param name="Message">What is wrong, naming the section and the value.</param>
/// <param name="Source">Where the resource is written in the <c>.nof</c> file.</param>
public sealed record InventoryProblem(string LayoutId, string Message, SourcePosition Source)
{
    /// <summary>Returns the problem as a compiler writes it.</summary>
    /// <returns>For example <c>Resources/chest.nof(3,5): inventory:example.chest: ...</c>.</returns>
    public override string ToString() =>
        string.IsNullOrEmpty(Source.File) ? $"{LayoutId}: {Message}" : $"{Source}: {LayoutId}: {Message}";
}

/// <summary>
/// Thrown when nStorage starts and the layouts of the inventories cannot be
/// loaded: an unknown tag or predicate, or a layout that an override broke.
/// The start of the context fails.
/// </summary>
public sealed class InventoryLoadException : Exception
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="problems">Every problem found, at least one.</param>
    public InventoryLoadException(IReadOnlyList<InventoryProblem> problems)
        : base(Describe(problems))
    {
        Problems = problems;
    }

    /// <summary>Gets every problem found.</summary>
    public IReadOnlyList<InventoryProblem> Problems { get; }

    private static string Describe(IReadOnlyList<InventoryProblem> problems)
    {
        var text = new StringBuilder("The inventory layouts cannot be loaded:");
        foreach (InventoryProblem problem in problems)
        {
            text.AppendLine().Append("- ").Append(problem);
        }

        return text.ToString();
    }
}

/// <summary>
/// The content of an <c>Inventory</c> resource, decoded once per process and
/// shared by every context, each of which builds its own layout from it.
/// </summary>
internal sealed class InventoryDefinition(ResourceData data, Schemas.Inventory content)
{
    /// <summary>Gets the resource, overrides applied.</summary>
    public ResourceData Data { get; } = data;

    /// <summary>Decodes a resource of type <c>inventory</c>.</summary>
    public static InventoryDefinition Decode(ResourceData data) => new(data, Schemas.Inventory.Parser.ParseFrom(data.Content.Span));

    /// <summary>Builds the layout with the tags and the predicates of a context; <see langword="null"/> when it has problems.</summary>
    public InventoryLayout? Build(IItemRegistry items, IReadOnlyDictionary<string, SlotPredicate> predicates, List<InventoryProblem> problems)
    {
        List<LayoutProblem> invalid = LayoutCheck.Check(content);
        if (invalid.Count > 0)
        {
            problems.AddRange(invalid.Select(p => new InventoryProblem(Data.ObjectId, p.Message + ".", Data.Source)));
            return null;
        }

        int count = problems.Count;
        var sections = new List<SectionLayout>(content.Section.Count);
        foreach (Section section in content.Section)
        {
            SlotRules rules = Rules(section.HasMaxStack ? section.MaxStack : null, section.HasInsert ? section.Insert : null, section.HasExtract ? section.Extract : null, section.Predicate, section.Accept, section.Refuse);
            sections.Add(section.Layout == "grid"
                ? SectionLayout.Grid(section.Name, section.Width, section.Height, rules, section.OwnerOnly)
                : SectionLayout.List(section.Name, section.Size, rules, section.Slot.ToDictionary(
                    s => s.Index,
                    s => Rules(s.HasMaxStack ? s.MaxStack : null, s.HasInsert ? s.Insert : null, s.HasExtract ? s.Extract : null, s.Predicate, s.Accept, s.Refuse)), section.OwnerOnly));

            SlotRules Rules(int? maxStack, bool? insert, bool? extract, string predicate, IEnumerable<TagFilter> accept, IEnumerable<TagFilter> refuse) => new()
            {
                MaxStack = maxStack,
                CanInsert = insert,
                CanExtract = extract,
                Predicate = predicate.Length > 0 ? Predicate(section.Name, predicate) : null,
                Accept = Tags(section.Name, accept),
                Refuse = Tags(section.Name, refuse),
            };
        }

        return problems.Count > count ? null : new InventoryLayout(Data.ObjectId, sections);

        SlotPredicate? Predicate(string section, string name)
        {
            if (predicates.TryGetValue(name, out SlotPredicate? predicate))
            {
                return predicate;
            }

            problems.Add(new InventoryProblem(Data.ObjectId, $"the section '{section}' names the predicate '{name}', which no module registers.", Data.Source));
            return null;
        }

        List<ItemTag> Tags(string section, IEnumerable<TagFilter> filters)
        {
            var tags = new List<ItemTag>();
            foreach (TagFilter filter in filters)
            {
                if (items.TryGetTag(filter.Tag, out ItemTag? tag))
                {
                    tags.Add(tag);
                }
                else
                {
                    problems.Add(new InventoryProblem(Data.ObjectId, $"the section '{section}' names the tag '{filter.Tag}', which no item has.", Data.Source));
                }
            }

            return tags;
        }
    }
}
