namespace VoxelGame;

/// <summary>
/// One byte per voxel. Air must stay 0 so a zeroed array reads as empty space.
/// </summary>
public enum VoxelType : byte
{
    Air = 0,
    Stone = 1,
    Dirt = 2,
    Grass = 3,
    Sand = 4,

    /// <summary>
    /// Never appears in a world chunk. The cloud deck lives outside the voxel
    /// grid (PLAN.md phase 5.1) but is built from a <see cref="Chunk"/> and run
    /// through the ordinary mesher, so it needs a material to shade — this is
    /// that material, and it is the whole cost of reusing the mesher rather than
    /// writing a second one.
    /// </summary>
    Cloud = 5,
}

public static class VoxelTypeExtensions
{
    /// <summary>Solid voxels occlude their neighbors and emit faces. Only Air does not.</summary>
    public static bool IsSolid(this VoxelType type) => type != VoxelType.Air;
}
