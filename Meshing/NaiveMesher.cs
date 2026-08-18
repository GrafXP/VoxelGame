using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Deliberately naive surface extraction: every solid voxel emits the faces whose
/// neighbor is air. Slow and quad-heavy on purpose (PLAN.md phase 1) — its job is
/// to prove the array layout, the winding order and the coordinate math before
/// the greedy mesher replaces it in phase 2.
///
/// Output is in <b>unit-cube coordinates</b>: one voxel spans 1.0, and the caller
/// applies <c>VoxelSize * 2^Lod</c> on the MeshInstance3D transform. Holding this
/// line is what lets one mesher serve every LOD level unchanged (PLAN.md 6.2).
/// </summary>
public static class NaiveMesher
{
    private readonly record struct Face(
        int Nx, int Ny, int Nz,
        Vector3 A, Vector3 B, Vector3 C, Vector3 D);

    /// <summary>
    /// The six cube faces. Corners are ordered so that
    /// <c>cross(B - A, C - A)</c> equals the face normal — i.e. counter-clockwise
    /// seen from outside the cube. Emission reverses them; see <see cref="Emit"/>.
    /// </summary>
    private static readonly Face[] Faces =
    [
        new(1, 0, 0,
            new Vector3(1, 0, 1), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(1, 1, 1)),
        new(-1, 0, 0,
            new Vector3(0, 0, 0), new Vector3(0, 0, 1), new Vector3(0, 1, 1), new Vector3(0, 1, 0)),
        new(0, 1, 0,
            new Vector3(0, 1, 1), new Vector3(1, 1, 1), new Vector3(1, 1, 0), new Vector3(0, 1, 0)),
        new(0, -1, 0,
            new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1)),
        new(0, 0, 1,
            new Vector3(0, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 1, 1), new Vector3(0, 1, 1)),
        new(0, 0, -1,
            new Vector3(1, 0, 0), new Vector3(0, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0)),
    ];

    /// <summary>
    /// Builds a mesh for one chunk, or null if it has no visible surface.
    /// Voxels outside the chunk are treated as air, so an isolated chunk comes
    /// out as a closed hull. Phase 2's padded snapshot is what replaces that
    /// assumption with the real neighbors.
    /// </summary>
    public static ArrayMesh? Build(Chunk chunk, out int quadCount)
    {
        quadCount = 0;

        // Uniform solid is fully enclosed and uniform air has nothing in it;
        // either way there is no surface to extract.
        if (chunk.IsUniform) return null;

        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var colors = new List<Color>();
        var indices = new List<int>();

        const int size = VoxelConstants.ChunkSize;

        for (int y = 0; y < size; y++)
        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        {
            VoxelType voxel = chunk.Get(x, y, z);
            if (!voxel.IsOpaque()) continue;

            Color color = VoxelPalette.Of(voxel);
            var origin = new Vector3(x, y, z);

            foreach (Face face in Faces)
            {
                int nx = x + face.Nx;
                int ny = y + face.Ny;
                int nz = z + face.Nz;

                bool neighborSolid = Coords.InChunk(nx, ny, nz) && chunk.Get(nx, ny, nz).IsOpaque();
                if (neighborSolid) continue;

                Emit(vertices, normals, colors, indices, origin, face, color);
                quadCount++;
            }
        }

        if (indices.Count == 0) return null;

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static void Emit(
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Color> colors,
        List<int> indices,
        Vector3 origin,
        Face face,
        Color color)
    {
        int b = vertices.Count;
        var normal = new Vector3(face.Nx, face.Ny, face.Nz);

        vertices.Add(origin + face.A);
        vertices.Add(origin + face.B);
        vertices.Add(origin + face.C);
        vertices.Add(origin + face.D);

        for (int i = 0; i < 4; i++)
        {
            normals.Add(normal);
            colors.Add(color);
        }

        // Godot treats clockwise-wound triangles as front-facing. Verified against
        // the engine's own BoxMesh in 4.7.1: for every one of its triangles the
        // right-hand-rule normal of (v0, v1, v2) is the exact opposite of the
        // stored surface normal. The Faces table is counter-clockwise from
        // outside, so the two triangles below are wound in reverse. Get this
        // backwards and the chunk renders inside-out — visible only as terrain
        // that disappears when you look at it from outside.
        indices.Add(b + 0); indices.Add(b + 2); indices.Add(b + 1);
        indices.Add(b + 0); indices.Add(b + 3); indices.Add(b + 2);
    }
}
