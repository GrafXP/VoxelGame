using Godot;

namespace VoxelGame;

/// <summary>
/// Material colors, folded into vertex colors by the mesher (PLAN.md section 2:
/// no atlas, no UVs, one material).
///
/// Split out of <see cref="VoxelType"/> so the rest of Core stays free of Godot
/// types and can be unit-tested without the engine. <see cref="Color"/> is a
/// plain managed struct, so building these on a worker thread is safe.
/// </summary>
public static class VoxelPalette
{
    private static readonly Color[] Table =
    [
        new Color(0.00f, 0.00f, 0.00f), // Air — never drawn
        new Color(0.52f, 0.52f, 0.55f), // Stone
        new Color(0.45f, 0.31f, 0.19f), // Dirt
        new Color(0.33f, 0.56f, 0.24f), // Grass
        new Color(0.84f, 0.78f, 0.56f), // Sand
    ];

    public static Color Of(VoxelType type) => Table[(int)type];
}
