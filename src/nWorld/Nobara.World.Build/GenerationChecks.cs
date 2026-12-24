// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections;
using System.Globalization;
using System.Xml.Linq;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Nobara.ResourceCompiler.Plugins;

namespace Nobara.World.Build;

/// <summary>The checks of the messages that nWorld shares with the schemas of generator modules.</summary>
public static class GenerationChecks
{
    /// <summary>
    /// Checks every <c>nobara.world.Noise</c> and <c>nobara.world.BiomeTarget</c>
    /// of a resource, at any depth, and reports the problems at their element.
    /// </summary>
    /// <param name="context">The resource, as <see cref="ResourcePlugin.Validate"/> receives it.</param>
    /// <param name="content">Its content, which <see cref="ResourceContext.Parse"/> decoded.</param>
    public static void Check(ResourceContext context, IMessage content)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(content);
        var problems = new List<WorldRuleProblem>();
        Visit(content, string.Empty, problems);
        Report(context, problems);
    }

    internal static void Report(ResourceContext context, List<WorldRuleProblem> problems)
    {
        foreach (WorldRuleProblem problem in problems)
        {
            context.Error(problem.Code, problem.Message, Find(context.Content, problem.Path));
        }
    }

    private static void Visit(IMessage message, string path, List<WorldRuleProblem> problems)
    {
        switch (message)
        {
            case Schemas.Noise noise:
                WorldRules.CheckNoise(noise, path, problems);
                return;
            case Schemas.BiomeTarget target:
                WorldRules.CheckTarget(target, path, problems);
                return;
        }

        foreach (FieldDescriptor field in message.Descriptor.Fields.InFieldNumberOrder())
        {
            if (field.FieldType != FieldType.Message || field.IsMap)
            {
                continue;
            }

            // The element of a field has its name in Pascal case, as the resource compiler writes it.
            string element = (path.Length > 0 ? path + "/" : string.Empty) + char.ToUpperInvariant(field.JsonName[0]) + field.JsonName[1..];
            object? value = field.Accessor.GetValue(message);
            if (field.IsRepeated)
            {
                int index = 0;
                foreach (IMessage item in (IList)value!)
                {
                    Visit(item, string.Create(CultureInfo.InvariantCulture, $"{element}[{index++}]"), problems);
                }
            }
            else if (value is IMessage nested)
            {
                Visit(nested, element, problems);
            }
        }
    }

    // The node of a path, or the closest one that exists.
    private static XObject Find(XElement content, string path)
    {
        string[] parts = path.Split('@');
        XElement current = content;
        foreach (string step in parts[0].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            int bracket = step.IndexOf('[', StringComparison.Ordinal);
            string name = bracket < 0 ? step : step[..bracket];
            int index = bracket < 0 ? 0 : int.Parse(step.AsSpan(bracket + 1, step.Length - bracket - 2), CultureInfo.InvariantCulture);
            if (current.Elements(name).ElementAtOrDefault(index) is not { } next)
            {
                return current;
            }

            current = next;
        }

        return parts.Length < 2
            ? current
            : (XObject?)current.Attribute(parts[1]) ?? current.Element(char.ToUpperInvariant(parts[1][0]) + parts[1][1..]) ?? current;
    }
}
