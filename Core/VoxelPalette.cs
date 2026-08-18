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

        // Sand was (0.84, 0.78, 0.56) through phase 4 — a max channel of 0.84
        // against 0.56 for every other material, which clipped beaches to
        // near-white once sun and ambient were added, and clips harder now that a
        // day cycle drives light energy through noon. Sand is 17.8% of the
        // surface (measured), so the material rule was right and only the color
        // was too hot; this is the same hue scaled to the palette's own ceiling.
        new Color(0.60f, 0.56f, 0.40f), // Sand

        new Color(0.92f, 0.93f, 0.95f), // Cloud — lit normally, so it warms at sunset for free
        new Color(0.16f, 0.43f, 0.62f), // Water — alpha lives on its separate material
        new Color(0.82f, 0.87f, 0.91f), // Snow
        new Color(0.34f, 0.22f, 0.12f), // Trunk
        new Color(0.24f, 0.48f, 0.19f), // Leaves
        new Color(0.48f, 0.48f, 0.18f), // DryGrass
        new Color(0.30f, 0.25f, 0.16f), // Mud
        new Color(0.43f, 0.42f, 0.39f), // Gravel
        new Color(0.63f, 0.30f, 0.18f), // RedSand
        new Color(0.20f, 0.43f, 0.18f), // Moss
        new Color(0.32f, 0.23f, 0.14f), // Podzol
    ];

    public static Color Of(VoxelType type) => Table[(int)type];

    public static Color Of(VoxelType type, byte tintIndex)
    {
        Color color = Of(type);
        if (type is VoxelType.Air or VoxelType.Cloud or VoxelType.Water or VoxelType.Trunk)
        {
            return color;
        }

        BiomeTint tint = BiomeTable.Tint(tintIndex);
        float strength = type switch
        {
            VoxelType.Grass or VoxelType.Leaves or VoxelType.Moss => 1f,
            VoxelType.DryGrass => 0.72f,
            VoxelType.Snow => 0.25f,
            VoxelType.Sand or VoxelType.RedSand => 0.45f,
            VoxelType.Mud or VoxelType.Podzol => 0.30f,
            _ => 0.20f,
        };
        float r = Mathf.Lerp(1f, tint.R, strength);
        float g = Mathf.Lerp(1f, tint.G, strength);
        float b = Mathf.Lerp(1f, tint.B, strength);
        return new Color(color.R * r, color.G * g, color.B * b, color.A);
    }
}
