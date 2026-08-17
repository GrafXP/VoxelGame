using System.Runtime.InteropServices;
using Godot;

namespace VoxelGame;

/// <summary>
/// Bootstrap. From phase 4 on, the world is owned by <see cref="ChunkManager"/>
/// and streams around the camera — this only stands it up, drops the camera onto
/// the terrain, and installs the debug tools.
/// </summary>
public partial class Main : Node3D
{
    private ChunkManager _world = null!;

    public override void _Ready()
    {
        GD.Print("=== VoxelGame — phase 4 ===");
        GD.Print($"  Godot   : {Engine.GetVersionInfo()["string"]}");
        GD.Print($"  Runtime : {RuntimeInformation.FrameworkDescription}");
        GD.Print($"  Chunk   : {VoxelConstants.ChunkSize}^3 voxels @ "
               + $"{VoxelConstants.VoxelSize} m = {VoxelConstants.ChunkWorldSize} m cube");
        GD.Print($"  World   : {VoxelConstants.WorldHeightVoxels} voxels tall = "
               + $"{VoxelConstants.WorldHeightVoxels * VoxelConstants.VoxelSize} m, seed {VoxelConstants.WorldSeed}");
        GD.Print($"  Budget  : {VoxelConstants.MeshUploadsPerFrame} mesh uploads per frame");

        _world = new ChunkManager { Name = "World" };
        AddChild(_world);

        PlaceCamera();

        Screenshot.InstallIfRequested(this, _world);
        Flythrough.InstallIfRequested(this, _world);

        GD.Print("  WASD + mouse to fly, Space/Ctrl up/down, Shift sprint, Esc releases mouse.");
    }

    /// <summary>
    /// Puts the camera above the ground at the origin. Terrain height depends on
    /// the seed, so this cannot live in the scene file.
    /// </summary>
    private void PlaceCamera()
    {
        var camera = GetNodeOrNull<Camera3D>("DebugFlyCamera");
        if (camera is null) return;

        float ground = _world.SurfaceHeightMeters(0f, 0f);
        camera.GlobalPosition = new Vector3(0f, ground + 12f, 0f);

        GD.Print($"  Camera  : ground at {ground:F1} m, camera at {camera.GlobalPosition.Y:F1} m");
    }
}
