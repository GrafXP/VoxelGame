using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Godot;

namespace VoxelGame;

/// <summary>
/// Scaffold: builds one hardcoded terrain-shaped chunk, snapshots it and renders
/// the greedy mesh, reporting the naive mesher's quad count alongside as a
/// baseline. Everything here is temporary — phase 3 replaces the handmade
/// heightmap with real noise and phase 4 replaces this method with the
/// ChunkManager.
/// </summary>
public partial class Main : Node3D
{
    public override void _Ready()
    {
        GD.Print("=== VoxelGame — phase 2 ===");
        GD.Print($"  Godot   : {Engine.GetVersionInfo()["string"]}");
        GD.Print($"  Runtime : {RuntimeInformation.FrameworkDescription}");
        GD.Print($"  Chunk   : {VoxelConstants.ChunkSize}^3 voxels @ "
               + $"{VoxelConstants.VoxelSize} m = {VoxelConstants.ChunkWorldSize} m cube");

        var key = new ChunkKey(0, 0, 0);
        Chunk chunk = BuildDemoChunk(key, out int solidVoxels);
        GD.Print($"  Solid   : {solidVoxels} / {VoxelConstants.ChunkVoxelCount} voxels");

        // Kept only as the phase 1 baseline to measure against. Nothing renders it.
        var timer = Stopwatch.StartNew();
        NaiveMesher.Build(chunk, out int naiveQuads);
        double naiveMs = timer.Elapsed.TotalMilliseconds;

        timer.Restart();
        PaddedSnapshot snapshot = PaddedSnapshot.Build(chunk);
        double snapshotMs = timer.Elapsed.TotalMilliseconds;

        timer.Restart();
        MeshData? data = GreedyMesher.Build(snapshot);
        double greedyMs = timer.Elapsed.TotalMilliseconds;

        if (data is null)
        {
            GD.PushWarning("Demo chunk produced no surface — nothing to render.");
            return;
        }

        GD.Print($"  Naive   : {naiveQuads} quads, {naiveQuads * 2} tris, {naiveMs:F1} ms");
        GD.Print($"  Greedy  : {data.QuadCount} quads, {data.TriangleCount} tris, "
               + $"{greedyMs:F1} ms (snapshot {snapshotMs:F1} ms)");
        GD.Print($"  Reduced : {100.0 * (1.0 - (double)data.QuadCount / naiveQuads):F1}% fewer quads");

        ArrayMesh mesh = data.ToArrayMesh();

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
