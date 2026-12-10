// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Physics;

/// <summary>
/// The offset at which a client shows the entity of its player after a
/// correction of its prediction, component
/// <c>nobara.physics.prediction_correction</c>. When a state of the server
/// moves the predicted entity, the entity jumps at once in the simulation,
/// and this offset, the jump the other way, keeps it where it was shown; the
/// offset then fades, so that the entity slides to its place. Code that draws
/// the entity or places the camera at its eyes adds the offset to the
/// position of its world transform; nothing simulated reads it.
/// </summary>
public struct PredictionCorrection
{
    /// <summary>The offset to add to the position of the entity where it is shown, in blocks, along the axes of the world.</summary>
    public Vector3 Offset;
}

/// <summary>The rules of the prediction of the movement of the local player.</summary>
public static class MovementPrediction
{
    /// <summary>
    /// The distance, in blocks, past which the position the client predicted
    /// for a tick differs from the one of the server: in the frame of the
    /// support grid when the player stands on one, in the world otherwise.
    /// Below it, the client keeps its prediction: the controller is the same on
    /// both sides, but not bit for bit.
    /// </summary>
    public const float PositionTolerance = 0.01f;

    /// <summary>The difference of velocity, in blocks per second, past which the prediction of a character differs from the server.</summary>
    public const float VelocityTolerance = 0.05f;

    /// <summary>The time, in seconds, in which the offset of a correction halves.</summary>
    public const float CorrectionHalfLife = 0.1f;

    /// <summary>The offset, in blocks, below which a correction is over.</summary>
    public const float CorrectionRest = 1e-3f;

    /// <summary>The correction, in blocks, past which the entity is shown at its place at once rather than sliding there, such as after a teleport.</summary>
    public const float SnapDistance = 4f;
}

/// <summary>What the prediction of the movement measured on a client, since it started.</summary>
public readonly record struct PredictionStatistics
{
    /// <summary>Gets how many states of the server the client compared with its prediction.</summary>
    public long Confirmations { get; init; }

    /// <summary>Gets how many times the prediction of a tick differed from the state of the server, and the client started again from that state.</summary>
    public long Corrections { get; init; }

    /// <summary>Gets how many times the client took a state of the server with no prediction of its tick to compare: when it starts predicting its player, or after a jump of its clock. The entity is placed at once, without smoothing.</summary>
    public long Resynchronizations { get; init; }

    /// <summary>Gets how many ticks the corrections and the resynchronizations replayed.</summary>
    public long ReplayedTicks { get; init; }

    /// <summary>Gets the distance, in blocks, by which the last correction moved the entity.</summary>
    public float LastCorrection { get; init; }

    /// <summary>Gets the largest distance, in blocks, by which a correction moved the entity.</summary>
    public float LargestCorrection { get; init; }

    /// <summary>Gets how many states of the server the client dropped because they did not read whole.</summary>
    public long Rejected { get; init; }
}
