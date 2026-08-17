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
}

public static class VoxelTypeExtensions
{
    /// <summary>Solid voxels occlude their neighbors and emit faces. Only Air does not.</summary>
    public static bool IsSolid(this VoxelType type) => type != VoxelType.Air;
}
