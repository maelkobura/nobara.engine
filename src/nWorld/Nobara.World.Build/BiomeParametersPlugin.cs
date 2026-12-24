// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.ResourceCompiler.Plugins;
using GeneratorContent = Nobara.World.Schemas.Generator;

namespace Nobara.World.Build;

/// <summary>What nWorld reads in the parameters of a biome, whatever their resource type.</summary>
/// <param name="Biome">The object identifier of the biome.</param>
/// <param name="Generator">The object identifier of the generator.</param>
/// <param name="Target">The place of the biome, or <see langword="null"/> without one.</param>
public readonly record struct BiomeParametersContent(string Biome, string Generator, Schemas.BiomeTarget? Target);

/// <summary>
/// The base of the resource plugin of a type of biome parameters, which a
/// generator module provides. It checks the noises and the target of each
/// resource, and that the biomes of a generator have different places.
/// </summary>
/// <typeparam name="T">The class generated from the schema of the type.</typeparam>
/// <remarks>
/// The assembly of the plugin declares it with <see cref="ResourcePluginAttribute"/>.
/// In the schema, the field of the biome carries <c>(nobara.ref) = "biome"</c>,
/// and the field of the generator <c>(nobara.ref) = "generator"</c>: the
/// compiler then reports a name that does not exist.
/// </remarks>
/// <example>
/// <code>
/// [assembly: ResourcePlugin(typeof(HillsBiomePlugin))]
///
/// public sealed class HillsBiomePlugin() : BiomeParametersPlugin&lt;HillsBiome&gt;(HillsBiome.Parser)
/// {
///     protected override BiomeParametersContent Read(HillsBiome content) =&gt; new(content.Biome, content.Generator, content.Target);
/// }
/// </code>
/// </example>
public abstract class BiomeParametersPlugin<T> : ResourcePlugin
    where T : class, IMessage<T>, new()
{
    /// <summary>The diagnostic of the target of a biome: its axes and their values.</summary>
    public const string InvalidTarget = WorldRules.InvalidTarget;

    /// <summary>The diagnostic of two biomes of a generator with the same target.</summary>
    public const string SameTarget = WorldRules.SameTarget;

    /// <summary>The diagnostic of a target on an axis that the generator does not have.</summary>
    public const string UnknownAxis = WorldRules.UnknownAxis;

    private readonly MessageParser<T> _parser;
    private readonly string _element;

    /// <summary>Creates the plugin.</summary>
    /// <param name="parser">The parser of the class, such as <c>HillsBiome.Parser</c>.</param>
    protected BiomeParametersPlugin(MessageParser<T> parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parser = parser;
        _element = new T().Descriptor.Name;
        ResourceTypes = [_element];
    }

    /// <inheritdoc/>
    public sealed override IReadOnlyCollection<string> ResourceTypes { get; }

    /// <inheritdoc/>
    public sealed override void Validate(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        T content = context.Parse(_parser);
        GenerationChecks.Check(context, content);
        Validate(context, content);
    }

    /// <inheritdoc/>
    public override void ValidateTogether(ResourceSetContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var places = new Dictionary<(string Generator, BiomeTarget Target), SetResource>();

        // The resources of the dependencies first: the module being built is the one to change.
        // An override may move a biome or add an axis: the game checks those resources when it loads them.
        foreach (SetResource resource in context.OfType(_element).Where(r => !r.IsOverridden).OrderBy(r => r.IsOwn))
        {
            BiomeParametersContent content = Read(resource.Parse(_parser));
            var target = BiomeTarget.Convert(content.Target);
            if (target == BiomeTarget.Empty)
            {
                continue;
            }

            if (resource.IsOwn && context.Find(content.Generator) is { IsOverridden: false } generator)
            {
                CheckAxes(context, resource, target, generator);
            }

            if (!places.TryAdd((content.Generator, target), resource) && resource.IsOwn)
            {
                context.Error(SameTarget, $"'{resource}' has the same place in '{content.Generator}' as '{places[(content.Generator, target)]}': {target}", resource);
            }
        }
    }

    /// <summary>Gives what nWorld reads in a resource.</summary>
    /// <param name="content">The content of the resource.</param>
    /// <returns>The biome, the generator, and the target.</returns>
    protected abstract BiomeParametersContent Read(T content);

    /// <summary>Checks the rules of the type itself. The default has none.</summary>
    /// <param name="context">The resource and the means to report problems.</param>
    /// <param name="content">The content of the resource.</param>
    protected virtual void Validate(ResourceContext context, T content)
    {
    }

    private static void CheckAxes(ResourceSetContext context, SetResource resource, BiomeTarget target, SetResource generator)
    {
        var axes = generator.Parse(GeneratorContent.Parser).Selector?.Axis.Select(a => a.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (AxisRange axis in target.Axes)
        {
            if (!axes.Contains(axis.Axis))
            {
                context.Error(UnknownAxis, $"'{resource}' aims at the axis '{axis.Axis}', which '{generator}' does not have", resource);
            }
        }
    }
}
