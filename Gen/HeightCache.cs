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
/// a 256 m tall world cost about the same as a much shorter one away from cliffs.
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
    private readonly int[]? _overhangBands;
    private readonly float[]? _mountainOverhangWeights;
    private readonly int _minSurfaceFloorY;
    private readonly int _maxSurfaceCeilingY;
    private readonly int _minBorderSurfaceCeilingY;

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
        PlantLayout? plants = null,
        int[]? overhangBands = null,
        float[]? mountainOverhangWeights = null,
        int? minBorderSurfaceCeilingY = null)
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

        if (overhangBands is not null && overhangBands.Length != VoxelConstants.ChunkSizeSquared)
        {
            throw new ArgumentException(
                $"Expected {VoxelConstants.ChunkSizeSquared} overhang bands, got {overhangBands.Length}.",
                nameof(overhangBands));
        }
        if (mountainOverhangWeights is not null
            && mountainOverhangWeights.Length != VoxelConstants.ChunkSizeSquared)
        {
            throw new ArgumentException(
                $"Expected {VoxelConstants.ChunkSizeSquared} mountain weights, got {mountainOverhangWeights.Length}.",
                nameof(mountainOverhangWeights));
        }
        if (mountainOverhangWeights is not null && overhangBands is null)
        {
            throw new ArgumentException(
                "Mountain overhang weights require matching overhang bands.",
                nameof(mountainOverhangWeights));
        }

        _overhangBands = overhangBands;
        _mountainOverhangWeights = mountainOverhangWeights;
        _minBorderSurfaceCeilingY = minBorderSurfaceCeilingY ?? int.MaxValue;

        int min = int.MaxValue;
        int max = int.MinValue;
        int minFloor = int.MaxValue;
        int maxCeiling = int.MinValue;
        for (int i = 0; i < surfaceY.Length; i++)
        {
            int h = surfaceY[i];
            if (h < min) min = h;
            if (h > max) max = h;
            int band = overhangBands?[i] ?? 0;
            if (h - band < minFloor) minFloor = h - band;
            if (h + band > maxCeiling) maxCeiling = h + band;
        }

        MinSurfaceY = min;
        MaxSurfaceY = max;
        _minSurfaceFloorY = minFloor;
        _maxSurfaceCeilingY = maxCeiling;
    }

    public int ChunkX { get; }

    public int ChunkZ { get; }

    /// <summary>Detail level these heights were sampled at. They are in that level's voxel units.</summary>
    public byte Lod { get; }

    public int MinSurfaceY { get; }

    public int MaxSurfaceY { get; }

    public PlantLayout Plants { get; }

    /// <summary>Whether any column blends in the broad macro-mountain density field.</summary>
    public bool HasMountainOverhang => _mountainOverhangWeights is not null;

    /// <summary>World Y of the primary heightmap surface for one column.</summary>
    public int SurfaceY(int lx, int lz) => _surfaceY[lz * Size + lx];

    public BiomeSample BiomeAt(int lx, int lz) => _biomes[lz * Size + lx];

    /// <summary>Hard density displacement bound for one generated column.</summary>
    public int OverhangBand(int lx, int lz) =>
        _overhangBands?[lz * Size + lx] ?? VoxelConstants.OverhangBandVoxels;

    /// <summary>Blend from ordinary undercuts to broad macro-mountain folds.</summary>
    public float MountainOverhangWeight(int lx, int lz) =>
        _mountainOverhangWeights?[lz * Size + lx] ?? 0f;

    public int MinSurfaceFloorY(int fallbackBand) =>
        _overhangBands is null ? MinSurfaceY - fallbackBand : _minSurfaceFloorY;

    public int MaxSurfaceCeilingY(int fallbackBand) =>
        _overhangBands is null ? MaxSurfaceY + fallbackBand : _maxSurfaceCeilingY;

    /// <summary>
    /// True when a nominally uniform stone chunk can have a visible side face at
    /// this column's horizontal boundary. BuildColumn samples a one-voxel ring
    /// from adjacent columns so tall cliff walls are not discarded by the same
    /// uniform-chunk optimization that correctly removes buried stone.
    /// </summary>
    public bool MayExposeUniformStone(int chunkY)
    {
        int top = Coords.ChunkToWorldAxis(chunkY) + Size - 1;
        return top > _minBorderSurfaceCeilingY;
    }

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

        int minSurfaceFloor = _overhangBands is null
            ? MinSurfaceY - overhangBandVoxels
            : _minSurfaceFloorY;
        int maxSurfaceCeiling = _overhangBands is null
            ? MaxSurfaceY + overhangBandVoxels
            : _maxSurfaceCeilingY;

        if (bottom > maxSurfaceCeiling)
        {
            if (bottom > seaLevel) return ChunkFill.Air;
            if (top <= seaLevel) return ChunkFill.Water;
            return ChunkFill.Mixed;
        }
        if (!cavePossible
            && top <= minSurfaceFloor - VoxelConstants.SoilDepthVoxels)
        {
            return ChunkFill.Stone;
        }
        return ChunkFill.Mixed;
    }
}
