using System;

namespace VoxelGame;

/// <summary>
/// Every tunable number in the project (PLAN.md section 3). Nothing here may be
/// hardcoded anywhere else — <see cref="VoxelSize"/> and
/// <see cref="ViewDistanceChunks"/> get swept against frame time, and that
/// experiment has to stay a one-line change.
/// </summary>
public static class VoxelConstants
{
    /// <summary>Edge length of one LOD0 voxel, in meters.</summary>
    public const float VoxelSize = 0.25f;

    /// <summary>
    /// Voxels per chunk axis — a 32 m³ of voxels, an 8 m cube, 32 KB raw.
    /// Deliberately not assumed to be a power of two anywhere: the risk register
    /// (PLAN.md section 8) lists raising this to 48 as a live response to draw
    /// call pressure, which would silently break any shift-based coordinate math.
    /// </summary>
    public const int ChunkSize = 32;

    /// <summary>Vertical world extent in chunks — 512 voxels, 128 m.</summary>
    public const int WorldHeightChunks = 16;

    /// <summary>LOD0 load radius in chunks — 64 m.</summary>
    public const int ViewDistanceChunks = 8;

    /// <summary>
    /// Hard cap on mesh uploads per frame. The anti-stutter dial (PLAN.md section 4).
    ///
    /// Measured at phase 4: a straight-line flight uses only ~17% of this, because
    /// the pipeline is generation-bound rather than upload-bound at radius 8 with a
    /// ten-thread pool. Removing the cap entirely costs ~11 ms on the worst warmup
    /// frame and almost nothing in steady flight — so it is cheap insurance today
    /// and will matter more when LOD (section 6) multiplies the chunk count.
    /// </summary>
    public const int MeshUploadsPerFrame = 3;

    /// <summary>Leave at 1 until after phase 5, then raise to 4.</summary>
    public const int LodLevels = 1;

    /// <summary>Ring fraction where two levels both draw during a cross-fade.</summary>
    public const float LodFadeOverlap = 0.10f;

    /// <summary>Reserve two cores for the main thread and the OS.</summary>
    public static readonly int WorkerThreads = Math.Max(1, Environment.ProcessorCount - 2);

    // ---- Terrain generation (PLAN.md phase 3) ----
    //
    // Heights are in LOD0 voxels; noise wavelengths are in meters. Keeping the
    // two in different units is deliberate: the shape of the world is a physical
    // thing and must not move when VoxelSize is swept, but the heightmap is
    // stored as voxel indices and rounding it anywhere but at the end loses the
    // sub-voxel detail that makes a 0.25 m grid worth having.

    /// <summary>Default world seed. Terrain is a pure function of this and world position.</summary>
    public const int WorldSeed = 20260817;

    /// <summary>Water line, in LOD0 voxels — 24 m. No water surface is drawn yet
    /// (PLAN.md section 9); for now it only decides where sand goes.</summary>
    public const int SeaLevelVoxels = 96;

    /// <summary>Mean surface height, in LOD0 voxels — 28 m.</summary>
    public const int TerrainBaseVoxels = 112;

    /// <summary>Surface swing either side of the mean, in LOD0 voxels — ±24 m.</summary>
    public const float TerrainAmplitudeVoxels = 96f;

    /// <summary>
    /// Wavelength of the coarsest terrain octave, in meters. Roughly twice the
    /// LOD0 view distance, so a hill reads as a hill rather than as noise.
    /// </summary>
    public const float TerrainWavelengthMeters = 128f;

    /// <summary>
    /// Octaves at LOD0 — the finest is <c>128 / 2^6 = 2 m</c>. Going finer than
    /// that is counterproductive: the octave's amplitude falls below a voxel, so
    /// it adds no visible shape while fragmenting the flat regions greedy meshing
    /// depends on. Coarser levels drop the octaves that fall below their Nyquist
    /// limit (PLAN.md 6.6).
    /// </summary>
    public const int TerrainOctaves = 7;

    public const float TerrainLacunarity = 2.0f;

    /// <summary>
    /// Above the usual 0.5, which matters more here than at 1 m voxels. At 0.5 the
    /// fine octaves are too weak to tilt the surface much, mean slope lands near
    /// 0.13 voxels per voxel, and the terrain comes out as flat terraces ~2 m wide
    /// — the quarter-meter grid made visible. 0.58 puts the mean near 0.27, i.e.
    /// steps about 1 m apart, and leaves the finest octave 1.6 voxels of amplitude
    /// so it still shapes something. Measured, not guessed.
    /// </summary>
    public const float TerrainGain = 0.58f;

    /// <summary>How far the domain warp displaces a sample, in meters. This is what
    /// stops fBm ridges from reading as rolling blobs (PLAN.md phase 3).</summary>
    public const float DomainWarpMeters = 28f;

    /// <summary>Wavelength of the warp field, in meters.</summary>
    public const float DomainWarpWavelengthMeters = 96f;

    /// <summary>The warp only needs a broad shove; fine octaves in it just add noise to noise.</summary>
    public const int DomainWarpOctaves = 3;

    /// <summary>
    /// Voxels of soil above stone — the topmost is grass (or sand), the rest dirt.
    /// Also the safety margin in <see cref="HeightCache.Classify"/>: a chunk is
    /// only uniform stone once it is this far below every surface in its column.
    /// </summary>
    public const int SoilDepthVoxels = 4;

    /// <summary>Surfaces no higher than this above the water line are sand, not grass.</summary>
    public const int BeachHeightVoxels = 4;

    // ---- Derived. Never write these numbers out by hand. ----

    public const int ChunkSizeSquared = ChunkSize * ChunkSize;

    /// <summary>Voxels in one chunk — also the byte length of a materialized chunk.</summary>
    public const int ChunkVoxelCount = ChunkSize * ChunkSize * ChunkSize;

    /// <summary>Edge length of one LOD0 chunk, in meters.</summary>
    public const float ChunkWorldSize = ChunkSize * VoxelSize;

    /// <summary>Vertical world extent in LOD0 voxels — 512, i.e. 128 m.</summary>
    public const int WorldHeightVoxels = WorldHeightChunks * ChunkSize;
}
