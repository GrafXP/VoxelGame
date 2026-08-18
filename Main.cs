using System.Runtime.InteropServices;
using Godot;

namespace VoxelGame;

/// <summary>
/// Bootstrap. From phase 4 on, the world is owned by <see cref="ChunkManager"/>
/// and streams around whichever camera is current — this stands it up, spawns the
/// player, and installs the debug tools.
///
/// Two cameras exist on purpose. The player owns the game camera; the free-fly
/// camera from phase 0 stays as a debug view, reachable with F, because looking at
/// terrain from above is how most of the phases so far were verified.
/// </summary>
public partial class Main : Node3D
{
    private ChunkManager _world = null!;
    private DebugFlyCamera? _fly;
    private PlayerController? _player;

    public override void _Ready()
    {
        GD.Print("=== VoxelGame — phase 5 ===");
        GD.Print($"  Godot   : {Engine.GetVersionInfo()["string"]}");
        GD.Print($"  Runtime : {RuntimeInformation.FrameworkDescription}");
        GD.Print($"  Chunk   : {VoxelConstants.ChunkSize}^3 voxels @ "
               + $"{VoxelConstants.VoxelSize} m = {VoxelConstants.ChunkWorldSize} m cube");
        GD.Print($"  World   : {VoxelConstants.WorldHeightVoxels} voxels tall = "
               + $"{VoxelConstants.WorldHeightVoxels * VoxelConstants.VoxelSize} m, seed {VoxelConstants.WorldSeed}");
        GD.Print($"  Budget  : {VoxelConstants.MeshUploadsPerFrame} mesh uploads, "
               + $"{VoxelConstants.CollisionBuildsPerFrame} collision shapes per frame");

        _world = new ChunkManager { Name = "World" };
        AddChild(_world);

        _fly = GetNodeOrNull<DebugFlyCamera>("DebugFlyCamera");
        PlaceFlyCamera();

        // The flythrough measures streaming against a moving camera; a player
        // standing in the middle of it would be measuring something else.
        if (!CommandLine.HasFlag(CommandLine.FreecamFlag) && !Flythrough.Requested(out _))
        {
            SpawnPlayer();
        }

        Screenshot.InstallIfRequested(this, _world);
        Flythrough.InstallIfRequested(this, _world);
        Walkthrough.InstallIfRequested(this, _world, _player);

        GD.Print(_player is null
            ? "  WASD + mouse to fly, Space/Ctrl up/down, Shift sprint, Esc releases mouse."
            : "  WASD + mouse to walk, Space jumps, Shift sprints, F toggles the free-fly camera, Esc releases mouse.");
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_player is null || _fly is null) return;
        if (@event is not InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.F }) return;

        ToggleCamera();
    }

    private void SpawnPlayer()
    {
        _player = new PlayerController { Name = "Player" };
        _player.Bind(_world);
        AddChild(_player);

        _player.RequestSpawn(0f, 0f);
        _player.MakeCurrent();
    }

    /// <summary>
    /// Puts the free-fly camera above the ground at the origin. Terrain height
    /// depends on the seed, so this cannot live in the scene file.
    /// </summary>
    private void PlaceFlyCamera()
    {
        if (_fly is null) return;

        float ground = _world.SurfaceHeightMeters(0f, 0f);
        _fly.GlobalPosition = new Vector3(0f, ground + 12f, 0f);

        GD.Print($"  Camera  : ground at {ground:F1} m, free-fly camera at {_fly.GlobalPosition.Y:F1} m");
    }

    /// <summary>
    /// Swaps between the player and the free-fly camera.
    ///
    /// Coming back drops the player wherever the camera was left, which is not
    /// just convenience: streaming and collision both follow the current camera,
    /// so a player left behind at the old spot would be standing in terrain that
    /// has since been evicted.
    /// </summary>
    private void ToggleCamera()
    {
        if (_player!.Camera.Current)
        {
            _fly!.GlobalPosition = _player.Camera.GlobalPosition;
            _fly.MakeCurrent();
            _player.ProcessMode = ProcessModeEnum.Disabled;
            GD.Print("  Camera  : free-fly. F drops the player back in here.");
            return;
        }

        _player.ProcessMode = ProcessModeEnum.Inherit;
        Vector3 at = _fly!.GlobalPosition;
        _player.RequestSpawn(at.X, at.Z);
        _player.MakeCurrent();
        GD.Print($"  Camera  : player, dropping in at ({at.X:F0}, {at.Z:F0}).");
    }
}
