using System;
using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// The min/max classification decides, for the large majority of the view
/// volume, that a chunk needs no voxels, no mesh and no node at all. Getting it
/// wrong in one direction wastes the entire optimization; getting it wrong in the
/// other fills soil with stone or punches holes in the ground.
/// </summary>
public class HeightCacheTests
{
    private const int Size = VoxelConstants.ChunkSize;
    private const int Soil = VoxelConstants.SoilDepthVoxels;

    private static HeightCache Flat(int height)
    {
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(heights, height);
        return new HeightCache(0, 0, 0, heights);
    }

    [Fact]
    public void MinAndMaxBracketEveryColumn()
    {
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        for (int i = 0; i < heights.Length; i++)
        {
            heights[i] = 100 + (i * 37 % 61) - 30;
        }

        var cache = new HeightCache(3, -4, 0, heights);

        foreach (int h in heights)
        {
            Assert.InRange(h, cache.MinSurfaceY, cache.MaxSurfaceY);
        }

        Assert.Contains(cache.MinSurfaceY, heights);
        Assert.Contains(cache.MaxSurfaceY, heights);
    }

    [Fact]
    public void HeightsAreIndexedByXThenZ()
    {
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        heights[0 * Size + 1] = 10;   // lx = 1, lz = 0
        heights[1 * Size + 0] = 20;   // lx = 0, lz = 1

        var cache = new HeightCache(0, 0, 0, heights);

        Assert.Equal(10, cache.SurfaceY(1, 0));
        Assert.Equal(20, cache.SurfaceY(0, 1));
    }

    [Fact]
    public void ChunkKeyAndLodAreCarriedThrough()
    {
        var cache = new HeightCache(5, -7, 2, new int[VoxelConstants.ChunkSizeSquared]);

        Assert.Equal(5, cache.ChunkX);
        Assert.Equal(-7, cache.ChunkZ);
        Assert.Equal(2, cache.Lod);
    }

    [Fact]
    public void BiomeSamplesAreCarriedWithTheirColumns()
    {
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        var biomes = new BiomeSample[VoxelConstants.ChunkSizeSquared];
        biomes[3 * Size + 7] = BiomeSample.Default with
        {
            Weights = BiomeWeights.Pure(BiomeKind.Desert),
        };

        var cache = new HeightCache(0, 0, 0, heights, biomes);

        Assert.Equal(1f, cache.BiomeAt(7, 3).DesertWeight);
    }

    [Fact]
    public void AWrongLengthHeightmapIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new HeightCache(0, 0, 0, new int[16]));
    }

    [Fact]
    public void ChunksAboveSubmergedTerrainAreWaterUntilTheyClearSeaLevel()
    {
        // Surface at 100, so chunk 3 spans voxels 96..127 and straddles it while
        // chunk 4 starts at 128 and is entirely below the water line.
        HeightCache cache = Flat(100);

        Assert.Equal(ChunkFill.Mixed, cache.Classify(3));
        Assert.Equal(ChunkFill.Water, cache.Classify(4));
        Assert.Equal(ChunkFill.Air, cache.Classify(15));
    }

    [Fact]
    public void TheChunkStartingOneVoxelAboveASubmergedSurfaceIsWater()
    {
        // Surface exactly at a chunk boundary minus one: chunk 3 ends at 95.
        HeightCache cache = Flat(95);

        Assert.Equal(ChunkFill.Mixed, cache.Classify(2));
        Assert.Equal(ChunkFill.Water, cache.Classify(3));
    }

    [Fact]
    public void ChunksWellBelowTheSurfaceAreStone()
    {
        HeightCache cache = Flat(200);

        Assert.Equal(ChunkFill.Stone, cache.Classify(0));
        Assert.Equal(ChunkFill.Stone, cache.Classify(4));
        Assert.Equal(ChunkFill.Mixed, cache.Classify(6));
    }

    [Fact]
    public void TheSoilMarginKeepsTheChunkUnderTheSurfaceOutOfStone()
    {
        // Surface at exactly the top of chunk 4 (voxel 159). That chunk plainly
        // has soil in it. The one below tops out at 127, which is 32 voxels down
        // — comfortably past the soil — so it is stone.
        HeightCache cache = Flat(159);

        Assert.Equal(ChunkFill.Mixed, cache.Classify(4));
        Assert.Equal(ChunkFill.Stone, cache.Classify(3));
    }

    [Fact]
    public void StoneStartsExactlyOneVoxelBelowTheDeepestSoil()
    {
        // The lowest non-stone voxel is at MinSurfaceY - Soil + 1. A chunk whose
        // top lands on it must be Mixed; one voxel lower must be Stone. Off by
        // one here and the deepest dirt layer silently turns to stone.
        int top = 128 - 1;

        HeightCache justTooHigh = Flat(top + Soil - 1);
        Assert.Equal(ChunkFill.Mixed, justTooHigh.Classify(3));

        HeightCache justDeepEnough = Flat(top + Soil);
        Assert.Equal(ChunkFill.Stone, justDeepEnough.Classify(3));
    }

    [Fact]
    public void ARaggedColumnIsMixedAcrossItsWholeSurfaceRange()
    {
        // One tall spike is enough to force every chunk it reaches to be real.
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(heights, 100);
        heights[10 * Size + 10] = 200;

        var cache = new HeightCache(0, 0, 0, heights);

        Assert.Equal(100, cache.MinSurfaceY);
        Assert.Equal(200, cache.MaxSurfaceY);

        // Chunk 4 (128..159) is above the flat ground but inside the spike.
        Assert.Equal(ChunkFill.Mixed, cache.Classify(4));
        // Chunk 1 (32..63) is below every surface, spike included, and clear of the
        // soil margin under the flat ground at 100. Chunk 2 ends at 95, which is
        // inside that margin — which is the whole point of the margin.
        Assert.Equal(ChunkFill.Stone, cache.Classify(1));
        // Chunk 7 (224..255) clears the spike.
        Assert.Equal(ChunkFill.Air, cache.Classify(7));
    }

    [Fact]
    public void OverhangBandWidensTheAirAndStoneMargins()
    {
        HeightCache cache = Flat(100);
        const int band = 12;

        // Chunk 3 begins above the heightmap but still intersects a possible bulge.
        Assert.Equal(ChunkFill.Mixed, cache.Classify(3, band, cavePossible: false));
        Assert.Equal(ChunkFill.Water, cache.Classify(4, band, cavePossible: false));

        // A chunk must clear both the overhang band and soil depth before it is
        // safe to collapse to uniform stone.
        Assert.Equal(ChunkFill.Mixed, cache.Classify(2, band, cavePossible: false));
        Assert.Equal(ChunkFill.Stone, cache.Classify(1, band, cavePossible: false));
    }

    [Fact]
    public void APossibleCavePreventsUniformStoneClassification()
    {
        HeightCache cache = Flat(200);

        Assert.Equal(ChunkFill.Stone, cache.Classify(1, 12, cavePossible: false));
        Assert.Equal(ChunkFill.Mixed, cache.Classify(1, 12, cavePossible: true));
    }

    [Fact]
    public void UniformStoneBesideADeepDropIsStillMarkedForMeshing()
    {
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        int[] bands = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(heights, 800);
        Array.Fill(bands, VoxelConstants.OverhangBandVoxels);

        // This column is solid through chunk 10, but an immediately adjacent
        // surface ends at y=212. Its high stone must own the visible cliff faces
        // above that point even though its voxel payload collapses to uniform.
        var cache = new HeightCache(
            0,
            0,
            0,
            heights,
            overhangBands: bands,
            minBorderSurfaceCeilingY: 212);

        Assert.Equal(ChunkFill.Stone, cache.Classify(10, 0, cavePossible: false));
        Assert.True(cache.MayExposeUniformStone(10));
        Assert.False(cache.MayExposeUniformStone(5));
    }

    [Fact]
    public void WaterSurfaceStraddlesAChunkAtEveryPlannedLod()
    {
        for (int lod = 0; lod < 4; lod++)
        {
            int sea = VoxelConstants.SeaLevelVoxels >> lod;
            Assert.NotEqual(Size - 1, Coords.FloorMod(sea, Size));
        }
    }
}
