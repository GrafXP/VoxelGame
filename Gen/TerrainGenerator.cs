using System;

namespace VoxelGame;

/// <summary>
/// Turns a seed and a world position into voxels. A 2D heightmap is the primary
/// driver, per PLAN.md phase 3: sampling 3D noise for all 32,768 voxels of a
/// chunk is roughly 32x the work of sampling a 32×32 heightmap, and overhangs
/// have to earn that. The 3D pass is deferred to the cave work in section 9.
///
/// Engine-free and immutable, so a single instance serves every worker thread in
/// phase 4 and the whole thing unit-tests without Godot.
/// </summary>
public sealed class TerrainGenerator
{
    private const int Size = VoxelConstants.ChunkSize;

    private readonly Noise _height;
    private readonly Noise _warpX;
    private readonly Noise _warpZ;

    public TerrainGenerator(int seed = VoxelConstants.WorldSeed)
    {
        Seed = seed;

        // Three decorrelated fields from one seed. If the warp shared the height
        // field's seed the displacement would correlate with what it displaces,
        // which cancels out into no warp at all in exactly the places it matters.
        _height = new Noise(seed);
        _warpX = new Noise(seed ^ 0x51ED2701);
        _warpZ = new Noise(seed ^ 0x2F1B3A55);
    }

    public int Seed { get; }

    /// <summary>
    /// Surface height above <paramref name="wx"/>, <paramref name="wz"/>, where
    /// all three coordinates are in the voxel grid of <paramref name="lod"/>.
    ///
    /// [LOD-ready] The level is honored two ways, both of which matter later
    /// (PLAN.md 6.6). The sample position is converted to *meters* first, so a
    /// point in the world gets the same noise input at every level and coarse
    /// terrain lines up with fine terrain instead of drifting. And the octave
    /// count comes from the level's Nyquist limit, so coarse levels are sampled
    /// directly at their own spacing rather than generated fine and downsampled.
    /// </summary>
    public float GetHeight(int wx, int wz, int lod)
    {
        float cell = VoxelConstants.VoxelSize * (1 << lod);
        return HeightInBaseVoxels(wx * cell, wz * cell, cell) / (1 << lod);
    }

    /// <summary>World Y of the topmost solid voxel, in the voxel grid of <paramref name="lod"/>.</summary>
    public int SurfaceY(int wx, int wz, int lod) => (int)MathF.Floor(GetHeight(wx, wz, lod));

    /// <summary>
    /// Samples the 32×32 heightmap shared by every chunk in one column. This is
    /// the whole reason chunk generation is cheap: 1,024 noise samples serve all
    /// 16 chunks of the column, and the min/max that falls out of them decides
    /// most of those chunks without touching a voxel.
    /// </summary>
    public HeightCache BuildColumn(int chunkX, int chunkZ, byte lod = 0)
    {
        int[] surface = new int[VoxelConstants.ChunkSizeSquared];
        int baseX = Coords.ChunkToWorldAxis(chunkX);
        int baseZ = Coords.ChunkToWorldAxis(chunkZ);

        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            surface[lz * Size + lx] = SurfaceY(baseX + lx, baseZ + lz, lod);
        }

        return new HeightCache(chunkX, chunkZ, lod, surface);
    }

    /// <summary>Generates one chunk, sampling its column heightmap first. Convenience for tests and one-offs.</summary>
    public Chunk Generate(ChunkKey key) => Generate(key, BuildColumn(key.X, key.Z, key.Lod));

    /// <summary>
    /// Generates one chunk against an already-sampled column. Uniform chunks
    /// return without allocating their array at all — that is the phase 3 payoff,
    /// and it is why the caller passes the column in rather than the chunk
    /// fetching it.
    /// </summary>
    public Chunk Generate(ChunkKey key, HeightCache column)
    {
        switch (column.Classify(key.Y))
        {
            case ChunkFill.Air: return new Chunk(key, VoxelType.Air);
            case ChunkFill.Stone: return new Chunk(key, VoxelType.Stone);
        }

        var chunk = new Chunk(key, VoxelType.Air);

        int bottom = Coords.ChunkToWorldAxis(key.Y);
        int seaLevel = VoxelConstants.SeaLevelVoxels >> key.Lod;
        int beach = VoxelConstants.BeachHeightVoxels >> key.Lod;

        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            int surface = column.SurfaceY(lx, lz);

            // Negative when the whole column of this chunk is above the surface,
            // which just skips the loop.
            int topLocal = Math.Min(Size - 1, surface - bottom);

            for (int ly = 0; ly <= topLocal; ly++)
            {
                chunk.Set(lx, ly, lz, Material(bottom + ly, surface, seaLevel, beach));
            }
        }

        // A chunk the classifier called Mixed can still come out uniform when the
        // surface only grazes it — every column solid to the top, or none of them
        // solid at all. Collapsing gets the 32 KB back and lets it skip meshing.
        chunk.TryCollapse();
        return chunk;
    }

    /// <summary>
    /// Material by depth below the surface (PLAN.md phase 3): grass, then dirt,
    /// then stone, with sand near the water line.
    ///
    /// <paramref name="soilDepth"/> is deliberately measured in the level's own
    /// voxels rather than meters, so it agrees exactly with the margin
    /// <see cref="HeightCache.Classify"/> uses. A coarse level therefore gets a
    /// thicker soil band in world terms, which is invisible — only the topmost
    /// voxel of a column is ever drawn.
    /// </summary>
    private static VoxelType Material(int y, int surfaceY, int seaLevel, int beach)
    {
        int depth = surfaceY - y;

        if (depth >= VoxelConstants.SoilDepthVoxels) return VoxelType.Stone;
        if (surfaceY <= seaLevel + beach) return VoxelType.Sand;
        return depth == 0 ? VoxelType.Grass : VoxelType.Dirt;
    }

    /// <summary>
    /// The height field itself, taking meters and returning LOD0 voxels.
    /// <paramref name="cell"/> is the sampling grid spacing in meters, which is
    /// what the Nyquist octave clamp keys off.
    /// </summary>
    private float HeightInBaseVoxels(float mx, float mz, float cell)
    {
        int octaves = Noise.OctavesForCell(
            VoxelConstants.TerrainOctaves,
            VoxelConstants.TerrainWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            cell);

        int warpOctaves = Noise.OctavesForCell(
            VoxelConstants.DomainWarpOctaves,
            VoxelConstants.DomainWarpWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            cell);

        // Domain warping: push the sample position around with a second noise
        // field before reading the height. Plain fBm produces symmetric blobs;
        // displacing its input stretches and folds them into ridges and valleys
        // that look eroded rather than lumpy.
        float wu = mx / VoxelConstants.DomainWarpWavelengthMeters;
        float wv = mz / VoxelConstants.DomainWarpWavelengthMeters;

        float dx = _warpX.Fbm2D(wu, wv, warpOctaves,
            VoxelConstants.TerrainLacunarity, VoxelConstants.TerrainGain) * VoxelConstants.DomainWarpMeters;
        float dz = _warpZ.Fbm2D(wu, wv, warpOctaves,
            VoxelConstants.TerrainLacunarity, VoxelConstants.TerrainGain) * VoxelConstants.DomainWarpMeters;

        float h = _height.Fbm2D(
            (mx + dx) / VoxelConstants.TerrainWavelengthMeters,
            (mz + dz) / VoxelConstants.TerrainWavelengthMeters,
            octaves,
            VoxelConstants.TerrainLacunarity,
            VoxelConstants.TerrainGain);

        float voxels = VoxelConstants.TerrainBaseVoxels + h * VoxelConstants.TerrainAmplitudeVoxels;

        // Leave a voxel of floor and a voxel of sky, so no column is ever bottomless
        // or pokes through the top of the world.
        return Math.Clamp(voxels, 1f, VoxelConstants.WorldHeightVoxels - 2f);
    }
}
