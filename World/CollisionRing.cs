namespace VoxelGame;

/// <summary>
/// Which chunks carry a collision body (PLAN.md phase 5: "collision meshes built
/// only for chunks within ~3 of the player").
///
/// Separate from <see cref="ChunkManager"/> and free of Godot types so the radii
/// are unit-testable. That matters more than it looks: the phase 4 streaming
/// radii are three nested numbers whose ordering is the whole correctness
/// argument, and the same shape of bug — a keep radius that is not wider than the
/// build radius, so a body is freed and rebuilt every step across a boundary — is
/// invisible except as a frame-time spike.
///
/// The distance is 3D, unlike the streaming radii, which are horizontal. Columns
/// are 32 chunks tall and the player touches two of them; building collision for
/// the other fourteen would be most of the cost of the feature for none of the
/// benefit.
/// </summary>
public static class CollisionRing
{
    /// <summary>Squared 3D chunk distance from a chunk to the focus chunk.</summary>
    public static long DistanceSquared(ChunkKey key, int focusX, int focusY, int focusZ)
    {
        long dx = key.X - focusX;
        long dy = key.Y - focusY;
        long dz = key.Z - focusZ;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>Whether a chunk near enough to need a body.</summary>
    public static bool ShouldBuild(ChunkKey key, int focusX, int focusY, int focusZ) =>
        DistanceSquared(key, focusX, focusY, focusZ)
        <= (long)VoxelConstants.CollisionRadiusChunks * VoxelConstants.CollisionRadiusChunks;

    /// <summary>
    /// Whether an existing body is worth keeping. Strictly wider than
    /// <see cref="ShouldBuild"/> — that gap is the hysteresis.
    /// </summary>
    public static bool ShouldKeep(ChunkKey key, int focusX, int focusY, int focusZ) =>
        DistanceSquared(key, focusX, focusY, focusZ)
        <= (long)VoxelConstants.CollisionKeepRadiusChunks * VoxelConstants.CollisionKeepRadiusChunks;
}
