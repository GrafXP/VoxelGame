using System;
using Godot;

namespace VoxelGame;

/// <summary>
/// Debug harness for the phase 4 bar: "fly in a straight line for a minute over
/// generating terrain with no stalls and flat memory."
///
/// Run with <c>-- --fly &lt;seconds&gt;</c> and it flies the camera at a constant
/// speed and a constant height above the ground, records every frame time, samples
/// memory as it goes, prints the distribution and quits. It implies
/// <c>--freecam</c>: this measures streaming, and a player standing in the middle
/// of it would measure something else.
/// </summary>
public partial class Flythrough : Node
{
    /// <summary>
    /// Fast enough to outrun the pipeline if anything is wrong: 24 m/s crosses a
    /// chunk every third of a second.
    /// </summary>
    private const float Speed = 24.0f;

    private const float Altitude = 12.0f;

    /// <summary>
    /// Frames before this are the cold-start burst — an empty world filling in.
    /// Reported separately, because averaging it into a minute of flight hides
    /// both numbers.
    /// </summary>
    private const double WarmupSeconds = 3.0;

    private readonly RunStats _stats = new(WarmupSeconds);

    private ChunkManager _manager = null!;
    private CloudLayer? _clouds;
    private Rain? _rain;
    private Camera3D _camera = null!;
    private Vector3 _origin;
    private double _duration;
    private double _elapsed;

    /// <summary>True when <c>--fly &lt;seconds&gt;</c> was passed after a bare <c>--</c>.</summary>
    public static bool Requested(out float seconds) =>
        CommandLine.TryGetFloat(CommandLine.FlyFlag, out seconds);

    public static void InstallIfRequested(Node parent, ChunkManager manager, CloudLayer? clouds = null, Rain? rain = null)
    {
        if (Requested(out float seconds))
        {
            parent.AddChild(new Flythrough { _manager = manager, _duration = seconds, _clouds = clouds, _rain = rain });
        }
    }

    public override void _Ready()
    {
        Camera3D? camera = GetViewport().GetCamera3D();
        if (camera is null)
        {
            GD.PushError("Flythrough found no camera.");
            GetTree().Quit();
            return;
        }

        _camera = camera;
        _origin = camera.GlobalPosition;

        GD.Print($"  FLY     : {_duration:F0} s at {Speed} m/s = {_duration * Speed:F0} m, "
               + $"{Altitude} m above the surface");
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        _stats.Sample(_elapsed, delta);

        Advance();

        if (_elapsed >= _duration)
        {
            Report();
            GetTree().Quit();
        }
    }

    /// <summary>
    /// Straight line along +X, riding a fixed height above whatever the terrain
    /// does. Flying at a fixed altitude instead would spend half the run inside a
    /// hill, where nothing streams and the measurement means nothing.
    /// </summary>
    private void Advance()
    {
        float travelled = (float)_elapsed * Speed;
        float x = _origin.X + travelled;
        float z = _origin.Z;

        _camera.GlobalPosition = new Vector3(x, _manager.SurfaceHeightMeters(x, z) + Altitude, z);
        _camera.LookAt(new Vector3(x + 30f, _manager.SurfaceHeightMeters(x + 30f, z), z), Vector3.Up);
    }

    private void Report()
    {
        GD.Print("");
        GD.Print("=== flythrough ===");
        GD.Print($"  distance : {_elapsed * Speed:F0} m in {_elapsed:F1} s");

        _stats.Print(_elapsed);

        GD.Print($"  loaded   : columns {_manager.LoadedColumns}, chunks {_manager.LoadedChunks}, "
               + $"mesh nodes {_manager.MeshNodes}");
        GD.Print($"  queues   : {_manager.PendingJobs} jobs, {_manager.PendingResults} results pending");
        if (_clouds is not null) GD.Print($"  clouds   : {_clouds.Summary()}");
        if (_rain is not null) GD.Print($"  rain     : {_rain.Summary()}");

        double uploadsPerSecond = _manager.TotalUploads / _elapsed;
        double cap = VoxelConstants.MeshUploadsPerFrame
                   * (_stats.FlightFrames / Math.Max(_elapsed - WarmupSeconds, 0.001));
        GD.Print($"  uploads  : {_manager.TotalUploads} total, {_manager.TotalEvictions} node evictions, "
               + $"{_manager.TotalUploads - _manager.TotalEvictions} net (should equal mesh nodes)");
        GD.Print($"  budget   : {uploadsPerSecond:F0} uploads/s against a cap of {cap:F0}/s "
               + $"({100.0 * uploadsPerSecond / cap:F0}% of the frame budget used)");
    }
}
