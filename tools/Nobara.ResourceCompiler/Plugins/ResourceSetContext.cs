// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Formats;

namespace Nobara.ResourceCompiler.Plugins;

/// <summary>
/// The resources that a module sees, given to a plugin to check them against
/// each other: those of the module, and those of its dependencies.
/// </summary>
/// <remarks>
/// Overrides are not applied and not listed: what they change is known only
/// when the game loads. A rule checked here is therefore checked again there,
/// and one that an override may satisfy leaves aside the resources whose
/// <see cref="SetResource.IsOverridden"/> is <see langword="true"/>.
/// </remarks>
public sealed class ResourceSetContext
{
    private readonly Action<string, string, SetResource?, bool> _report;
    private readonly Dictionary<string, SetResource> _byId;

    internal ResourceSetContext(IReadOnlyList<SetResource> resources, Action<string, string, SetResource?, bool> report)
    {
        Resources = resources;
        _byId = resources.ToDictionary(r => r.ObjectId, StringComparer.Ordinal);
        _report = report;
    }

    /// <summary>Gets the resources of every type, sorted by object identifier.</summary>
    public IReadOnlyList<SetResource> Resources { get; }

    /// <summary>Gets the resources of a type, sorted by object identifier.</summary>
    /// <param name="element">The XML element of the type: <c>Block</c>.</param>
    /// <returns>The resources.</returns>
    public IEnumerable<SetResource> OfType(string element) => Resources.Where(r => string.Equals(r.Element, element, StringComparison.Ordinal));

    /// <summary>Finds a resource by its object identifier.</summary>
    /// <param name="objectId">The identifier: <c>block:example.blocks.dirt</c>.</param>
    /// <returns>The resource, or <see langword="null"/> when the module does not see it.</returns>
    public SetResource? Find(string objectId) => _byId.GetValueOrDefault(objectId);

    /// <summary>Reports an error, which fails the compilation.</summary>
    /// <param name="code">A code of the plugin, such as <c>NBLK001</c>.</param>
    /// <param name="message">The message.</param>
    /// <param name="at">The resource the problem is about. Its position is reported when the module defines it.</param>
    public void Error(string code, string message, SetResource? at = null) => _report(code, message, at, true);

    /// <summary>Reports a warning.</summary>
    /// <param name="code">A code of the plugin.</param>
    /// <param name="message">The message.</param>
    /// <param name="at">The resource the problem is about. Its position is reported when the module defines it.</param>
    public void Warning(string code, string message, SetResource? at = null) => _report(code, message, at, false);
}

/// <summary>A resource among those that a module sees.</summary>
public sealed class SetResource
{
    private readonly Resource _resource;

    internal SetResource(Resource resource, string moduleId, bool isOwn, bool isOverridden)
    {
        _resource = resource;
        ModuleId = moduleId;
        IsOwn = isOwn;
        IsOverridden = isOverridden;
    }

    /// <summary>Gets the object identifier: <c>block:example.blocks.dirt</c>.</summary>
    public string ObjectId => _resource.ObjectId;

    /// <summary>Gets the XML element of its type: <c>Block</c>.</summary>
    public string Element => _resource.Element;

    /// <summary>Gets the identifier of the module that defines it.</summary>
    public string ModuleId { get; }

    /// <summary>Gets whether the module being compiled defines it, rather than a dependency.</summary>
    public bool IsOwn { get; }

    /// <summary>Gets whether the module being compiled or one of its dependencies overrides it, so that its content differs when the game loads.</summary>
    public bool IsOverridden { get; }

    /// <summary>Gets the compiled content, without the overrides.</summary>
    public ReadOnlyMemory<byte> ContentBytes => _resource.Content.Memory;

    internal SourcePosition? Source => _resource.Source;

    /// <summary>Decodes the compiled content with a class generated from the schema.</summary>
    /// <typeparam name="T">The generated class of the resource type.</typeparam>
    /// <param name="parser">The parser of the class, such as <c>Block.Parser</c>.</param>
    /// <returns>The content.</returns>
    public T Parse<T>(MessageParser<T> parser)
        where T : IMessage<T>
    {
        ArgumentNullException.ThrowIfNull(parser);
        return parser.ParseFrom(ContentBytes.Span);
    }

    /// <summary>Returns the object identifier.</summary>
    /// <returns>The object identifier.</returns>
    public override string ToString() => ObjectId;
}
