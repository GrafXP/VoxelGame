using System;

namespace VoxelGame;

/// <summary>
/// The arithmetic behind the player's movement, kept free of Godot types so it
/// unit-tests without an engine (same rule as <see cref="Coords"/>).
///
/// Everything here is a pure function of the current velocity and the intent, in
/// meters and seconds. <see cref="PlayerController"/> owns the parts that need
/// the physics server — collision, stepping, floor detection — and nothing else.
/// </summary>
public static class PlayerMotion
{
    /// <summary>
    /// Take-off speed that reaches exactly <paramref name="height"/> under
    /// constant <paramref name="gravity"/>. Solving it rather than tuning a
    /// velocity means the jump is expressed as "how high", which is the thing
    /// that has to line up with terrain steps and voxel sizes.
    /// </summary>
    public static float JumpVelocity(float gravity, float height) => MathF.Sqrt(2f * gravity * height);

    /// <summary>
    /// Advances the horizontal velocity one step toward the requested direction.
    ///
    /// <paramref name="wishX"/>/<paramref name="wishZ"/> is a direction, not a
    /// speed: its length is ignored beyond being zero or not, so holding two keys
    /// cannot make you travel faster diagonally. With no input the player brakes
    /// on the ground and keeps every bit of momentum in the air — a jump commits
    /// you to where it was aimed, which is what makes jumping feel like a decision.
    /// </summary>
    public static (float X, float Z) Accelerate(
        float vx, float vz,
        float wishX, float wishZ,
        float targetSpeed,
        bool onFloor,
        float dt)
    {
        float wishLength = MathF.Sqrt(wishX * wishX + wishZ * wishZ);

        if (wishLength <= 0f)
        {
            return onFloor
                ? MoveToward(vx, vz, 0f, 0f, VoxelConstants.GroundFriction * dt)
                : (vx, vz);
        }

        float scale = targetSpeed / wishLength;
        float rate = onFloor ? VoxelConstants.GroundAcceleration : VoxelConstants.AirAcceleration;

        return MoveToward(vx, vz, wishX * scale, wishZ * scale, rate * dt);
    }

    /// <summary>
    /// Steps (<paramref name="vx"/>, <paramref name="vz"/>) toward the target by
    /// at most <paramref name="step"/>, landing exactly on it rather than
    /// oscillating around it — which is what keeps a braking player's velocity
    /// reaching a true zero instead of a jitter of sign flips.
    /// </summary>
    private static (float X, float Z) MoveToward(
        float vx, float vz, float targetX, float targetZ, float step)
    {
        float dx = targetX - vx;
        float dz = targetZ - vz;
        float distance = MathF.Sqrt(dx * dx + dz * dz);

        if (distance <= step || distance <= 0f) return (targetX, targetZ);

        float t = step / distance;
        return (vx + dx * t, vz + dz * t);
    }
}
