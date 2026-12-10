// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;

namespace Nobara.Network.Entities;

/// <summary>
/// The precise form on the wire of the world transform, for the entities
/// whose archetype holds a component given to
/// <see cref="INetworkEntities.MarkPreciseTransform"/>, such as large
/// structures that turn: the position as <see cref="TransformForm"/> does, the
/// rotation on three components of 16 bits rather than 12, and the scale in
/// full.
/// </summary>
[NetSerializable]
internal partial struct PreciseTransformForm : IWireForm<WorldTransform, PreciseTransformForm>
{
    /// <summary>The bits of each of the three written components of the rotation.</summary>
    public const int RotationBits = 16;

    [NetQuantize(TransformForm.PositionPrecision)]
    public WorldPosition Position;

    [NetBits(RotationBits)]
    public Quaternion Rotation;

    public Vector3 Scale;

    [HotPath]
    public static PreciseTransformForm From(in WorldTransform value) => new()
    {
        Position = value.Position,
        Rotation = value.Rotation,
        Scale = value.Scale,
    };

    [HotPath]
    public static void ApplyTo(in PreciseTransformForm form, ref WorldTransform value) => value = new WorldTransform(form.Position, form.Rotation, form.Scale);

    /// <summary>Gets the transform that the form stands for.</summary>
    [HotPath]
    public readonly WorldTransform ToTransform() => new(Position, Rotation, Scale);
}
