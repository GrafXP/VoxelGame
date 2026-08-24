namespace VoxelGame;

/// <summary>The material class extracted by one greedy-mesher sweep.</summary>
public enum MeshPass : byte
{
    Opaque,
    Fluid,
    Trees,
}

/// <summary>
/// Engine-free membership and boundary rules shared by the mesher and its tests.
/// Ambient occlusion is deliberately not represented here: both passes always
/// sample <see cref="VoxelTypeExtensions.IsOpaque(VoxelType)"/> directly.
/// </summary>
public static class MeshPassRules
{
    public static bool Contains(VoxelType type, MeshPass pass) => pass switch
    {
        MeshPass.Opaque => type.IsOpaque(),
        MeshPass.Fluid => type.IsFluid(),
        MeshPass.Trees => type is VoxelType.Trunk or VoxelType.Leaves,
        _ => false,
    };

    /// <summary>
    /// Whether a pass-owned voxel emits its face toward a neighboring voxel.
    /// Water-to-terrain boundaries are supplied by the opaque terrain pass, so
    /// the fluid pass suppresses its buried copy.
    /// </summary>
    public static bool EmitsBoundary(VoxelType owner, VoxelType outward, MeshPass pass) =>
        Contains(owner, pass)
        && !Contains(outward, pass)
        && (pass != MeshPass.Fluid || !outward.IsOpaque());
}
