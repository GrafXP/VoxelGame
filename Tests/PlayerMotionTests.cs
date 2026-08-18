using System;
using Xunit;

namespace VoxelGame.Tests;

public class PlayerMotionTests
{
    private const float Dt = 1f / 60f;

    private static float Speed(float x, float z) => MathF.Sqrt(x * x + z * z);

    /// <summary>Runs the accelerator for a while and returns where it settles.</summary>
    private static (float X, float Z) Settle(
        float wishX, float wishZ, float target, bool onFloor, int ticks = 120,
        float startX = 0f, float startZ = 0f)
    {
        (float x, float z) = (startX, startZ);
        for (int i = 0; i < ticks; i++)
        {
            (x, z) = PlayerMotion.Accelerate(x, z, wishX, wishZ, target, onFloor, Dt);
        }
        return (x, z);
    }

    [Fact]
    public void JumpVelocityReachesExactlyTheRequestedHeight()
    {
        const float gravity = 24f;
        const float height = 1.2f;

        float v = PlayerMotion.JumpVelocity(gravity, height);

        // Apex of a ballistic arc is v^2 / 2g. This is the whole reason the
        // constant is expressed as a height rather than a velocity.
        Assert.Equal(height, v * v / (2f * gravity), 4);
    }

    [Fact]
    public void JumpVelocityGrowsWithHeight()
    {
        Assert.True(PlayerMotion.JumpVelocity(24f, 2.0f) > PlayerMotion.JumpVelocity(24f, 1.0f));
    }

    [Fact]
    public void WaterDampsAFallIntoPositiveBuoyancy()
    {
        float velocity = -VoxelConstants.TerminalVelocity;
        for (int i = 0; i < 600; i++)
        {
            velocity = PlayerMotion.SwimVertical(velocity, swimUp: false, eyeSubmerged: true, Dt);
        }

        Assert.Equal(VoxelConstants.BuoyancySpeed * 0.35f, velocity, 4);
    }

    [Fact]
    public void JumpBecomesSwimUpWithoutExceedingItsSpeed()
    {
        float velocity = 0f;
        for (int i = 0; i < 120; i++)
        {
            velocity = PlayerMotion.SwimVertical(velocity, swimUp: true, eyeSubmerged: true, Dt);
            Assert.True(velocity <= VoxelConstants.BuoyancySpeed + 1e-5f);
        }

        Assert.Equal(VoxelConstants.BuoyancySpeed, velocity, 4);
    }

    [Fact]
    public void BuoyancySettlesAtTheSurfaceOnceTheEyesClearWater()
    {
        float velocity = VoxelConstants.BuoyancySpeed;
        for (int i = 0; i < 120; i++)
        {
            velocity = PlayerMotion.SwimVertical(
                velocity, swimUp: false, eyeSubmerged: false, Dt);
        }

        Assert.Equal(0f, velocity);
    }

    [Fact]
    public void AcceleratesToTheTargetSpeedAndStopsThere()
    {
        (float x, float z) = Settle(1f, 0f, VoxelConstants.SprintSpeed, onFloor: true);

        Assert.Equal(VoxelConstants.SprintSpeed, x, 4);
        Assert.Equal(0f, z, 6);
    }

    [Fact]
    public void NeverOvershootsTheTargetSpeed()
    {
        (float x, float z) = (0f, 0f);
        for (int i = 0; i < 240; i++)
        {
            (x, z) = PlayerMotion.Accelerate(x, z, 1f, 0f, VoxelConstants.WalkSpeed, true, Dt);
            Assert.True(Speed(x, z) <= VoxelConstants.WalkSpeed + 1e-4f);
        }
    }

    [Fact]
    public void DiagonalInputIsNotFaster()
    {
        (float ax, float az) = Settle(1f, 0f, VoxelConstants.WalkSpeed, onFloor: true);
        (float bx, float bz) = Settle(1f, 1f, VoxelConstants.WalkSpeed, onFloor: true);

        // The classic diagonal-speed bug: holding two keys must not multiply the
        // speed by root two.
        Assert.Equal(Speed(ax, az), Speed(bx, bz), 4);
    }

    [Fact]
    public void WishLengthDoesNotSetTheSpeed()
    {
        // A direction is a direction: a longer vector must not mean "run faster".
        (float ax, float az) = Settle(1f, 0f, VoxelConstants.WalkSpeed, onFloor: true);
        (float bx, float bz) = Settle(7.5f, 0f, VoxelConstants.WalkSpeed, onFloor: true);

        Assert.Equal(Speed(ax, az), Speed(bx, bz), 4);
    }

    [Fact]
    public void BrakesToExactlyZeroOnTheGround()
    {
        (float x, float z) = Settle(0f, 0f, VoxelConstants.WalkSpeed, onFloor: true,
            startX: VoxelConstants.SprintSpeed, startZ: 0f);

        // Exactly zero, not a residual jitter of sign flips — that is what
        // MoveToward's clamp to the target buys.
        Assert.Equal(0f, x);
        Assert.Equal(0f, z);
    }

    [Fact]
    public void KeepsMomentumInTheAirWithNoInput()
    {
        (float x, float z) = Settle(0f, 0f, VoxelConstants.WalkSpeed, onFloor: false,
            startX: 6f, startZ: -2f);

        Assert.Equal(6f, x);
        Assert.Equal(-2f, z);
    }

    [Fact]
    public void AirControlIsWeakerThanGroundControl()
    {
        (float groundX, _) = PlayerMotion.Accelerate(
            0f, 0f, 1f, 0f, VoxelConstants.SprintSpeed, onFloor: true, Dt);
        (float airX, _) = PlayerMotion.Accelerate(
            0f, 0f, 1f, 0f, VoxelConstants.SprintSpeed, onFloor: false, Dt);

        Assert.True(airX < groundX, $"air {airX} should build slower than ground {groundX}");
        Assert.True(airX > 0f, "air control still has to exist");
    }

    [Fact]
    public void ReversingDirectionPassesThroughZero()
    {
        (float x, float z) = (VoxelConstants.WalkSpeed, 0f);

        // Turning around must decelerate and re-accelerate, never teleport the
        // velocity across.
        bool sawSlow = false;
        for (int i = 0; i < 120; i++)
        {
            (x, z) = PlayerMotion.Accelerate(x, z, -1f, 0f, VoxelConstants.WalkSpeed, true, Dt);
            if (MathF.Abs(x) < VoxelConstants.WalkSpeed * 0.5f) sawSlow = true;
        }

        Assert.True(sawSlow);
        Assert.Equal(-VoxelConstants.WalkSpeed, x, 4);
    }
}
