// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Save.Records;

namespace Nobara.Save;

/// <summary>
/// The conversion of the world transform of nEntity, which nSave marks
/// itself: every persistent entity keeps its position, but a transform alone
/// does not make an entity persistent.
/// </summary>
internal sealed class TransformConverter : IComponentConverter<WorldTransform, TransformRecord>
{
    public TransformRecord Write(in WorldTransform value, PersistentReferences references)
    {
        var record = new TransformRecord
        {
            ChunkX = value.Position.ChunkX,
            ChunkY = value.Position.ChunkY,
            ChunkZ = value.Position.ChunkZ,
            X = value.Position.Local.X,
            Y = value.Position.Local.Y,
            Z = value.Position.Local.Z,
            RotationX = value.Rotation.X,
            RotationY = value.Rotation.Y,
            RotationZ = value.Rotation.Z,
            RotationW = value.Rotation.W,
        };
        if (value.Scale != Vector3.One)
        {
            record.ScaleX = value.Scale.X;
            record.ScaleY = value.Scale.Y;
            record.ScaleZ = value.Scale.Z;
        }

        return record;
    }

    public WorldTransform Read(TransformRecord message, in WorldTransform current, uint version, PersistentReferences references)
    {
        var scale = new Vector3(message.ScaleX, message.ScaleY, message.ScaleZ);
        var rotation = new Quaternion(message.RotationX, message.RotationY, message.RotationZ, message.RotationW);

        // A save is data from outside: a rotation that is absent or not a finite, non-zero quaternion reads as none.
        float length = rotation.Length();
        rotation = float.IsFinite(length) && length > 1e-6f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
        return new WorldTransform(
            new WorldPosition(message.ChunkX, message.ChunkY, message.ChunkZ, new Vector3(message.X, message.Y, message.Z)),
            rotation,
            scale == Vector3.Zero ? Vector3.One : scale);
    }
}
