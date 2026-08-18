using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Greedy surface extraction: three axis sweeps, a per-slice mask, runs merged
/// into maximal quads. Collapsing flat regions into few quads is the single
/// biggest win at 0.25 m voxels (PLAN.md section 2).
///
/// Per-vertex ambient occlusion is folded into the vertex color alongside the
/// material color, and — critically — the four AO values are part of the merge
/// key. Merging two quads that share a material but differ in AO smears shading
/// across whole walls, which is the failure mode PLAN.md phase 2 warns about.
///
/// LOD-agnostic: reads a 32³ neighborhood and emits <b>unit-cube coordinates</b>.
/// World scale is applied on the MeshInstance3D transform, never here, so this
/// one mesher serves every level (PLAN.md 6.2).
/// </summary>
public static class GreedyMesher
{
    private const int Size = VoxelConstants.ChunkSize;

    /// <summary>
    /// Brightness per AO level, 0 (fully occluded corner) to 3 (open). The curve
    /// is what turns hard cube edges into readable creases.
    /// </summary>
    private static readonly float[] AoShade = [0.30f, 0.52f, 0.75f, 1.00f];

    /// <summary>
    /// Extracts one material-class surface, or returns null if there is none. The
    /// opaque and fluid passes share the sweep and merge code; only membership
    /// and the fluid-to-terrain face suppression differ. Reads nothing but
    /// <paramref name="snapshot"/>, so this is safe on a worker thread.
    /// </summary>
    public static MeshData? Build(PaddedSnapshot snapshot, MeshPass pass = MeshPass.Opaque)
    {
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var colors = new List<Color>();
        var indices = new List<int>();
        int quadCount = 0;

        // Face keys for one slice. Zero means "no face here".
        int[] mask = new int[Size * Size];

        // Indexed by axis so the same code sweeps X, Y and Z.
        int[] position = new int[3];
        int[] step = new int[3];

        for (int d = 0; d < 3; d++)
        {
            int u = (d + 1) % 3;
            int v = (d + 2) % 3;

            step[0] = step[1] = step[2] = 0;
            step[d] = 1;

            // Planes 0..Size inclusive: Size+1 of them, the first and last being
            // the chunk's own boundary.
            for (position[d] = -1; position[d] < Size;)
            {
                int n = 0;
                for (position[v] = 0; position[v] < Size; position[v]++)
                for (position[u] = 0; position[u] < Size; position[u]++)
                {
                    mask[n++] = FaceKey(snapshot, position, step, d, u, v, pass);
                }

                position[d]++;
                quadCount += MergeMask(mask, vertices, normals, colors, indices, position, d, u, v);
            }
        }

        if (indices.Count == 0) return null;

        return new MeshData(
            vertices.ToArray(),
            normals.ToArray(),
            colors.ToArray(),
            indices.ToArray(),
            quadCount);
    }

    /// <summary>
    /// Decides whether the boundary between the voxel at <paramref name="position"/>
    /// and the next one along <paramref name="d"/> carries a face, and packs
    /// everything that must match for two faces to merge into one int.
    /// </summary>
    private static int FaceKey(
        PaddedSnapshot snapshot,
        int[] position,
        int[] step,
        int d,
        int u,
        int v,
        MeshPass pass)
    {
        VoxelType near = snapshot.Get(position[0], position[1], position[2]);
        VoxelType far = snapshot.Get(
            position[0] + step[0],
            position[1] + step[1],
            position[2] + step[2]);

        bool nearSolid = MeshPassRules.Contains(near, pass);
        bool farSolid = MeshPassRules.Contains(far, pass);

        // Solid-to-solid and air-to-air are both invisible.
        if (nearSolid == farSolid) return 0;

        // The face belongs to whichever voxel is solid. If that voxel lives in a
        // neighbor chunk, skip it — the neighbor emits it when meshed. Without
        // this, every chunk boundary gets two coplanar copies of the same face.
        int solidAlongD = nearSolid ? position[d] : position[d] + 1;
        if (solidAlongD < 0 || solidAlongD >= Size) return 0;

        VoxelType type = nearSolid ? near : far;
        VoxelType outward = nearSolid ? far : near;

        // Opaque geometry already supplies the boundary against a lake bed or
        // bank. Emitting a second, transparent face there only spends triangles
        // below the terrain and grows a dark overlapping sheet along shorelines.
        if (!MeshPassRules.EmitsBoundary(type, outward, pass)) return 0;

        int ownerX = nearSolid ? position[0] : position[0] + step[0];
        int ownerZ = nearSolid ? position[2] : position[2] + step[2];
        int tint = snapshot.Tint(ownerX, ownerZ);

        bool backface = !nearSolid;

        // AO is sampled in the plane one step out from the face, on the air side.
        int ax = position[0] + (nearSolid ? step[0] : 0);
        int ay = position[1] + (nearSolid ? step[1] : 0);
        int az = position[2] + (nearSolid ? step[2] : 0);

        int ao0 = Occlusion(snapshot, ax, ay, az, u, -1, v, -1);
        int ao1 = Occlusion(snapshot, ax, ay, az, u, +1, v, -1);
        int ao2 = Occlusion(snapshot, ax, ay, az, u, +1, v, +1);
        int ao3 = Occlusion(snapshot, ax, ay, az, u, -1, v, +1);

        return (int)type
             | (backface ? 1 << 8 : 0)
             | (ao0 << 9) | (ao1 << 11) | (ao2 << 13) | (ao3 << 15)
             | (tint << 17);
    }

    /// <summary>
    /// Ambient occlusion for one corner of a face: 3 = open, 0 = fully buried.
    /// Reads the two edge-adjacent voxels and the diagonal one around the corner.
    /// </summary>
    private static int Occlusion(
        PaddedSnapshot snapshot, int x, int y, int z, int axisU, int du, int axisV, int dv)
    {
        bool side1 = SolidAt(snapshot, x, y, z, axisU, du, axisV, 0);
        bool side2 = SolidAt(snapshot, x, y, z, axisU, 0, axisV, dv);

        // Two solid sides seal the corner; whatever is diagonally behind them
        // cannot make it darker or lighter.
        if (side1 && side2) return 0;

        bool corner = SolidAt(snapshot, x, y, z, axisU, du, axisV, dv);
        return 3 - ((side1 ? 1 : 0) + (side2 ? 1 : 0) + (corner ? 1 : 0));
    }

    private static bool SolidAt(
        PaddedSnapshot snapshot, int x, int y, int z, int axisA, int deltaA, int axisB, int deltaB)
    {
        if (axisA == 0) x += deltaA; else if (axisA == 1) y += deltaA; else z += deltaA;
        if (axisB == 0) x += deltaB; else if (axisB == 1) y += deltaB; else z += deltaB;
        return snapshot.IsOpaque(x, y, z);
    }

    /// <summary>
    /// Collapses the slice mask into maximal rectangles, widening along u first
    /// and then growing along v while every cell of the row matches. Returns the
    /// number of quads emitted.
    /// </summary>
    private static int MergeMask(
        int[] mask,
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Color> colors,
        List<int> indices,
        int[] position,
        int d, int u, int v)
    {
        int quads = 0;

        for (int j = 0; j < Size; j++)
        {
            for (int i = 0; i < Size;)
            {
                int key = mask[j * Size + i];
                if (key == 0)
                {
                    i++;
                    continue;
                }

                int width = 1;
                while (i + width < Size && mask[j * Size + i + width] == key)
                {
                    width++;
                }

                int height = 1;
                while (j + height < Size && RowMatches(mask, key, i, j + height, width))
                {
                    height++;
                }

                position[u] = i;
                position[v] = j;
                EmitQuad(vertices, normals, colors, indices, position, d, u, v, width, height, key);
                quads++;

                for (int row = 0; row < height; row++)
                for (int col = 0; col < width; col++)
                {
                    mask[(j + row) * Size + i + col] = 0;
                }

                i += width;
            }
        }

        return quads;
    }

    private static bool RowMatches(int[] mask, int key, int i, int j, int width)
    {
        for (int k = 0; k < width; k++)
        {
            if (mask[j * Size + i + k] != key) return false;
        }
        return true;
    }

    private static void EmitQuad(
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Color> colors,
        List<int> indices,
        int[] position,
        int d, int u, int v,
        int width, int height,
        int key)
    {
        var type = (VoxelType)(key & 0xFF);
        bool backface = (key & (1 << 8)) != 0;
        int ao0 = (key >> 9) & 3;
        int ao1 = (key >> 11) & 3;
        int ao2 = (key >> 13) & 3;
        int ao3 = (key >> 15) & 3;
        byte tint = (byte)((key >> 17) & 0x0F);

        var origin = new Vector3(position[0], position[1], position[2]);

        var alongU = Vector3.Zero;
        alongU[u] = width;
        var alongV = Vector3.Zero;
        alongV[v] = height;

        var normal = Vector3.Zero;
        normal[d] = backface ? -1 : 1;

        Color baseColor = VoxelPalette.Of(type, tint);

        int start = vertices.Count;
        // Corner order matches the AO order in FaceKey: (u0,v0), (u1,v0), (u1,v1), (u0,v1).
        vertices.Add(origin);
        vertices.Add(origin + alongU);
        vertices.Add(origin + alongU + alongV);
        vertices.Add(origin + alongV);

        colors.Add(Shade(baseColor, ao0));
        colors.Add(Shade(baseColor, ao1));
        colors.Add(Shade(baseColor, ao2));
        colors.Add(Shade(baseColor, ao3));

        for (int i = 0; i < 4; i++)
        {
            normals.Add(normal);
        }

        // Split the quad along whichever diagonal joins the two most similar
        // corners. Triangulating a quad whose AO forms a gradient across the wrong
        // diagonal produces a visible crease running the wrong way.
        bool flip = ao0 + ao2 > ao1 + ao3;

        // In this order the right-hand normal of (0,1,2) is +axis d, whichever
        // way the face points. Godot renders clockwise triangles as front-facing,
        // so a face whose normal is +d needs the reverse of that (see CLAUDE.md).
        if (flip)
        {
            AddTriangle(indices, start, 1, 2, 3, backface);
            AddTriangle(indices, start, 1, 3, 0, backface);
        }
        else
        {
            AddTriangle(indices, start, 0, 1, 2, backface);
            AddTriangle(indices, start, 0, 2, 3, backface);
        }
    }

    private static void AddTriangle(List<int> indices, int start, int a, int b, int c, bool backface)
    {
        indices.Add(start + a);
        if (backface)
        {
            indices.Add(start + b);
            indices.Add(start + c);
        }
        else
        {
            indices.Add(start + c);
            indices.Add(start + b);
        }
    }

    private static Color Shade(Color color, int ao)
    {
        float f = AoShade[ao];
        return new Color(color.R * f, color.G * f, color.B * f);
    }
}
