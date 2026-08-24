using System;

namespace VoxelGame;

/// <summary>
/// Runtime-selectable opaque terrain geometry. Switching style queues a fresh
/// mesh for every loaded chunk while the old geometry remains visible.
/// </summary>
public enum TerrainMeshStyle : byte
{
    Cubes,
    Heightfield,
    Faceted,
    Organic,
}

public static class TerrainMeshStyles
{
    public static readonly TerrainMeshStyle[] All = Enum.GetValues<TerrainMeshStyle>();

    public static string DisplayName(this TerrainMeshStyle style) => style switch
    {
        TerrainMeshStyle.Cubes => "Cubes (greedy voxels)",
        TerrainMeshStyle.Heightfield => "Heightfield (continuous)",
        TerrainMeshStyle.Faceted => "Faceted (1 m triangles)",
        TerrainMeshStyle.Organic => "Organic (surface nets)",
        _ => style.ToString(),
    };

    public static TerrainMeshStyle Next(this TerrainMeshStyle style) =>
        (TerrainMeshStyle)(((int)style + 1) % All.Length);

    public static bool TryParse(string text, out TerrainMeshStyle style)
    {
        string normalized = text.Trim();
        if (normalized.Equals("cube", StringComparison.OrdinalIgnoreCase)) normalized = "cubes";
        if (normalized.Equals("flat", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("smooth", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("surface", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "heightfield";
        }
        if (normalized.Equals("surfacenets", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("surface-nets", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "organic";
        }

        return Enum.TryParse(normalized, true, out style)
            && Enum.IsDefined(style);
    }
}
