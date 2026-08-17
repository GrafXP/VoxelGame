namespace VoxelGame;

/// <summary>
/// Identifies a chunk slot. <paramref name="Lod"/> is present from day one and
/// reads 0 everywhere until PLAN.md section 6 lands — retrofitting a level into
/// every dictionary, job, queue and lookup later is the miserable afternoon this
/// field exists to avoid.
/// </summary>
/// <param name="Lod">Detail level. Voxel size at this level is <c>VoxelSize * 2^Lod</c>.</param>
public readonly record struct ChunkKey(int X, int Y, int Z, byte Lod)
{
    /// <summary>A level-0 key. Every call site before section 6 uses this.</summary>
    public ChunkKey(int x, int y, int z) : this(x, y, z, 0) { }

    public ChunkKey Offset(int dx, int dy, int dz) => new(X + dx, Y + dy, Z + dz, Lod);

    /// <summary>Edge length of one voxel in this chunk, in meters.</summary>
    public float VoxelScale => VoxelConstants.VoxelSize * (1 << Lod);

    /// <summary>Edge length of the whole chunk, in meters — 8 m at LOD0, doubling per level.</summary>
    public float WorldSize => VoxelConstants.ChunkSize * VoxelScale;

    /// <summary>
    /// World-space position of the chunk's minimum corner, in meters. Returned as
    /// loose floats rather than a Godot Vector3 to keep Core engine-free; the
    /// caller on the main thread builds the vector.
    /// </summary>
    public (float X, float Y, float Z) OriginMeters =>
        (X * WorldSize, Y * WorldSize, Z * WorldSize);

    public override string ToString() => $"({X},{Y},{Z})L{Lod}";
}
