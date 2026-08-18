using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// The uniform-until-written layout is a memory optimization that is only worth
/// anything if it actually declines to allocate. These pin that behavior down.
/// </summary>
public class ChunkTests
{
    private static Chunk NewChunk(VoxelType fill = VoxelType.Air) =>
        new(new ChunkKey(0, 0, 0), fill);

    [Fact]
    public void FreshChunkIsUniformAndAllocatesNothing()
    {
        Chunk chunk = NewChunk();

        Assert.True(chunk.IsUniform);
        Assert.True(chunk.IsEmpty);
        Assert.Equal(VoxelType.Air, chunk.UniformValue);
        Assert.True(chunk.Raw.IsEmpty);
    }

    [Fact]
    public void WritingTheValueAUniformChunkAlreadyHoldsDoesNotMaterialize()
    {
        Chunk chunk = NewChunk(VoxelType.Stone);

        chunk.Set(5, 5, 5, VoxelType.Stone);

        // This is the whole point: a solid-stone chunk being regenerated or
        // rewritten with stone must stay one byte, not become 32 KB.
        Assert.True(chunk.IsUniform);
        Assert.True(chunk.Raw.IsEmpty);
    }

    [Fact]
    public void FirstDifferingWriteMaterializesAndPreservesTheFill()
    {
        Chunk chunk = NewChunk(VoxelType.Stone);

        chunk.Set(5, 5, 5, VoxelType.Air);

        Assert.False(chunk.IsUniform);
        Assert.Equal(VoxelConstants.ChunkVoxelCount, chunk.Raw.Length);
        Assert.Equal(VoxelType.Air, chunk.Get(5, 5, 5));
        // Every other voxel must still be the old uniform value.
        Assert.Equal(VoxelType.Stone, chunk.Get(5, 5, 6));
        Assert.Equal(VoxelType.Stone, chunk.Get(0, 0, 0));
        Assert.Equal(VoxelType.Stone, chunk.Get(31, 31, 31));
    }

    [Fact]
    public void MaterializingFromAirLeavesEverythingElseAir()
    {
        Chunk chunk = NewChunk();

        chunk.Set(1, 2, 3, VoxelType.Grass);

        Assert.Equal(VoxelType.Grass, chunk.Get(1, 2, 3));
        Assert.Equal(VoxelType.Air, chunk.Get(3, 2, 1));
        Assert.False(chunk.IsEmpty);
    }

    [Fact]
    public void WritesLandOnDistinctVoxels()
    {
        Chunk chunk = NewChunk();

        // Neighbors along each axis, to catch an index that transposes them.
        chunk.Set(1, 0, 0, VoxelType.Stone);
        chunk.Set(0, 1, 0, VoxelType.Dirt);
        chunk.Set(0, 0, 1, VoxelType.Sand);

        Assert.Equal(VoxelType.Stone, chunk.Get(1, 0, 0));
        Assert.Equal(VoxelType.Dirt, chunk.Get(0, 1, 0));
        Assert.Equal(VoxelType.Sand, chunk.Get(0, 0, 1));
        Assert.Equal(VoxelType.Air, chunk.Get(0, 0, 0));
    }

    [Fact]
    public void TryCollapseDropsTheArrayOnlyWhenEveryVoxelMatches()
    {
        Chunk chunk = NewChunk();
        chunk.Set(0, 0, 0, VoxelType.Stone);

        Assert.False(chunk.TryCollapse());
        Assert.False(chunk.IsUniform);

        for (int i = 0; i < VoxelConstants.ChunkVoxelCount; i++)
        {
            chunk.SetByIndex(i, VoxelType.Stone);
        }

        Assert.True(chunk.TryCollapse());
        Assert.True(chunk.IsUniform);
        Assert.Equal(VoxelType.Stone, chunk.UniformValue);
        Assert.True(chunk.IsOpaqueUniform);
    }

    [Fact]
    public void FillReleasesTheArray()
    {
        Chunk chunk = NewChunk();
        chunk.Set(4, 4, 4, VoxelType.Grass);
        Assert.False(chunk.IsUniform);

        chunk.Fill(VoxelType.Air);

        Assert.True(chunk.IsUniform);
        Assert.True(chunk.IsEmpty);
        Assert.Equal(VoxelType.Air, chunk.Get(4, 4, 4));
    }

    [Fact]
    public void VoxelBehaviorUsesIndependentPropertyFlags()
    {
        Assert.False(VoxelType.Air.IsOpaque());
        Assert.False(VoxelType.Air.IsCollidable());
        Assert.False(VoxelType.Air.IsFluid());

        foreach (VoxelType terrain in new[]
                 { VoxelType.Stone, VoxelType.Dirt, VoxelType.Grass, VoxelType.Sand })
        {
            Assert.True(terrain.IsOpaque());
            Assert.True(terrain.IsCollidable());
            Assert.False(terrain.IsFluid());
        }

        Assert.True(VoxelType.Cloud.IsOpaque());
        Assert.False(VoxelType.Cloud.IsCollidable());
        Assert.False(VoxelType.Cloud.IsFluid());

        Assert.False(VoxelType.Water.IsOpaque());
        Assert.False(VoxelType.Water.IsCollidable());
        Assert.True(VoxelType.Water.IsFluid());

        foreach (VoxelType natural in new[]
                 {
                     VoxelType.Snow, VoxelType.Trunk, VoxelType.Leaves,
                     VoxelType.DryGrass, VoxelType.Mud, VoxelType.Gravel,
                     VoxelType.RedSand, VoxelType.Moss, VoxelType.Podzol,
                 })
        {
            Assert.True(natural.IsOpaque());
            Assert.True(natural.IsCollidable());
            Assert.False(natural.IsFluid());
        }
    }

    [Fact]
    public void ChunkKeyCarriesLodAndDerivesItsWorldScale()
    {
        var lod0 = new ChunkKey(1, 0, -2);
        Assert.Equal(0, lod0.Lod);
        Assert.Equal(VoxelConstants.VoxelSize, lod0.VoxelScale);
        Assert.Equal(VoxelConstants.ChunkWorldSize, lod0.WorldSize);
        Assert.Equal((8f, 0f, -16f), lod0.OriginMeters);

        // Section 6: each level doubles voxel size and chunk extent.
        var lod2 = new ChunkKey(1, 0, -2, 2);
        Assert.Equal(VoxelConstants.VoxelSize * 4, lod2.VoxelScale);
        Assert.Equal(VoxelConstants.ChunkWorldSize * 4, lod2.WorldSize);
        Assert.Equal((32f, 0f, -64f), lod2.OriginMeters);
    }

    [Fact]
    public void ChunkKeysDifferingOnlyByLodAreDistinct()
    {
        // They index different grids, so a dictionary must never conflate them.
        Assert.NotEqual(new ChunkKey(1, 2, 3, 0), new ChunkKey(1, 2, 3, 1));
    }
}
