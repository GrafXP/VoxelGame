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

    /// <summary>Non-colliding translucent fluid generated above submerged terrain.</summary>
    Water = 6,

    Snow = 7,
    Trunk = 8,
    Leaves = 9,
    DryGrass = 10,
    Mud = 11,
    Gravel = 12,
    RedSand = 13,
    Moss = 14,
    Podzol = 15,
}

[System.Flags]
public enum VoxelProperties : byte
{
    None = 0,
    Opaque = 1 << 0,
    Collidable = 1 << 1,
    Fluid = 1 << 2,
}

public static class VoxelTypeExtensions
{
    private static readonly VoxelProperties[] Properties =
    [
        VoxelProperties.None,                                      // Air
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Stone
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Dirt
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Grass
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Sand
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Cloud
        VoxelProperties.Fluid,                                     // Water
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Snow
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Trunk
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Leaves
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // DryGrass
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Mud
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Gravel
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // RedSand
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Moss
        VoxelProperties.Opaque | VoxelProperties.Collidable,       // Podzol
    ];

    public static bool IsOpaque(this VoxelType type) =>
        (Properties[(int)type] & VoxelProperties.Opaque) != 0;

    public static bool IsCollidable(this VoxelType type) =>
        (Properties[(int)type] & VoxelProperties.Collidable) != 0;

    public static bool IsFluid(this VoxelType type) =>
        (Properties[(int)type] & VoxelProperties.Fluid) != 0;
}
