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

    public WorldTransform Read(TransformRecord message, in WorldTransform current, uint version, PersistentReferences references) => ToTransform(message);

    /// <summary>Reads a world transform. A save is data from outside: what is not usable is replaced.</summary>
    public static WorldTransform ToTransform(TransformRecord message) => new(
        new WorldPosition(message.ChunkX, message.ChunkY, message.ChunkZ, new Vector3(message.X, message.Y, message.Z)),
        ToRotation(message.RotationX, message.RotationY, message.RotationZ, message.RotationW),
        ToScale(message.ScaleX, message.ScaleY, message.ScaleZ));

    /// <summary>Reads a rotation: one that is absent or not a finite, non-zero quaternion is none.</summary>
    public static Quaternion ToRotation(float x, float y, float z, float w)
    {
        var rotation = new Quaternion(x, y, z, w);
        float length = rotation.Length();
        return float.IsFinite(length) && length > 1e-6f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
    }

    /// <summary>Reads a scale: one that is absent stands for 1.</summary>
    public static Vector3 ToScale(float x, float y, float z)
    {
        var scale = new Vector3(x, y, z);
        return scale == Vector3.Zero ? Vector3.One : scale;
    }

    /// <summary>Reads a vector: one that is not finite is zero.</summary>
    public static Vector3 ToFinite(Vector3 vector) => float.IsFinite(vector.LengthSquared()) ? vector : Vector3.Zero;
}
