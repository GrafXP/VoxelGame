using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Builds the non-colliding small-plant pass. Plants are deliberately not
/// voxels: two alpha-cutout quads give grass, flowers, reeds and mushrooms eight
/// vertices apiece instead of fragmenting the opaque greedy mesh.
/// </summary>
public static class FoliageMesher
{
    public static MeshData? Build(
        ChunkKey key,
        PlantLayout layout,
        SmallPlantPlacement[]? cavePlants = null)
    {
        if (key.Lod != 0
            || layout.SmallPlants.Length == 0 && (cavePlants is null || cavePlants.Length == 0))
        {
            return null;
        }

        int baseX = Coords.ChunkToWorldAxis(key.X);
        int baseY = Coords.ChunkToWorldAxis(key.Y);
        int baseZ = Coords.ChunkToWorldAxis(key.Z);
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var colors = new List<Color>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();
        int quads = 0;

        foreach (SmallPlantPlacement plant in layout.SmallPlants) Emit(plant);
        if (cavePlants is not null)
        {
            foreach (SmallPlantPlacement plant in cavePlants) Emit(plant);
        }

        return quads == 0
            ? null
            : new MeshData(vertices.ToArray(), normals.ToArray(), colors.ToArray(),
                indices.ToArray(), quads, uvs.ToArray());

        void Emit(SmallPlantPlacement plant)
        {
            int rootY = plant.GroundY + 1;
            if (rootY < baseY || rootY >= baseY + VoxelConstants.ChunkSize) return;

            float x = plant.X - baseX + 0.5f;
            float y = rootY - baseY;
            float z = plant.Z - baseZ + 0.5f;
            float halfWidth = plant.Kind == SmallPlantKind.Reed ? 0.46f : 0.62f;
            float height = plant.Kind switch
            {
                SmallPlantKind.Reed => 5.5f,
                SmallPlantKind.Flower => 3.5f,
                SmallPlantKind.Mushroom => 1.8f,
                SmallPlantKind.DryGrass => 3.0f,
                SmallPlantKind.Fern => 3.2f,
                SmallPlantKind.Succulent => 2.2f,
                _ => 2.6f,
            };
            Color color = PlantColor(plant);

            AddQuad(
                new Vector3(x - halfWidth, y, z),
                new Vector3(x + halfWidth, y, z),
                new Vector3(x + halfWidth, y + height, z),
                new Vector3(x - halfWidth, y + height, z),
                Vector3.Back, color, vertices, normals, colors, uvs, indices);
            AddQuad(
                new Vector3(x, y, z - halfWidth),
                new Vector3(x, y, z + halfWidth),
                new Vector3(x, y + height, z + halfWidth),
                new Vector3(x, y + height, z - halfWidth),
                Vector3.Right, color, vertices, normals, colors, uvs, indices);
            quads += 2;
        }
    }

    private static Color PlantColor(SmallPlantPlacement plant)
    {
        Color green = VoxelPalette.Of(VoxelType.Leaves, plant.TintIndex);
        return plant.Kind switch
        {
            SmallPlantKind.Flower => new Color(0.86f, 0.32f, 0.48f),
            SmallPlantKind.Reed => green.Lightened(0.10f),
            SmallPlantKind.Mushroom => new Color(0.76f, 0.31f, 0.22f),
            SmallPlantKind.DryGrass => new Color(0.66f, 0.56f, 0.20f),
            SmallPlantKind.Fern => green.Darkened(0.10f),
            SmallPlantKind.Succulent => new Color(0.30f, 0.56f, 0.36f),
            _ => green.Lightened(0.04f),
        };
    }

    private static void AddQuad(
        Vector3 a,
        Vector3 b,
        Vector3 c,
        Vector3 d,
        Vector3 normal,
        Color color,
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Color> colors,
        List<Vector2> uvs,
        List<int> indices)
    {
        int first = vertices.Count;
        vertices.Add(a);
        vertices.Add(b);
        vertices.Add(c);
        vertices.Add(d);
        for (int i = 0; i < 4; i++)
        {
            normals.Add(normal);
            colors.Add(color);
        }
        uvs.Add(new Vector2(0f, 1f));
        uvs.Add(new Vector2(1f, 1f));
        uvs.Add(new Vector2(1f, 0f));
        uvs.Add(new Vector2(0f, 0f));
        indices.Add(first);
        indices.Add(first + 1);
        indices.Add(first + 2);
        indices.Add(first);
        indices.Add(first + 2);
        indices.Add(first + 3);
    }
}
