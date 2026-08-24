using System;
using Godot;

namespace VoxelGame;

/// <summary>
/// The output of a mesh job: plain arrays, no Godot resources. Workers build
/// this; the main thread turns it into an <see cref="ArrayMesh"/> under the
/// per-frame upload cap (PLAN.md section 4).
///
/// <see cref="Vector3"/> and <see cref="Color"/> are pure managed structs with no
/// engine calls behind them, so filling these arrays off-thread is safe. Creating
/// the ArrayMesh is not — see <see cref="ToArrayMesh"/>.
/// </summary>
public sealed class MeshData(
    Vector3[] vertices,
    Vector3[] normals,
    Color[] colors,
    int[] indices,
    int quadCount,
    Vector2[]? uvs = null)
{
    public Vector3[] Vertices { get; } = vertices;
    public Vector3[] Normals { get; } = normals;
    public Color[] Colors { get; } = colors;
    public int[] Indices { get; } = indices;
    public Vector2[]? UVs { get; } = uvs;

    /// <summary>Quads before triangulation — the number worth comparing between meshers.</summary>
    public int QuadCount { get; } = quadCount;

    public int TriangleCount => Indices.Length / 3;

    public static MeshData? Combine(MeshData? first, MeshData? second)
    {
        if (first is null) return second;
        if (second is null) return first;

        int firstVertices = first.Vertices.Length;
        var vertices = new Vector3[firstVertices + second.Vertices.Length];
        var normals = new Vector3[vertices.Length];
        var colors = new Color[vertices.Length];
        var indices = new int[first.Indices.Length + second.Indices.Length];
        Array.Copy(first.Vertices, vertices, firstVertices);
        Array.Copy(second.Vertices, 0, vertices, firstVertices, second.Vertices.Length);
        Array.Copy(first.Normals, normals, firstVertices);
        Array.Copy(second.Normals, 0, normals, firstVertices, second.Normals.Length);
        Array.Copy(first.Colors, colors, firstVertices);
        Array.Copy(second.Colors, 0, colors, firstVertices, second.Colors.Length);
        Array.Copy(first.Indices, indices, first.Indices.Length);
        for (int i = 0; i < second.Indices.Length; i++)
        {
            indices[first.Indices.Length + i] = second.Indices[i] + firstVertices;
        }

        Vector2[]? uvs = null;
        if (first.UVs is not null || second.UVs is not null)
        {
            uvs = new Vector2[vertices.Length];
            if (first.UVs is not null) Array.Copy(first.UVs, uvs, first.UVs.Length);
            if (second.UVs is not null)
            {
                Array.Copy(second.UVs, 0, uvs, firstVertices, second.UVs.Length);
            }
        }

        return new MeshData(
            vertices, normals, colors, indices,
            first.QuadCount + second.QuadCount, uvs);
    }

    /// <summary><b>Main thread only.</b> Uploads the geometry to the renderer.</summary>
    public ArrayMesh ToArrayMesh()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = Vertices;
        arrays[(int)Mesh.ArrayType.Normal] = Normals;
        arrays[(int)Mesh.ArrayType.Color] = Colors;
        if (UVs is not null) arrays[(int)Mesh.ArrayType.TexUV] = UVs;
        arrays[(int)Mesh.ArrayType.Index] = Indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }
}
