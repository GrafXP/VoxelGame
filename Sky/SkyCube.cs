using Godot;

namespace VoxelGame;

/// <summary>
/// The sun and the moon, as actual cubes in the sky (PLAN.md phase 5.1).
///
/// A cube rather than the sky shader's round disc, because everything else in this
/// world is a cube. It sits a fixed distance along the body's direction and follows
/// the camera, so it reads as being at infinity while still being real geometry —
/// which means <b>terrain occludes it</b>, and the sun genuinely sets behind a hill
/// rather than through it.
///
/// Two small things that would otherwise go wrong:
/// <list type="bullet">
/// <item>Fog is disabled on the material. At <see cref="VoxelConstants.SkyBodyDistanceMeters"/>
/// even clear-weather fog eats about 80% of it, and in rain it disappears entirely.</item>
/// <item>Face brightness is baked into vertex colors against a fixed direction. An
/// unshaded cube in one flat color reads as a hexagon, not a cube — and it cannot be
/// lit for real, because the light source <i>is</i> this object.</item>
/// </list>
/// </summary>
public partial class SkyCube : MeshInstance3D
{
    /// <summary>
    /// Direction the baked face shading pretends to come from. Arbitrary, but fixed:
    /// it only has to make three visible faces differ from each other.
    /// </summary>
    private static readonly Vector3 ShadeFrom = new Vector3(0.4f, 0.8f, 0.5f).Normalized();

    private StandardMaterial3D _material = null!;
    private float _overdrive;

    /// <param name="overdrive">
    /// How far past full white the body is driven. Above ~1 the faces clip together
    /// and the cube reads as a glowing blob whose <i>silhouette</i> is still plainly
    /// six-sided — which is what a sun should look like. Below 1 the baked face
    /// shading survives and the cube reads as a solid object, which is what the moon
    /// should look like. There is no single value that does both.
    /// </param>
    public static SkyCube Install(Node3D root, string name, float sizeMeters, float overdrive)
    {
        var cube = new SkyCube
        {
            Name = name,
            Mesh = BuildCube(),
            Scale = Vector3.One * sizeMeters,
            CastShadow = ShadowCastingSetting.Off,

            // Kept out of the shadow-caster and reflection paths entirely; it is a
            // billboard that happens to have volume.
            GIMode = GIModeEnum.Disabled,

            // Turned so a corner faces roughly down-and-toward the viewer, which is
            // where it is always seen from. Nearly face-on it reads as a flat tilted
            // square; on the corner, three faces of different brightness are visible
            // at once and it reads as the cube it is.
            Rotation = new Vector3(Mathf.DegToRad(35f), Mathf.DegToRad(45f), 0f),
            _overdrive = overdrive,
        };

        cube._material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,

            // The vertex colors carry face shading; AlbedoColor carries the body's
            // color and brightness, and the two multiply.
            VertexColorUseAsAlbedo = true,

            // Without this the body is fogged like any other geometry 400 m out, and
            // in rain it vanishes completely.
            DisableFog = true,

            // Sidesteps the winding trap in CLAUDE.md rather than betting on it: for
            // an opaque convex solid, back faces are hidden by depth anyway.
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

        cube.MaterialOverride = cube._material;
        root.AddChild(cube);
        return cube;
    }

    /// <summary>
    /// Parks the body along <paramref name="direction"/> as seen from
    /// <paramref name="viewer"/>, and sets its color. A brightness of zero hides it.
    /// </summary>
    public void PointAt(Vector3 viewer, (float East, float Up, float North) direction, Color color, float brightness)
    {
        Visible = brightness > 0.001f;
        if (!Visible) return;

        var offset = new Vector3(direction.East, direction.Up, direction.North);
        GlobalPosition = viewer + offset * VoxelConstants.SkyBodyDistanceMeters;

        // The material is unshaded, so albedo is the final color and Godot does not
        // clamp it — see the overdrive parameter for why the sun and the moon want
        // different values here.
        _material.AlbedoColor = color * brightness * _overdrive;
    }

    /// <summary>
    /// A unit cube with per-face brightness in the vertex colors.
    ///
    /// Hand-built rather than a <see cref="BoxMesh"/> because a BoxMesh carries no
    /// vertex colors, and without them an unshaded cube is a flat hexagonal blob.
    /// </summary>
    private static ArrayMesh BuildCube()
    {
        // Face normal, then the two in-plane axes that sweep its corners.
        (Vector3 Normal, Vector3 U, Vector3 V)[] faces =
        [
            (Vector3.Right, Vector3.Up, Vector3.Back),
            (Vector3.Left, Vector3.Up, Vector3.Forward),
            (Vector3.Up, Vector3.Back, Vector3.Right),
            (Vector3.Down, Vector3.Forward, Vector3.Right),
            (Vector3.Back, Vector3.Up, Vector3.Left),
            (Vector3.Forward, Vector3.Up, Vector3.Right),
        ];

        var vertices = new Vector3[24];
        var normals = new Vector3[24];
        var colors = new Color[24];
        var indices = new int[36];

        for (int f = 0; f < faces.Length; f++)
        {
            (Vector3 normal, Vector3 u, Vector3 v) = faces[f];

            // 0.55..1.00. Wider than it looks like it needs to be, because the body
            // is then overdriven past white: at a narrow spread every face clips to
            // 1.0 and the cube goes back to being a flat bright blob. The spread has
            // to survive the overdrive, not just look right before it.
            float shade = 0.55f + 0.45f * (0.5f + 0.5f * normal.Dot(ShadeFrom));

            int b = f * 4;
            Vector3 center = normal * 0.5f;
            vertices[b + 0] = center - u * 0.5f - v * 0.5f;
            vertices[b + 1] = center + u * 0.5f - v * 0.5f;
            vertices[b + 2] = center + u * 0.5f + v * 0.5f;
            vertices[b + 3] = center - u * 0.5f + v * 0.5f;

            for (int i = 0; i < 4; i++)
            {
                normals[b + i] = normal;
                colors[b + i] = new Color(shade, shade, shade);
            }

            int t = f * 6;
            indices[t + 0] = b + 0;
            indices[t + 1] = b + 1;
            indices[t + 2] = b + 2;
            indices[t + 3] = b + 0;
            indices[t + 4] = b + 2;
            indices[t + 5] = b + 3;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Color] = colors;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }
}
