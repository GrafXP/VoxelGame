using System;
using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Extracts one continuous isosurface from the voxel occupancy field. Unlike the
/// greedy mesher, which preserves every cube face, surface nets puts one vertex
/// in each mixed cell and connects those vertices across solid/air transitions.
/// The result follows the same generated terrain, caves, overhangs and trees but
/// no longer has quarter-meter stair steps.
/// </summary>
public static class SurfaceNetsMesher
{
    private const int Size = VoxelConstants.ChunkSize;
    private const int CellSize = Size + 1;

    private static readonly int[,] Corners =
    {
        { 0, 0, 0 }, { 1, 0, 0 }, { 0, 1, 0 }, { 1, 1, 0 },
        { 0, 0, 1 }, { 1, 0, 1 }, { 0, 1, 1 }, { 1, 1, 1 },
    };

    private static readonly int[,] Edges =
    {
        { 0, 1 }, { 2, 3 }, { 4, 5 }, { 6, 7 },
        { 0, 2 }, { 1, 3 }, { 4, 6 }, { 5, 7 },
        { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 },
    };

    /// <summary>
    /// Builds smooth shared-vertex geometry or a faceted variant with vertices
    /// split per triangle. Both variants use exactly the same surface positions.
    /// </summary>
    public static MeshData? Build(PaddedSnapshot snapshot, bool faceted = false)
    {
        var positions = new List<Vector3>();
        var smoothNormals = new List<Vector3>();
        var colors = new List<Color>();
        int[] cellVertices = new int[CellSize * CellSize * CellSize];
        Array.Fill(cellVertices, -1);

        // Cells from -1..31 overlap by one cell at the low side of each chunk.
        // That overlap supplies identical seam vertices; faces themselves have a
        // single owner below, so there are no duplicate triangles.
        for (int z = -1; z < Size; z++)
        for (int y = -1; y < Size; y++)
        for (int x = -1; x < Size; x++)
        {
            int solidMask = 0;
            VoxelType surfaceType = VoxelType.Stone;
            int surfaceCornerY = int.MinValue;

            for (int corner = 0; corner < 8; corner++)
            {
                int sx = x + Corners[corner, 0];
                int sy = y + Corners[corner, 1];
                int sz = z + Corners[corner, 2];
                VoxelType type = snapshot.Get(sx, sy, sz);
                if (!type.IsOpaque()) continue;

                solidMask |= 1 << corner;
                if (sy > surfaceCornerY)
                {
                    surfaceCornerY = sy;
                    surfaceType = type;
                }
            }

            if (solidMask is 0 or 0xFF) continue;

            Vector3 position = Vector3.Zero;
            int crossings = 0;
            for (int edge = 0; edge < 12; edge++)
            {
                int a = Edges[edge, 0];
                int b = Edges[edge, 1];
                bool solidA = (solidMask & (1 << a)) != 0;
                bool solidB = (solidMask & (1 << b)) != 0;
                if (solidA == solidB) continue;

                // Binary samples put the isosurface halfway between voxel
                // centers. The +0.5 moves the lattice sample onto that center.
                position += new Vector3(
                    x + 0.5f + (Corners[a, 0] + Corners[b, 0]) * 0.5f,
                    y + 0.5f + (Corners[a, 1] + Corners[b, 1]) * 0.5f,
                    z + 0.5f + (Corners[a, 2] + Corners[b, 2]) * 0.5f);
                crossings++;
            }

            position /= crossings;
            int index = positions.Count;
            positions.Add(position);
            smoothNormals.Add(CellNormal(solidMask));
            colors.Add(VoxelPalette.Of(surfaceType, snapshot.Tint(x, z)));
            cellVertices[CellIndex(x, y, z)] = index;
        }

        var quads = new List<SurfaceQuad>();
        for (int z = 0; z < Size; z++)
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        for (int axis = 0; axis < 3; axis++)
        {
            int nx = x + (axis == 0 ? 1 : 0);
            int ny = y + (axis == 1 ? 1 : 0);
            int nz = z + (axis == 2 ? 1 : 0);
            bool nearSolid = snapshot.Get(x, y, z).IsOpaque();
            if (nearSolid == snapshot.Get(nx, ny, nz).IsOpaque()) continue;

            int u = (axis + 1) % 3;
            int v = (axis + 2) % 3;
            int[] cell = [x, y, z];
            cell[u]--;
            cell[v]--;
            int a = cellVertices[CellIndex(cell[0], cell[1], cell[2])];
            cell[u]++;
            int b = cellVertices[CellIndex(cell[0], cell[1], cell[2])];
            cell[v]++;
            int c = cellVertices[CellIndex(cell[0], cell[1], cell[2])];
            cell[u]--;
            int d = cellVertices[CellIndex(cell[0], cell[1], cell[2])];

            // A sign-changing edge makes all four surrounding cells mixed. Keep
            // the guard because malformed external snapshots should produce a
            // small hole rather than an invalid negative mesh index.
            if (a < 0 || b < 0 || c < 0 || d < 0) continue;

            var outward = Vector3.Zero;
            outward[axis] = nearSolid ? 1f : -1f;
            quads.Add(new SurfaceQuad(a, b, c, d, outward));
        }

        if (quads.Count == 0) return null;
        return faceted
            ? BuildFaceted(positions, colors, quads)
            : BuildSmooth(positions, smoothNormals, colors, quads);
    }

    private static MeshData BuildSmooth(
        List<Vector3> positions,
        List<Vector3> normals,
        List<Color> colors,
        List<SurfaceQuad> quads)
    {
        var indices = new List<int>(quads.Count * 6);
        foreach (SurfaceQuad quad in quads)
        {
            AddQuadIndices(indices, positions, quad);
        }

        return new MeshData(
            positions.ToArray(), normals.ToArray(), colors.ToArray(),
            indices.ToArray(), quads.Count);
    }

    private static MeshData BuildFaceted(
        List<Vector3> positions,
        List<Color> sourceColors,
        List<SurfaceQuad> quads)
    {
        var vertices = new List<Vector3>(quads.Count * 6);
        var normals = new List<Vector3>(quads.Count * 6);
        var colors = new List<Color>(quads.Count * 6);
        var indices = new List<int>(quads.Count * 6);
        Span<int> ordered = stackalloc int[6];

        foreach (SurfaceQuad quad in quads)
        {
            QuadIndices(positions, quad, ordered);
            EmitTriangle(ordered[0], ordered[1], ordered[2]);
            EmitTriangle(ordered[3], ordered[4], ordered[5]);
        }

        return new MeshData(
            vertices.ToArray(), normals.ToArray(), colors.ToArray(),
            indices.ToArray(), quads.Count);

        void EmitTriangle(int ia, int ib, int ic)
        {
            Vector3 a = positions[ia];
            Vector3 b = positions[ib];
            Vector3 c = positions[ic];
            // Godot's front winding is clockwise, so the stored outward normal
            // is opposite the right-hand normal of the emitted triangle.
            Vector3 normal = -(b - a).Cross(c - a).Normalized();
            int first = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);
            colors.Add(sourceColors[ia]);
            colors.Add(sourceColors[ib]);
            colors.Add(sourceColors[ic]);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
        }
    }

    private static void AddQuadIndices(
        List<int> indices,
        List<Vector3> positions,
        SurfaceQuad quad)
    {
        Span<int> ordered = stackalloc int[6];
        QuadIndices(positions, quad, ordered);
        for (int i = 0; i < ordered.Length; i++) indices.Add(ordered[i]);
    }

    private static void QuadIndices(
        List<Vector3> positions,
        SurfaceQuad quad,
        Span<int> output)
    {
        Vector3 cross = (positions[quad.B] - positions[quad.A])
            .Cross(positions[quad.C] - positions[quad.A]);
        bool ringPointsOutward = cross.Dot(quad.Outward) > 0f;

        // Reverse a right-hand outward ring because Godot renders clockwise as
        // the front face. If the cyclic axis order produced the other direction,
        // its existing order is already the one Godot needs.
        if (ringPointsOutward)
        {
            output[0] = quad.A; output[1] = quad.C; output[2] = quad.B;
            output[3] = quad.A; output[4] = quad.D; output[5] = quad.C;
        }
        else
        {
            output[0] = quad.A; output[1] = quad.B; output[2] = quad.C;
            output[3] = quad.A; output[4] = quad.C; output[5] = quad.D;
        }
    }

    /// <summary>
    /// Gradient of the cell's binary density field, pointing from solid toward
    /// empty. Neighbor chunks compute the same normal for their shared cells.
    /// </summary>
    private static Vector3 CellNormal(int solidMask)
    {
        float nx = 0f;
        float ny = 0f;
        float nz = 0f;
        for (int corner = 0; corner < 8; corner++)
        {
            float density = (solidMask & (1 << corner)) != 0 ? 1f : -1f;
            nx += density * (Corners[corner, 0] == 0 ? 1f : -1f);
            ny += density * (Corners[corner, 1] == 0 ? 1f : -1f);
            nz += density * (Corners[corner, 2] == 0 ? 1f : -1f);
        }

        var normal = new Vector3(nx, ny, nz);
        return normal.LengthSquared() > 0.0001f ? normal.Normalized() : Vector3.Up;
    }

    private static int CellIndex(int x, int y, int z) =>
        ((y + 1) * CellSize + z + 1) * CellSize + x + 1;

    private readonly record struct SurfaceQuad(int A, int B, int C, int D, Vector3 Outward);
}
