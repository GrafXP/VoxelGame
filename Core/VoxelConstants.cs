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

    /// <summary>Hard cap on mesh uploads per frame. The anti-stutter dial (PLAN.md section 4).</summary>
    public const int MeshUploadsPerFrame = 3;

    /// <summary>Leave at 1 until after phase 5, then raise to 4.</summary>
    public const int LodLevels = 1;

    /// <summary>Ring fraction where two levels both draw during a cross-fade.</summary>
    public const float LodFadeOverlap = 0.10f;

    /// <summary>Reserve two cores for the main thread and the OS.</summary>
    public static readonly int WorkerThreads = Math.Max(1, Environment.ProcessorCount - 2);

    // ---- Derived. Never write these numbers out by hand. ----

    public const int ChunkSizeSquared = ChunkSize * ChunkSize;

    /// <summary>Voxels in one chunk — also the byte length of a materialized chunk.</summary>
    public const int ChunkVoxelCount = ChunkSize * ChunkSize * ChunkSize;

    /// <summary>Edge length of one LOD0 chunk, in meters.</summary>
    public const float ChunkWorldSize = ChunkSize * VoxelSize;
}
