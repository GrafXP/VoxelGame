using System;

namespace VoxelGame;

/// <summary>What a whole chunk turned out to be, before any voxel is written.</summary>
public enum ChunkFill
{
    /// <summary>Straddles terrain or the water surface — the only kind that needs real voxels.</summary>
    Mixed = 0,

    /// <summary>Entirely above every surface in the column.</summary>
    Air,

    /// <summary>Entirely below every surface in the column, deep enough to be past the soil.</summary>
    Stone,

    /// <summary>Entirely above every surface and below the flat water line.</summary>
    Water,
}

/// <summary>
/// The surface heightmap for one chunk *column* — 32×32 heights shared by all
/// <see cref="VoxelConstants.WorldHeightChunks"/> chunks stacked above and below
/// each other — plus the min and max over it.
///
/// The min/max pair is what PLAN.md phase 3 marks [LOD-ready], and it is nearly
/// free: the heightmap gets built per column regardless, and tracking two extra
/// integers while filling it buys the underground skip immediately. A chunk
/// entirely above the max or entirely below the min usually returns a uniform
/// chunk, never allocates its 32 KB, and never reaches the mesher — which is what makes
/// a 128 m tall world cost about the same as a 16 m one.
///
/// Heights are the world Y of the primary heightmap surface, in this level's voxel
/// grid. At LOD0 the bounded overhang field may put generated solids above it or
/// air below it; the cache remains authoritative for classification margins.
///
/// Engine-free, like everything else generation touches.
/// </summary>
public sealed class HeightCache
{
    private const int Size = VoxelConstants.ChunkSize;

    private readonly int[] _surfaceY;
    private readonly BiomeSample[] _biomes;

    /// <param name="surfaceY">
    /// <see cref="VoxelConstants.ChunkSizeSquared"/> heights indexed
    /// <c>lz * ChunkSize + lx</c>. Taken by reference, not copied — the generator
    /// builds it and hands over ownership.
    /// </param>
    public HeightCache(
        int chunkX,
        int chunkZ,
        byte lod,
        int[] surfaceY,
        BiomeSample[]? biomes = null,
        PlantLayout? plants = null)
    {
        if (surfaceY.Length != VoxelConstants.ChunkSizeSquared)
        {
            throw new ArgumentException(
                $"Expected {VoxelConstants.ChunkSizeSquared} heights, got {surfaceY.Length}.",
                nameof(surfaceY));
        }

        ChunkX = chunkX;
        ChunkZ = chunkZ;
        Lod = lod;
        _surfaceY = surfaceY;
        _biomes = biomes ?? new BiomeSample[VoxelConstants.ChunkSizeSquared];
        if (_biomes.Length != VoxelConstants.ChunkSizeSquared)
        {
            throw new ArgumentException(
                $"Expected {VoxelConstants.ChunkSizeSquared} biome samples, got {_biomes.Length}.",
                nameof(biomes));
        }
        if (biomes is null) Array.Fill(_biomes, BiomeSample.Default);
        Plants = plants ?? PlantLayout.Empty;

        int min = int.MaxValue;
        int max = int.MinValue;
        foreach (int h in surfaceY)
        {
            if (h < min) min = h;
            if (h > max) max = h;
        }

        MinSurfaceY = min;
        MaxSurfaceY = max;
    }

    public int ChunkX { get; }

    public int ChunkZ { get; }

    /// <summary>Detail level these heights were sampled at. They are in that level's voxel units.</summary>
    public byte Lod { get; }

    public int MinSurfaceY { get; }

    public int MaxSurfaceY { get; }

    public PlantLayout Plants { get; }

    /// <summary>World Y of the primary heightmap surface for one column.</summary>
    public int SurfaceY(int lx, int lz) => _surfaceY[lz * Size + lx];

    public BiomeSample BiomeAt(int lx, int lz) => _biomes[lz * Size + lx];

    /// <summary>
    /// Classifies the chunk at <paramref name="chunkY"/> in this column without
    /// looking at a single voxel.
    ///
    /// The stone test carries a <see cref="VoxelConstants.SoilDepthVoxels"/>
    /// margin, and it is not optional: the lowest non-stone voxel anywhere in the
    /// column sits at <c>MinSurfaceY - SoilDepthVoxels + 1</c>, so a chunk whose
    /// top merely reaches <c>MinSurfaceY</c> still contains dirt and must not be
    /// filled with stone.
    /// </summary>
    public ChunkFill Classify(int chunkY) => Classify(chunkY, 0, cavePossible: false);

    /// <summary>
    /// Phase 5.2 classification. The bounded overhang term widens both heightmap
    /// margins; a deep chunk remains uniform stone only when the cave lattice's
    /// interval test also proves that no tunnel can enter it.
    /// </summary>
    public ChunkFill Classify(int chunkY, int overhangBandVoxels, bool cavePossible)
    {
        int bottom = Coords.ChunkToWorldAxis(chunkY);
        int top = bottom + Size - 1;
        int seaLevel = VoxelConstants.SeaLevelVoxels >> Lod;

        if (bottom > MaxSurfaceY + overhangBandVoxels)
        {
            if (bottom > seaLevel) return ChunkFill.Air;
            if (top <= seaLevel) return ChunkFill.Water;
            return ChunkFill.Mixed;
        }
        if (!cavePossible
            && top <= MinSurfaceY - overhangBandVoxels - VoxelConstants.SoilDepthVoxels)
        {
            return ChunkFill.Stone;
        }
        return ChunkFill.Mixed;
    }
}
