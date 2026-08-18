using System;
using System.Diagnostics;
using System.Text;
using Godot;

namespace VoxelGame;

/// <summary>
/// Live on-screen diagnostics for the systems that decide whether the world is
/// healthy. Visible during interactive play, toggled with F3, and hidden from
/// unattended captures unless <c>--hud</c> is present.
/// </summary>
public partial class DebugHud : CanvasLayer
{
    private const double RefreshSeconds = 0.20;

    private readonly StringBuilder _text = new(768);

    private ChunkManager _world = null!;
    private PlayerController? _player;
    private DayCycle? _day;
    private CloudLayer? _clouds;
    private Label _label = null!;
    private double _untilRefresh;

    public static DebugHud Install(
        Node root,
        ChunkManager world,
        PlayerController? player,
        DayCycle? day,
        CloudLayer? clouds)
    {
        var hud = new DebugHud
        {
            Name = "DebugHud",
            Layer = 100,
            _world = world,
            _player = player,
            _day = day,
            _clouds = clouds,
        };

        root.AddChild(hud);
        return hud;
    }

    public override void _Ready()
    {
        _label = new Label
        {
            Name = "Readout",
            Position = new Vector2(12f, 10f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        // A dark outline remains readable against snow, cloud and night without a
        // large opaque rectangle covering the world the HUD is meant to diagnose.
        _label.AddThemeFontSizeOverride("font_size", 15);
        _label.AddThemeColorOverride("font_color", new Color(0.92f, 0.96f, 1f));
        _label.AddThemeColorOverride("font_outline_color", new Color(0.02f, 0.025f, 0.035f, 0.95f));
        _label.AddThemeConstantOverride("outline_size", 5);
        AddChild(_label);

        _label.Visible = !CommandLine.Unattended || CommandLine.HasFlag(CommandLine.DebugHudFlag);
        Refresh();
    }

    public override void _Process(double delta)
    {
        if (!_label.Visible) return;

        _untilRefresh -= delta;
        if (_untilRefresh > 0.0) return;

        _untilRefresh = RefreshSeconds;
        Refresh();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.PhysicalKeycode != Key.F3 && key.Keycode != Key.F3) return;

        _label.Visible = !_label.Visible;
        _untilRefresh = 0.0;
        GetViewport().SetInputAsHandled();
    }

    private void Refresh()
    {
        Camera3D? camera = GetViewport().GetCamera3D();
        Vector3 position = camera?.GlobalPosition ?? Vector3.Zero;
        ChunkKey chunk = Coords.WorldToChunk(
            Coords.WorldPosToVoxelAxis(position.X),
            Coords.WorldPosToVoxelAxis(position.Y),
            Coords.WorldPosToVoxelAxis(position.Z));

        double fps = Engine.GetFramesPerSecond();
        double frameMs = fps > 0 ? 1000.0 / fps : 0.0;
        string cameraMode = _player?.Camera.Current == true ? "PLAYER" : "FREECAM";

        _text.Clear();
        _text.Append("VOXELGAME  |  F3 HUD  ·  F camera\n");
        _text.Append($"{fps,3} fps  {frameMs,5:F1} ms  |  {cameraMode}  |  chunk {chunk}\n");
        _text.Append($"pos {position.X,7:F1}  {position.Y,6:F1}  {position.Z,7:F1} m");

        if (_player is not null)
        {
            Vector3 velocity = _player.Velocity;
            _text.Append($"  |  vel {velocity.Length(),4:F1} m/s  ");
            _text.Append(_player.Submerged ? "WATER" : _player.IsOnFloor() ? "FLOOR" : "AIR");
            _text.Append('\n');
            _text.Append($"player  active {YesNo(_player.Active)}  steps {_player.StepsTaken}  ");
            _text.Append($"blocked {_player.BlockedTicks}  jumps {_player.JumpsMade}\n");
        }
        else
        {
            _text.Append('\n');
        }

        if (_day is not null)
        {
            _text.Append($"day {Clock(_day.Phase)}  phase {SunPath.Wrap(_day.Phase):F3}  ");
            _text.Append($"sun {SunPath.Elevation(_day.Phase):+0.00;-0.00;0.00}  ");
            _text.Append($"wetness {_day.Wetness:F2}");
            if (_day.Paused) _text.Append("  PAUSED");
            _text.Append('\n');
        }

        _text.Append($"world   {_world.LoadedColumns} columns  {_world.LoadedChunks} chunks  ");
        _text.Append($"{_world.MeshNodes} chunks/{_world.MeshInstances} mesh instances  ");
        _text.Append($"jobs {_world.PendingJobs}+{_world.PendingResults}\n");
        _text.Append($"quads   {_world.OpaqueQuads} opaque + {_world.FluidQuads} water + ");
        _text.Append($"{_world.FoliageQuads} foliage\n");
        _text.Append($"upload  {_world.TotalUploads} made - {_world.TotalEvictions} freed = ");
        _text.Append($"{_world.TotalUploads - _world.TotalEvictions} live\n");

        double colliderMean = _world.TotalColliderBuilds > 0
            ? _world.TotalColliderMs / _world.TotalColliderBuilds
            : 0.0;
        _text.Append($"physics {_world.Colliders} bodies + {_world.PendingColliders} pending  ");
        _text.Append($"{_world.TotalColliderBuilds} builds  {colliderMean:F2}/{_world.WorstColliderMs:F2} ms mean/worst\n");

        if (_clouds is not null)
        {
            double cloudMean = _clouds.TotalTileBuilds > 0
                ? _clouds.TotalTileMs / _clouds.TotalTileBuilds
                : 0.0;
            _text.Append($"clouds  {_clouds.Tiles} tiles + {_clouds.PendingTiles} pending  ");
            _text.Append($"{_clouds.Quads} quads  {cloudMean:F2}/{_clouds.WorstTileMs:F2} ms mean/worst\n");
        }

        using Process process = Process.GetCurrentProcess();
        _text.Append($"memory  {Megabytes(GC.GetTotalMemory(false)):F1} MB managed  ");
        _text.Append($"{Megabytes(process.WorkingSet64):F1} MB resident");

        _label.Text = _text.ToString();
    }

    private static string Clock(float phase)
    {
        int minutes = (int)MathF.Floor(SunPath.Wrap(phase) * 24f * 60f) % (24 * 60);
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static double Megabytes(long bytes) => bytes / (1024.0 * 1024.0);
}
