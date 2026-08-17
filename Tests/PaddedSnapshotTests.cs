using System.Collections.Generic;
using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// The snapshot is what the mesher believes about the world, so a border it
/// copies wrongly shows up as holes or floating faces at chunk seams — far from
/// the actual mistake. These pin down every class of neighbor: face, edge and
/// corner.
/// </summary>
public class PaddedSnapshotTests
{
    private const int Size = VoxelConstants.ChunkSize;
    private const int Last = Size - 1;

    private static Chunk Solid(ChunkKey key, VoxelType type = VoxelType.Stone) => new(key, type);

    /// <summary>A lookup over a fixed set of neighbors; anything absent reads as air.</summary>
    private static System.Func<ChunkKey, Chunk?> Lookup(Dictionary<ChunkKey, Chunk> chunks) =>
        key => chunks.TryGetValue(key, out Chunk? c) ? c : null;

    [Fact]
    public void CenterChunkLandsAtLocalCoordinatesUnshifted()
    {
        var chunk = new Chunk(new ChunkKey(0, 0, 0));
        chunk.Set(0, 0, 0, VoxelType.Stone);
        chunk.Set(Last, Last, Last, VoxelType.Grass);
        chunk.Set(1, 2, 3, VoxelType.Sand);

        PaddedSnapshot snapshot = PaddedSnapshot.Build(chunk);

        Assert.Equal(VoxelType.Stone, snapshot.Get(0, 0, 0));
        Assert.Equal(VoxelType.Grass, snapshot.Get(Last, Last, Last));
        Assert.Equal(VoxelType.Sand, snapshot.Get(1, 2, 3));
        // An off-by-one in the padding offset would show up here as a transposed read.
        Assert.Equal(VoxelType.Air, snapshot.Get(3, 2, 1));
    }

    [Fact]
    public void WithoutNeighborsTheBorderIsAir()
    {
        var chunk = new Chunk(new ChunkKey(0, 0, 0), VoxelType.Stone);

        PaddedSnapshot snapshot = PaddedSnapshot.Build(chunk);

        foreach (int outside in new[] { -1, Size })
        {
            Assert.Equal(VoxelType.Air, snapshot.Get(outside, 5, 5));
            Assert.Equal(VoxelType.Air, snapshot.Get(5, outside, 5));
            Assert.Equal(VoxelType.Air, snapshot.Get(5, 5, outside));
        }
    }

    [Theory]
    // Each face neighbor contributes the single layer of voxels facing the center.
    [InlineData(-1, 0, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(0, 0, 1)]
    public void FaceNeighborFillsItsBorderSlab(int ox, int oy, int oz)
    {
        var center = new ChunkKey(0, 0, 0);
        var chunks = new Dictionary<ChunkKey, Chunk>
        {
            [center.Offset(ox, oy, oz)] = Solid(center.Offset(ox, oy, oz)),
        };

        PaddedSnapshot snapshot = PaddedSnapshot.Build(new Chunk(center), Lookup(chunks));

        // Sweep the whole slab, not one voxel, so a partially-copied region fails.
        for (int a = 0; a < Size; a++)
        for (int b = 0; b < Size; b++)
        {
            (int x, int y, int z) = (ox, oy, oz) switch
            {
                (-1, 0, 0) => (-1, a, b),
                (1, 0, 0) => (Size, a, b),
                (0, -1, 0) => (a, -1, b),
                (0, 1, 0) => (a, Size, b),
                (0, 0, -1) => (a, b, -1),
                _ => (a, b, Size),
            };
            Assert.Equal(VoxelType.Stone, snapshot.Get(x, y, z));
        }
    }

    [Fact]
    public void FaceNeighborContributesTheLayerNearestTheCenter()
    {
        // The -X neighbor must hand over its x=31 plane, not its x=0 plane.
        var center = new ChunkKey(0, 0, 0);
        var below = center.Offset(-1, 0, 0);

        var neighbor = new Chunk(below);
        neighbor.Set(Last, 7, 9, VoxelType.Grass);  // touching the center chunk
        neighbor.Set(0, 7, 9, VoxelType.Sand);      // far side, must not appear

        PaddedSnapshot snapshot = PaddedSnapshot.Build(
            new Chunk(center),
            Lookup(new Dictionary<ChunkKey, Chunk> { [below] = neighbor }));

        Assert.Equal(VoxelType.Grass, snapshot.Get(-1, 7, 9));
    }

    [Fact]
    public void EdgeNeighborFillsTheOneVoxelRunAlongTheSharedEdge()
    {
        // AO on a boundary face samples diagonally, so edge neighbors matter.
        var center = new ChunkKey(0, 0, 0);
        var edge = center.Offset(-1, -1, 0);

        PaddedSnapshot snapshot = PaddedSnapshot.Build(
            new Chunk(center),
            Lookup(new Dictionary<ChunkKey, Chunk> { [edge] = Solid(edge) }));

        for (int z = 0; z < Size; z++)
        {
            Assert.Equal(VoxelType.Stone, snapshot.Get(-1, -1, z));
        }

        Assert.Equal(VoxelType.Air, snapshot.Get(-1, -1, -1));
        Assert.Equal(VoxelType.Air, snapshot.Get(-1, -1, Size));
    }

    [Fact]
    public void CornerNeighborFillsExactlyOneVoxel()
    {
        var center = new ChunkKey(0, 0, 0);
        var corner = center.Offset(1, 1, 1);

        PaddedSnapshot snapshot = PaddedSnapshot.Build(
            new Chunk(center),
            Lookup(new Dictionary<ChunkKey, Chunk> { [corner] = Solid(corner) }));

        Assert.Equal(VoxelType.Stone, snapshot.Get(Size, Size, Size));
        Assert.Equal(VoxelType.Air, snapshot.Get(Last, Size, Size));
        Assert.Equal(VoxelType.Air, snapshot.Get(Size, Last, Size));
        Assert.Equal(VoxelType.Air, snapshot.Get(Size, Size, Last));
    }

    [Fact]
    public void AllTwentySixNeighborsAreRead()
    {
        var center = new ChunkKey(0, 0, 0);
        var chunks = new Dictionary<ChunkKey, Chunk>();
        for (int ox = -1; ox <= 1; ox++)
        for (int oy = -1; oy <= 1; oy++)
        for (int oz = -1; oz <= 1; oz++)
        {
            if (ox == 0 && oy == 0 && oz == 0) continue;
            ChunkKey key = center.Offset(ox, oy, oz);
            chunks[key] = Solid(key);
        }

        PaddedSnapshot snapshot = PaddedSnapshot.Build(new Chunk(center), Lookup(chunks));

        // Every voxel of the shell is solid, every voxel of the interior is air.
        for (int x = -1; x <= Size; x++)
        for (int y = -1; y <= Size; y++)
        for (int z = -1; z <= Size; z++)
        {
            bool onShell = x is -1 or Size || y is -1 or Size || z is -1 or Size;
            Assert.Equal(onShell ? VoxelType.Stone : VoxelType.Air, snapshot.Get(x, y, z));
        }
    }

    [Fact]
    public void NonUniformNeighborIsCopiedPerVoxelNotAsABlock()
    {
        var center = new ChunkKey(0, 0, 0);
        var above = center.Offset(0, 1, 0);

        // Checkerboard the neighbor's bottom layer; a block fill would flatten it.
        var neighbor = new Chunk(above);
        for (int x = 0; x < Size; x++)
        for (int z = 0; z < Size; z++)
        {
            if ((x + z) % 2 == 0) neighbor.Set(x, 0, z, VoxelType.Dirt);
        }

        PaddedSnapshot snapshot = PaddedSnapshot.Build(
            new Chunk(center),
            Lookup(new Dictionary<ChunkKey, Chunk> { [above] = neighbor }));

        for (int x = 0; x < Size; x++)
        for (int z = 0; z < Size; z++)
        {
            VoxelType expected = (x + z) % 2 == 0 ? VoxelType.Dirt : VoxelType.Air;
            Assert.Equal(expected, snapshot.Get(x, Size, z));
        }
    }

    [Fact]
    public void SnapshotKeepsTheCenterKey()
    {
        var key = new ChunkKey(3, -2, 7);
        Assert.Equal(key, PaddedSnapshot.Build(new Chunk(key)).Key);
    }

    [Fact]
    public void PaddingIsExactlyOneVoxelOnEachSide()
    {
        // 34³ is not arbitrary: it is what AO's diagonal reach needs and no more.
        Assert.Equal(VoxelConstants.ChunkSize + 2, PaddedSnapshot.Size);
        Assert.Equal(34 * 34 * 34, PaddedSnapshot.VoxelCount);
    }
}
