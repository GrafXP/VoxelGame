using System;
using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Triangulates the generator's continuous primary height field into one connected
/// terrain sheet. It intentionally does not follow caves or overhangs: that is
/// the defining heightfield tradeoff, and what makes this mode visually smooth
/// instead of a softened copy of the voxel occupancy grid.
/// </summary>
public static class HeightfieldMesher
{
    private const int Size = VoxelConstants.ChunkSize;
    private const int Samples = Size + 3; // -1..Size+1 for centered normal differences
    private const int FacetStep = 4; // one-meter triangles at LOD0

    public static MeshData? Build(ChunkKey key, TerrainGenerator generator, bool faceted = false)
    {
        int baseX = Coords.ChunkToWorldAxis(key.X);
        int baseZ = Coords.ChunkToWorldAxis(key.Z);
        int bottom = Coords.ChunkToWorldAxis(key.Y);
        float[,] heights = new float[Samples, Samples];
        var surfaceMaterials = new VoxelType[(Size + 1) * (Size + 1)];
        var surfaceTints = new byte[surfaceMaterials.Length];

        for (int z = -1; z <= Size + 1; z++)
        for (int x = -1; x <= Size + 1; x++)
        {
            TerrainSurfaceSample sample = generator.SurfaceAt(baseX + x, baseZ + z, key.Lod);
            // +0.5 centers the continuous sheet around the generated voxel's top
            // face instead of biasing it consistently above or below collision.
            heights[x + 1, z + 1] = sample.Height + 0.5f;
            if ((uint)x <= Size && (uint)z <= Size)
            {
                int index = z * (Size + 1) + x;
                surfaceMaterials[index] = sample.Material;
                surfaceTints[index] = sample.Tint;
            }
        }

        var sourceVertices = new Vector3[(Size + 1) * (Size + 1)];
        var sourceNormals = new Vector3[sourceVertices.Length];
        var sourceColors = new Color[sourceVertices.Length];
        for (int z = 0; z <= Size; z++)
        for (int x = 0; x <= Size; x++)
        {
            int index = z * (Size + 1) + x;
            float height = heights[x + 1, z + 1];
            sourceVertices[index] = new Vector3(x + 0.5f, height - bottom, z + 0.5f);
            sourceNormals[index] = new Vector3(
                heights[x, z + 1] - heights[x + 2, z + 1],
                2f,
                heights[x + 1, z] - heights[x + 1, z + 2]).Normalized();
            sourceColors[index] = VoxelPalette.Of(surfaceMaterials[index], surfaceTints[index]);
        }

        return faceted
            ? BuildFaceted(key, heights, sourceVertices, sourceColors)
            : BuildSmooth(key, heights, sourceVertices, sourceNormals, sourceColors);
    }

    private static MeshData? BuildSmooth(
        ChunkKey key,
        float[,] heights,
        Vector3[] vertices,
        Vector3[] normals,
        Color[] colors)
    {
        var indices = new List<int>();
        int triangleCount = 0;
        for (int z = 0; z < Size; z++)
        for (int x = 0; x < Size; x++)
        {
            int a = z * (Size + 1) + x;
            int b = a + 1;
            int d = a + Size + 1;
            int c = d + 1;
            if (OwnsTriangle(key.Y, heights[x + 1, z + 1], heights[x + 2, z + 1], heights[x + 2, z + 2]))
            {
                indices.Add(a); indices.Add(b); indices.Add(c);
                triangleCount++;
            }
            if (OwnsTriangle(key.Y, heights[x + 1, z + 1], heights[x + 2, z + 2], heights[x + 1, z + 2]))
            {
                indices.Add(a); indices.Add(c); indices.Add(d);
                triangleCount++;
            }
        }

        return triangleCount == 0
            ? null
            : new MeshData(vertices, normals, colors, indices.ToArray(), (triangleCount + 1) / 2);
    }

    private static MeshData? BuildFaceted(
        ChunkKey key,
        float[,] heights,
        Vector3[] sourceVertices,
        Color[] sourceColors)
    {
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var colors = new List<Color>();
        var indices = new List<int>();
        int triangleCount = 0;

        for (int z = 0; z < Size; z += FacetStep)
        for (int x = 0; x < Size; x += FacetStep)
        {
            int a = z * (Size + 1) + x;
            int b = a + FacetStep;
            int d = a + FacetStep * (Size + 1);
            int c = d + FacetStep;
            if (OwnsTriangle(
                    key.Y,
                    heights[x + 1, z + 1],
                    heights[x + FacetStep + 1, z + 1],
                    heights[x + FacetStep + 1, z + FacetStep + 1]))
            {
                Emit(a, b, c);
                triangleCount++;
            }
            if (OwnsTriangle(
                    key.Y,
                    heights[x + 1, z + 1],
                    heights[x + FacetStep + 1, z + FacetStep + 1],
                    heights[x + 1, z + FacetStep + 1]))
            {
                Emit(a, c, d);
                triangleCount++;
            }
        }

        return triangleCount == 0
            ? null
            : new MeshData(
                vertices.ToArray(), normals.ToArray(), colors.ToArray(),
                indices.ToArray(), (triangleCount + 1) / 2);

        void Emit(int ia, int ib, int ic)
        {
            Vector3 a = sourceVertices[ia];
            Vector3 b = sourceVertices[ib];
            Vector3 c = sourceVertices[ic];
            Vector3 normal = -(b - a).Cross(c - a).Normalized();
            int first = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c);
            normals.Add(normal); normals.Add(normal); normals.Add(normal);
            colors.Add(sourceColors[ia]); colors.Add(sourceColors[ib]); colors.Add(sourceColors[ic]);
            indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
        }
    }

    private static bool OwnsTriangle(int chunkY, float a, float b, float c) =>
        // Heights carry a +0.5 visual centering offset. Ownership stays with the
        // chunk containing the actual generated surface voxel, which is the one
        // the streaming pipeline is guaranteed to classify and queue as mixed.
        Coords.WorldToChunkAxis((int)MathF.Floor((a + b + c) / 3f - 0.5f)) == chunkY;
}
