using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Godot;

namespace VoxelGame;

/// <summary>
/// Scaffold: generates a 5×5 grid of chunk columns from the terrain generator,
/// meshes the ones that straddle the surface, and renders them.
///
/// Still temporary. It generates and meshes everything on the main thread in
/// _Ready, which is exactly what phase 4's ChunkManager exists to stop doing —
/// the point here is only to show that the generator produces a continuous
/// landscape across chunk borders and that the height cache keeps the rest of the
/// world free.
/// </summary>
public partial class Main : Node3D
{
    /// <summary>Chunk columns either side of the origin — 5×5 columns, 40 m square.</summary>
    private const int GridRadius = 2;

    public override void _Ready()
    {
        GD.Print("=== VoxelGame — phase 3 ===");
        GD.Print($"  Godot   : {Engine.GetVersionInfo()["string"]}");
        GD.Print($"  Runtime : {RuntimeInformation.FrameworkDescription}");
        GD.Print($"  Chunk   : {VoxelConstants.ChunkSize}^3 voxels @ "
               + $"{VoxelConstants.VoxelSize} m = {VoxelConstants.ChunkWorldSize} m cube");
        GD.Print($"  World   : {VoxelConstants.WorldHeightVoxels} voxels tall = "
               + $"{VoxelConstants.WorldHeightVoxels * VoxelConstants.VoxelSize} m, seed {VoxelConstants.WorldSeed}");

        var generator = new TerrainGenerator();

        var timer = Stopwatch.StartNew();
        Dictionary<ChunkKey, Chunk> chunks = GenerateGrid(generator, out int uniformAir, out int uniformStone);
        double generateMs = timer.Elapsed.TotalMilliseconds;

        int mixed = chunks.Count - uniformAir - uniformStone;
        GD.Print($"  Slots   : {chunks.Count} chunks in {2 * GridRadius + 1}×{2 * GridRadius + 1} columns "
               + $"× {VoxelConstants.WorldHeightChunks} high, generated in {generateMs:F0} ms");
        GD.Print($"    uniform air   : {uniformAir}");
        GD.Print($"    uniform stone : {uniformStone}");
        GD.Print($"    meshed        : {mixed}  ({100.0 * mixed / chunks.Count:F0}% of the volume does real work)");

        timer.Restart();
        (int quads, int surfaces) = BuildMeshes(chunks);
        double meshMs = timer.Elapsed.TotalMilliseconds;

        GD.Print($"  Greedy  : {quads} quads, {quads * 2} tris across {surfaces} surfaces, {meshMs:F0} ms");

        PlaceCamera(generator);
        Screenshot.InstallIfRequested(this);

        GD.Print("  WASD + mouse to fly, Space/Ctrl up/down, Shift sprint, Esc releases mouse.");
    }

    /// <summary>
    /// Generates every chunk of every column in the grid. One heightmap per column
    /// serves all <see cref="VoxelConstants.WorldHeightChunks"/> chunks stacked in
    /// it — that sharing, and the min/max classification that comes with it, is
    /// what makes a 128 m tall world cost about what a one-chunk-tall one does.
    /// </summary>
    private static Dictionary<ChunkKey, Chunk> GenerateGrid(
        TerrainGenerator generator, out int uniformAir, out int uniformStone)
    {
        var chunks = new Dictionary<ChunkKey, Chunk>();
        uniformAir = 0;
        uniformStone = 0;

        for (int cz = -GridRadius; cz <= GridRadius; cz++)
        for (int cx = -GridRadius; cx <= GridRadius; cx++)
        {
            HeightCache column = generator.BuildColumn(cx, cz);

            for (int cy = 0; cy < VoxelConstants.WorldHeightChunks; cy++)
            {
                var key = new ChunkKey(cx, cy, cz);
                Chunk chunk = generator.Generate(key, column);
                chunks[key] = chunk;

                if (!chunk.IsUniform) continue;
                if (chunk.IsEmpty) uniformAir++; else uniformStone++;
            }
        }

        return chunks;
    }

    /// <summary>
    /// Snapshots and meshes every chunk that has voxels of its own, attaching a
    /// MeshInstance3D per result.
    ///
    /// Uniform chunks are skipped entirely, per PLAN.md section 4. For uniform
    /// <i>air</i> that is trivially safe. For uniform <i>stone</i> it holds
    /// anywhere inside the loaded set, because a pure heightfield cannot expose
    /// one: the classifier only calls a chunk stone when it sits a full soil depth
    /// below every surface in its column, and the surface never steps that far in
    /// a single voxel, so the neighbor across any boundary is solid there too.
    /// That margin is asserted in the test suite rather than assumed — measured at
    /// 2 voxels against a margin of 4 — because the day caves land (PLAN.md
    /// section 9) it stops being true.
    ///
    /// At the outer rim of the grid the neighbor is simply missing and reads as
    /// air, so the world ends in a shell of surface chunks with nothing under it.
    /// That is only visible in this isolated demo; phase 4 always keeps a loaded
    /// ring beyond anything the player can see.
    /// </summary>
    private (int Quads, int Surfaces) BuildMeshes(Dictionary<ChunkKey, Chunk> chunks)
    {
        Chunk? Neighbor(ChunkKey key) => chunks.GetValueOrDefault(key);

        StandardMaterial3D material = CreateTerrainMaterial();
        int quads = 0;
        int surfaces = 0;

        foreach ((ChunkKey key, Chunk chunk) in chunks)
        {
            if (chunk.IsUniform) continue;

            // The snapshot reads the real neighbors, so faces on a shared border
            // are suppressed on both sides and the landscape has no seams. Feeding
            // the mesher an isolated chunk instead is what produces the classic
            // grid of walled-off boxes.
            PaddedSnapshot snapshot = PaddedSnapshot.Build(chunk, Neighbor);
            MeshData? data = GreedyMesher.Build(snapshot);
            if (data is null) continue;

            quads += data.QuadCount;
            surfaces++;

            (float ox, float oy, float oz) = key.OriginMeters;
            AddChild(new MeshInstance3D
            {
                Name = $"Chunk{key.X}_{key.Y}_{key.Z}",
                Mesh = data.ToArrayMesh(),
                MaterialOverride = material,

                // The mesher emits unit-cube coordinates; world scale lands here
                // and nowhere else, so this same line serves every LOD level later.
                Transform = new Transform3D(
                    Basis.Identity.Scaled(Vector3.One * key.VoxelScale),
                    new Vector3(ox, oy, oz)),
            });
        }

        return (quads, surfaces);
    }

    /// <summary>
    /// Drops the debug camera above the middle of the grid. Hardcoding a height
    /// would put it underground or in orbit the moment the seed or the terrain
    /// constants change, and a screenshot run has nobody there to fly it.
    /// </summary>
    private void PlaceCamera(TerrainGenerator generator)
    {
        var camera = GetNodeOrNull<Camera3D>("DebugFlyCamera");
        if (camera is null) return;

        // Middle of the grid: columns -2..2 span -16 m to +24 m.
        const float center = 0.5f * GridRadius * VoxelConstants.ChunkWorldSize;
        int centerVoxel = Coords.WorldPosToVoxelAxis(center);
        float ground = generator.SurfaceY(centerVoxel, centerVoxel, 0) * VoxelConstants.VoxelSize;

        // Back off along the scene's own view direction (yaw 45°, pitch -30°) so
        // the camera keeps the framing the .tscn set up.
        camera.GlobalPosition = new Vector3(center + 18f, ground + 10f, center + 18f);

        GD.Print($"  Camera  : ground at {ground:F1} m under the grid center, camera at {camera.GlobalPosition.Y:F1} m");
    }

    /// <summary>
    /// One material for the whole world: color comes from the vertex stream, which
    /// is where the mesher folds material and baked AO together.
    /// </summary>
    private static StandardMaterial3D CreateTerrainMaterial() => new()
    {
        VertexColorUseAsAlbedo = true,
        Roughness = 1.0f,
        Metallic = 0.0f,
    };
}
