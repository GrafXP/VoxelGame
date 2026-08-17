using System;
using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Debug harness for the phase 4 bar: "fly in a straight line for a minute over
/// generating terrain with no stalls and flat memory."
///
/// Run with <c>-- --fly &lt;seconds&gt;</c> and it flies the camera at a constant
/// speed and a constant height above the ground, records every frame time, samples
/// managed memory as it goes, prints the distribution and quits.
///
/// It exists because "no stalls" is not something you can see. A single 200 ms
/// hitch every few seconds is glaring in motion and completely invisible in a
/// screenshot or an average frame rate — it has to be read off a percentile.
/// </summary>
public partial class Flythrough : Node
{
    private const string Flag = "--fly";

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

    /// <summary>A frame over this is a stall the player would feel as a hitch.</summary>
    private const double StallMs = 33.4;

    /// <summary>
    /// One second's memory reading. Managed bytes alone would be misleading: an
    /// <see cref="ArrayMesh"/>'s buffers are native, so a leak of mesh resources
    /// barely moves the GC heap and moves the working set a lot.
    /// </summary>
    private readonly record struct MemorySample(double Time, long Managed, long Resident);

    private readonly List<double> _warmupFrames = [];
    private readonly List<double> _flightFrames = [];
    private readonly List<MemorySample> _memorySamples = [];

    private ChunkManager _manager = null!;
    private Camera3D _camera = null!;
    private Vector3 _origin;
    private double _duration;
    private double _elapsed;
    private double _nextMemorySample;

    /// <summary>True when <c>--fly &lt;seconds&gt;</c> was passed after a bare <c>--</c>.</summary>
    public static bool Requested(out float seconds)
    {
        string[] args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == Flag && float.TryParse(args[i + 1], out seconds))
            {
                return true;
            }
        }

        seconds = 0f;
        return false;
    }

    public static void InstallIfRequested(Node parent, ChunkManager manager)
    {
        if (Requested(out float seconds))
        {
            parent.AddChild(new Flythrough { _manager = manager, _duration = seconds });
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

        // The very first frame carries scene setup and the whole initial column
        // request, so it says nothing about streaming.
        if (_elapsed > delta)
        {
            (_elapsed <= WarmupSeconds ? _warmupFrames : _flightFrames).Add(delta * 1000.0);
        }

        if (_elapsed >= _nextMemorySample)
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            _memorySamples.Add(new MemorySample(_elapsed, GC.GetTotalMemory(false), self.WorkingSet64));
            _nextMemorySample += 1.0;
        }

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

        PrintFrames("warmup", _warmupFrames);
        PrintFrames("flight", _flightFrames);

        PrintMemory("managed", static s => s.Managed);
        PrintMemory("resident", static s => s.Resident);

        GD.Print($"  loaded   : columns {_manager.LoadedColumns}, chunks {_manager.LoadedChunks}, "
               + $"mesh nodes {_manager.MeshNodes}");
        GD.Print($"  queues   : {_manager.PendingJobs} jobs, {_manager.PendingResults} results pending");

        double uploadsPerSecond = _manager.TotalUploads / _elapsed;
        double cap = VoxelConstants.MeshUploadsPerFrame * (_flightFrames.Count / Math.Max(_elapsed - WarmupSeconds, 0.001));
        GD.Print($"  uploads  : {_manager.TotalUploads} total, {_manager.TotalEvictions} node evictions, "
               + $"{_manager.TotalUploads - _manager.TotalEvictions} net (should equal mesh nodes)");
        GD.Print($"  budget   : {uploadsPerSecond:F0} uploads/s against a cap of {cap:F0}/s "
               + $"({100.0 * uploadsPerSecond / cap:F0}% of the frame budget used)");
    }

    private static void PrintFrames(string label, List<double> frames)
    {
        if (frames.Count == 0)
        {
            GD.Print($"  {label,-8} : no frames");
            return;
        }

        var sorted = new List<double>(frames);
        sorted.Sort();

        int stalls = 0;
        double total = 0;
        foreach (double ms in frames)
        {
            if (ms > StallMs) stalls++;
            total += ms;
        }

        GD.Print($"  {label,-8} : {frames.Count} frames, {frames.Count / (total / 1000.0):F0} fps avg | "
               + $"p50 {Percentile(sorted, 0.50):F1} ms, p95 {Percentile(sorted, 0.95):F1} ms, "
               + $"p99 {Percentile(sorted, 0.99):F1} ms, max {sorted[^1]:F1} ms | "
               + $"{stalls} over {StallMs:F0} ms ({100.0 * stalls / frames.Count:F2}%)");
    }

    /// <summary>
    /// The flat-memory verdict. Compares the median of the first half of the
    /// flight against the median of the second half, which is the question that
    /// actually matters — first-versus-last would mostly measure the cold start,
    /// and min-versus-max would mostly measure where the GC happened to be.
    /// </summary>
    private void PrintMemory(string label, Func<MemorySample, long> select)
    {
        var flight = new List<long>();
        foreach (MemorySample sample in _memorySamples)
        {
            if (sample.Time > WarmupSeconds) flight.Add(select(sample));
        }

        if (flight.Count < 4)
        {
            GD.Print($"  {label,-8} : too few samples for a trend");
            return;
        }

        int half = flight.Count / 2;
        double early = Median(flight.GetRange(0, half));
        double late = Median(flight.GetRange(half, flight.Count - half));
        double minutes = (_elapsed - WarmupSeconds) / 60.0;

        GD.Print($"  {label,-8} : {Mb(early):F1} MB -> {Mb(late):F1} MB over the flight, "
               + $"drift {Mb(late - early):+0.0;-0.0;0.0} MB "
               + $"({Mb((late - early) / minutes):+0.0;-0.0;0.0} MB/min)");
    }

    private static double Median(List<long> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    private static double Percentile(List<double> sorted, double fraction)
    {
        int index = (int)(fraction * (sorted.Count - 1));
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    private static double Mb(double bytes) => bytes / (1024.0 * 1024.0);
}
