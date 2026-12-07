// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;

namespace Nobara.Network.Entities;

/// <summary>
/// The form on the wire of the world transform of nEntity, which
/// nNetwork.Entities marks: the position in its chunk to 1/1024 of a
/// block, the coordinates of the chunk exact, the rotation on three
/// components of 12 bits, and the scale in full.
/// </summary>
[NetSerializable]
internal partial struct TransformForm : IWireForm<WorldTransform, TransformForm>
{
    /// <summary>The precision of the position in its chunk, in blocks: 1/1024, about a millimeter.</summary>
    public const float PositionPrecision = 1f / 1024;

    [NetQuantize(PositionPrecision)]
    public WorldPosition Position;

    public Quaternion Rotation;

    public Vector3 Scale;

    [HotPath]
    public static TransformForm From(in WorldTransform value) => new()
    {
        Position = value.Position,
        Rotation = value.Rotation,
        Scale = value.Scale,
    };

    [HotPath]
    public static void ApplyTo(in TransformForm form, ref WorldTransform value) => value = new WorldTransform(form.Position, form.Rotation, form.Scale);

    /// <summary>Gets the transform that the form stands for.</summary>
    [HotPath]
    public readonly WorldTransform ToTransform() => new(Position, Rotation, Scale);
}
