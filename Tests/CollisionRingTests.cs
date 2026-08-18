using Xunit;

namespace VoxelGame.Tests;

public class CollisionRingTests
{
    private const int R = VoxelConstants.CollisionRadiusChunks;

    private static ChunkKey At(int x, int y, int z) => new(x, y, z);

    [Fact]
    public void BuildsTheChunkThePlayerIsStandingIn()
    {
        Assert.True(CollisionRing.ShouldBuild(At(4, 3, -2), 4, 3, -2));
    }

    [Fact]
    public void BuildsOutToTheRadiusAndNoFurther()
    {
        Assert.True(CollisionRing.ShouldBuild(At(R, 0, 0), 0, 0, 0));
        Assert.False(CollisionRing.ShouldBuild(At(R + 1, 0, 0), 0, 0, 0));
    }

    [Fact]
    public void TheRingIsRoundNotSquare()
    {
        // A corner at (R, R, R) is R*sqrt(3) away — well outside the radius, and
        // building it would be most of a cube's worth of trimesh nobody can touch.
        Assert.False(CollisionRing.ShouldBuild(At(R, R, R), 0, 0, 0));
    }

    [Fact]
    public void VerticalDistanceCounts()
    {
        // Unlike the streaming radii, this one is 3D: a column is 16 chunks tall
        // and the player touches two of them.
        Assert.False(CollisionRing.ShouldBuild(At(0, R + 1, 0), 0, 0, 0));
        Assert.False(CollisionRing.ShouldKeep(At(0, VoxelConstants.WorldHeightChunks - 1, 0), 0, 0, 0));
    }

    [Fact]
    public void KeepRadiusIsStrictlyWiderThanBuildRadius()
    {
        // The hysteresis. Without a gap here, a player pacing back and forth
        // across one chunk boundary rebuilds the same trimesh every step — which
        // costs about 2 ms each and shows up only as a frame-time spike.
        Assert.True(VoxelConstants.CollisionKeepRadiusChunks > VoxelConstants.CollisionRadiusChunks);

        ChunkKey justOutside = At(R + 1, 0, 0);
        Assert.False(CollisionRing.ShouldBuild(justOutside, 0, 0, 0));
        Assert.True(CollisionRing.ShouldKeep(justOutside, 0, 0, 0));
    }

    [Fact]
    public void EverythingBuiltIsAlsoWorthKeeping()
    {
        for (int y = -R - 2; y <= R + 2; y++)
        for (int z = -R - 2; z <= R + 2; z++)
        for (int x = -R - 2; x <= R + 2; x++)
        {
            ChunkKey key = At(x, y, z);
            if (CollisionRing.ShouldBuild(key, 0, 0, 0))
            {
                Assert.True(CollisionRing.ShouldKeep(key, 0, 0, 0),
                    $"{key} is built but not kept, so it would be freed the frame after it is made.");
            }
        }
    }

    [Fact]
    public void DistanceIsMeasuredFromTheFocusNotTheOrigin()
    {
        Assert.Equal(0, CollisionRing.DistanceSquared(At(100, 5, -60), 100, 5, -60));
        Assert.Equal(14, CollisionRing.DistanceSquared(At(101, 7, -57), 100, 5, -60));
    }

    [Fact]
    public void RingIsSmallEnoughToBeAffordable()
    {
        int inRange = 0;
        for (int y = -R; y <= R; y++)
        for (int z = -R; z <= R; z++)
        for (int x = -R; x <= R; x++)
        {
            if (CollisionRing.ShouldBuild(At(x, y, z), 0, 0, 0)) inRange++;
        }

        // Only the few of these that straddle the surface ever get a body, but the
        // slot count is the ceiling and it has to stay a ceiling worth having.
        Assert.InRange(inRange, 1, 200);
    }
}
