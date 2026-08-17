using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// PLAN.md phase 1 names negative-coordinate floor division as the classic
/// silent bug of voxel engines, because it does not crash — it puts voxels in
/// the wrong chunk on one side of the origin only, and you find out much later
/// as seams and holes at x &lt; 0. These tests are the reason the helper exists.
/// </summary>
public class CoordsTests
{
    private const int ChunkSize = VoxelConstants.ChunkSize;

    [Theory]
    // The exact case the plan calls out: C# gives -1 / 32 == 0, but voxel -1
    // lives in chunk -1.
    [InlineData(-1, 32, -1)]
    [InlineData(0, 32, 0)]
    [InlineData(31, 32, 0)]
    [InlineData(32, 32, 1)]
    [InlineData(63, 32, 1)]
    [InlineData(-32, 32, -1)]
    [InlineData(-33, 32, -2)]
    [InlineData(-64, 32, -2)]
    [InlineData(-65, 32, -3)]
    public void FloorDiv_RoundsTowardNegativeInfinity(int value, int divisor, int expected)
    {
        Assert.Equal(expected, Coords.FloorDiv(value, divisor));
    }

    [Theory]
    [InlineData(-1, 32, 31)]
    [InlineData(0, 32, 0)]
    [InlineData(31, 32, 31)]
    [InlineData(32, 32, 0)]
    [InlineData(-32, 32, 0)]
    [InlineData(-33, 32, 31)]
    [InlineData(-64, 32, 0)]
    public void FloorMod_IsAlwaysANonNegativeIndex(int value, int divisor, int expected)
    {
        Assert.Equal(expected, Coords.FloorMod(value, divisor));
    }

    [Fact]
    public void FloorMod_NeverEscapesTheChunk()
    {
        for (int world = -1000; world <= 1000; world++)
        {
            int local = Coords.WorldToLocalAxis(world);
            Assert.InRange(local, 0, ChunkSize - 1);
        }
    }

    /// <summary>
    /// The property that actually matters: splitting a world coordinate into
    /// chunk plus local and reassembling it must be the identity, on both sides
    /// of the origin.
    /// </summary>
    [Fact]
    public void ChunkAndLocalRecomposeToTheOriginalCoordinate()
    {
        for (int world = -1000; world <= 1000; world++)
        {
            int chunk = Coords.WorldToChunkAxis(world);
            int local = Coords.WorldToLocalAxis(world);
            Assert.Equal(world, Coords.ChunkToWorldAxis(chunk) + local);
        }
    }

    [Fact]
    public void WorldToChunk_PutsTheVoxelBelowTheOriginInTheNegativeChunk()
    {
        Assert.Equal(new ChunkKey(-1, -1, -1), Coords.WorldToChunk(-1, -1, -1));
        Assert.Equal(new ChunkKey(0, 0, 0), Coords.WorldToChunk(0, 0, 0));
        Assert.Equal(new ChunkKey(-1, 0, -1), Coords.WorldToChunk(-32, 31, -1));
    }

    [Fact]
    public void LocalIndex_IsABijectionOverTheWholeChunk()
    {
        var seen = new bool[VoxelConstants.ChunkVoxelCount];

        for (int y = 0; y < ChunkSize; y++)
        for (int z = 0; z < ChunkSize; z++)
        for (int x = 0; x < ChunkSize; x++)
        {
            int index = Coords.LocalIndex(x, y, z);
            Assert.InRange(index, 0, VoxelConstants.ChunkVoxelCount - 1);
            Assert.False(seen[index], $"index {index} produced twice, at ({x},{y},{z})");
            seen[index] = true;

            Coords.IndexToLocal(index, out int rx, out int ry, out int rz);
            Assert.Equal((x, y, z), (rx, ry, rz));
        }
    }

    [Fact]
    public void LocalIndex_VariesFastestAlongX()
    {
        // The generator and the Y sweep both rely on a horizontal slice being contiguous.
        Assert.Equal(1, Coords.LocalIndex(1, 0, 0) - Coords.LocalIndex(0, 0, 0));
        Assert.Equal(ChunkSize, Coords.LocalIndex(0, 0, 1) - Coords.LocalIndex(0, 0, 0));
        Assert.Equal(ChunkSize * ChunkSize, Coords.LocalIndex(0, 1, 0) - Coords.LocalIndex(0, 0, 0));
    }

    [Theory]
    [InlineData(0.0f, 0)]
    [InlineData(0.24f, 0)]
    [InlineData(0.25f, 1)]
    [InlineData(7.99f, 31)]
    // Below the origin a truncating cast would give 0 and put this voxel in the
    // wrong chunk, exactly like the integer case above.
    [InlineData(-0.01f, -1)]
    [InlineData(-0.25f, -1)]
    [InlineData(-0.26f, -2)]
    public void WorldPosToVoxelAxis_FloorsBelowTheOrigin(float meters, int expected)
    {
        Assert.Equal(expected, Coords.WorldPosToVoxelAxis(meters));
    }

    [Fact]
    public void InChunk_RejectsNegativesAndOverflow()
    {
        Assert.True(Coords.InChunk(0, 0, 0));
        Assert.True(Coords.InChunk(31, 31, 31));
        Assert.False(Coords.InChunk(-1, 0, 0));
        Assert.False(Coords.InChunk(0, 32, 0));
        Assert.False(Coords.InChunk(0, 0, int.MinValue));
    }
}
