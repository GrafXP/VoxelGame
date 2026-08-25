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
    private DayCycle? _day;
    private CloudLayer? _clouds;
    private Rain? _rain;
    private DebugHud? _hud;

    public override void _Ready()
    {
        GD.Print("=== VoxelGame — phase 5.4 ===");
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

        if (CommandLine.TryGetValue(CommandLine.MeshStyleFlag, out string requestedStyle))
        {
            if (TerrainMeshStyles.TryParse(requestedStyle, out TerrainMeshStyle style))
            {
                _world.SetMeshStyle(style);
            }
            else
            {
                GD.PushWarning($"Unknown mesh style '{requestedStyle}'; use cubes, heightfield, faceted, or organic.");
            }
        }

        // The sky owns the clock, and the clock owns the weather. Clouds and rain
        // are downstream of one wetness value — see Weather for why that is a
        // number rather than a state machine.
        _day = DayCycle.Install(this);
        _clouds = CloudLayer.Install(this, _world.MeshStyle);
        _rain = Rain.Install(this, _world, _clouds);

        if (CommandLine.TryGetFrozenPhase(out float phase) && !DayCycleShots.Requested(out _))
        {
            _day?.Freeze(phase);
            GD.Print($"  Clock   : frozen at phase {phase:F3}, "
                   + $"sun elevation {SunPath.Elevation(phase):+0.00;-0.00}");
        }
        else
        {
            GD.Print($"  Clock   : {VoxelConstants.SecondsPerDay:F0} s per day, "
                   + $"starting at phase {VoxelConstants.DayStartPhase:F2}");
        }

        if (CommandLine.TryGetFloat(CommandLine.WetnessFlag, out float forced))
        {
            _day?.ForceWetness(forced);
            GD.Print($"  Weather : forced to wetness {forced:F2}");
        }
        else if (CommandLine.Unattended)
        {
            // Pinned clear for the same reason the clock is pinned: --fly and
            // --walk are compared against phase 4's numbers, and rain is a
            // different scene. --wetness is how it gets measured deliberately.
            _day?.ForceWetness(0f);
            GD.Print("  Weather : pinned clear for an unattended run (--wetness overrides)");
        }

        _fly = GetNodeOrNull<DebugFlyCamera>("DebugFlyCamera");
        PlaceFlyCamera();

        // The flythrough measures streaming against a moving camera; a player
        // standing in the middle of it would be measuring something else.
        if (!CommandLine.HasFlag(CommandLine.FreecamFlag) && !Flythrough.Requested(out _))
        {
            SpawnPlayer();
        }

        _hud = DebugHud.Install(this, _world, _player, _day, _clouds);

        Screenshot.InstallIfRequested(this, _world, _clouds);
        DayCycleShots.InstallIfRequested(this, _world, _day, _clouds);
        Flythrough.InstallIfRequested(this, _world, _clouds, _rain);
        Walkthrough.InstallIfRequested(this, _world, _player);

        GD.Print(_player is null
            ? "  WASD + mouse to fly, Space/Ctrl up/down, Shift sprint, M cycles mesh style, Esc releases mouse."
            : "  WASD + mouse to walk, Space jumps, Shift sprints, F toggles the free-fly camera, M cycles mesh style, F3 toggles diagnostics, Esc releases mouse.");
    }

    /// <summary>
    /// Pushes the day cycle's one number out to everything downstream of it. The
    /// wiring lives here rather than inside <see cref="DayCycle"/> so the sky does
    /// not have to know that clouds or rain exist.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_day is null) return;

        Camera3D? camera = GetViewport().GetCamera3D();
        _day.SetUnderwater(camera is not null && _world.VoxelAt(camera.GlobalPosition).IsFluid());
        _clouds?.SetWetness(_day.Wetness);
        _rain?.Update(_day.Wetness, SunPath.SkyLight(_day.Phase));
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;

        if (key.PhysicalKeycode == Key.M || key.Keycode == Key.M)
        {
            _world.CycleMeshStyle();
            _clouds?.SetMeshStyle(_world.MeshStyle);
            GetViewport().SetInputAsHandled();
            return;
        }

        if (_player is null || _fly is null) return;
        if (key.PhysicalKeycode != Key.F && key.Keycode != Key.F) return;

        ToggleCamera();
    }

    private void SpawnPlayer()
    {
        _player = new PlayerController { Name = "Player" };
        _player.Bind(_world);
        AddChild(_player);

        (float x, float z) = StartPosition();
        _player.RequestSpawn(x, z);
        _player.MakeCurrent();

        // Lets an unattended shot be aimed at something directional. Without it the
        // sun spends every screenshot outside the frame and "is there a sun disc?"
        // is unanswerable.
        if (CommandLine.TryGetFloat(CommandLine.YawFlag, out float yaw))
        {
            _player.SetYaw(Mathf.DegToRad(yaw));
            GD.Print($"  View    : yaw pinned to {yaw:F0} deg");
        }

        if (CommandLine.TryGetFloat(CommandLine.PitchFlag, out float pitch))
        {
            _player.SetPitch(Mathf.DegToRad(pitch));
            GD.Print($"  View    : pitch pinned to {pitch:F0} deg");
        }
    }

    /// <summary>
    /// Puts the free-fly camera above the ground at the origin. Terrain height
    /// depends on the seed, so this cannot live in the scene file.
    /// </summary>
    private void PlaceFlyCamera()
    {
        if (_fly is null) return;

        (float x, float z) = StartPosition();
        float ground = _world.SurfaceHeightMeters(x, z);
        float variation = _world.SurfaceVariationMeters(x, z);
        _fly.GlobalPosition = new Vector3(x, ground + variation + 12f, z);

        GD.Print($"  Camera  : ({x:F1}, {z:F1}) ground at {ground:F1} m, "
               + $"free-fly camera at {_fly.GlobalPosition.Y:F1} m");
    }

    private static (float X, float Z) StartPosition()
    {
        float x = CommandLine.TryGetFloat(CommandLine.PositionXFlag, out float requestedX)
            ? requestedX
            : VoxelConstants.DefaultSpawnXMeters;
        float z = CommandLine.TryGetFloat(CommandLine.PositionZFlag, out float requestedZ)
            ? requestedZ
            : VoxelConstants.DefaultSpawnZMeters;
        return (x, z);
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
