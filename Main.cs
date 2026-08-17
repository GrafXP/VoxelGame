using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Godot;

namespace VoxelGame;

/// <summary>
/// Phase 1 scaffold: builds one hardcoded terrain-shaped chunk and renders it
/// with the naive mesher. Everything here is temporary — phase 3 replaces the
/// handmade heightmap with real noise and phase 4 replaces this method with the
/// ChunkManager.
/// </summary>
public partial class Main : Node3D
{
    public override void _Ready()
    {
        GD.Print("=== VoxelGame — phase 1 ===");
        GD.Print($"  Godot   : {Engine.GetVersionInfo()["string"]}");
        GD.Print($"  Runtime : {RuntimeInformation.FrameworkDescription}");
        GD.Print($"  Chunk   : {VoxelConstants.ChunkSize}^3 voxels @ "
               + $"{VoxelConstants.VoxelSize} m = {VoxelConstants.ChunkWorldSize} m cube");

        var key = new ChunkKey(0, 0, 0);
        Chunk chunk = BuildDemoChunk(key, out int solidVoxels);

        var timer = Stopwatch.StartNew();
        ArrayMesh? mesh = NaiveMesher.Build(chunk, out int quads);
        timer.Stop();

        if (mesh is null)
        {
            GD.PushWarning("Demo chunk produced no surface — nothing to render.");
            return;
        }

        GD.Print($"  Solid   : {solidVoxels} / {VoxelConstants.ChunkVoxelCount} voxels");
        // The phase 2 baseline: greedy meshing has to beat this quad count by a
        // wide margin on the exact same chunk.
        GD.Print($"  Naive   : {quads} quads, {quads * 2} tris, {timer.Elapsed.TotalMilliseconds:F1} ms");

        var instance = new MeshInstance3D
        {
            Name = $"Chunk{key.X}_{key.Y}_{key.Z}",
            Mesh = mesh,
            MaterialOverride = CreateTerrainMaterial(),
        };

        // The mesher emits unit-cube coordinates; world scale lands here and
        // nowhere else, so this same line serves every LOD level later.
        (float ox, float oy, float oz) = key.OriginMeters;
        instance.Transform = new Transform3D(
            Basis.Identity.Scaled(Vector3.One * key.VoxelScale),
            new Vector3(ox, oy, oz));

        AddChild(instance);
        Screenshot.InstallIfRequested(this);

        GD.Print("  WASD + mouse to fly, Space/Ctrl up/down, Shift sprint, Esc releases mouse.");
    }

    /// <summary>
    /// A hand-rolled heightmap — no noise yet, that is phase 3. It only has to be
    /// terrain-shaped enough to show that faces point outward and that the
    /// material layering reads correctly.
    /// </summary>
    private static Chunk BuildDemoChunk(ChunkKey key, out int solidVoxels)
    {
        const int size = VoxelConstants.ChunkSize;
        const int waterLine = 12;

        var chunk = new Chunk(key, VoxelType.Air);
        solidVoxels = 0;

        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        {
            float raw = 16f
                      + 6f * MathF.Sin(x * 0.20f) * MathF.Cos(z * 0.17f)
                      + 3f * MathF.Sin((x + z) * 0.11f);
            int height = Math.Clamp((int)raw, 1, size - 1);

            for (int y = 0; y <= height; y++)
            {
                int depth = height - y;
                VoxelType type = depth switch
                {
                    0 => height <= waterLine ? VoxelType.Sand : VoxelType.Grass,
                    <= 3 => VoxelType.Dirt,
                    _ => VoxelType.Stone,
                };

                chunk.Set(x, y, z, type);
                solidVoxels++;
            }
        }

        return chunk;
    }

    /// <summary>
    /// One material for the whole world: color comes from the vertex stream, which
    /// is where the mesher folds material and (from phase 2) baked AO together.
    /// </summary>
    private static StandardMaterial3D CreateTerrainMaterial() => new()
    {
        VertexColorUseAsAlbedo = true,
        Roughness = 1.0f,
        Metallic = 0.0f,
    };
}
