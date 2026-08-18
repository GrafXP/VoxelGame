using System;
using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Frame-time and memory bookkeeping shared by the unattended run tools
/// (<see cref="Flythrough"/>, <see cref="Walkthrough"/>).
///
/// It exists because "no stalls" and "flat memory" are not things you can see. A
/// single 200 ms hitch every few seconds is glaring in motion and completely
/// invisible in an average frame rate — it has to be read off a percentile.
/// </summary>
public sealed class RunStats(double warmupSeconds)
{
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

    private readonly int _gen0 = GC.CollectionCount(0);
    private readonly int _gen1 = GC.CollectionCount(1);
    private readonly int _gen2 = GC.CollectionCount(2);

    private double _nextMemorySample;

    /// <summary>Frames recorded after the warmup window closed.</summary>
    public int FlightFrames => _flightFrames.Count;

    /// <summary>Records one rendered frame. Call once per <c>_Process</c>.</summary>
    public void Sample(double elapsed, double delta)
    {
        // The very first frame carries scene setup and the whole initial column
        // request, so it says nothing about steady state.
        if (elapsed > delta)
        {
            (elapsed <= warmupSeconds ? _warmupFrames : _flightFrames).Add(delta * 1000.0);
        }

        if (elapsed < _nextMemorySample) return;

        using var self = System.Diagnostics.Process.GetCurrentProcess();
        _memorySamples.Add(new MemorySample(elapsed, GC.GetTotalMemory(false), self.WorkingSet64));
        _nextMemorySample += 1.0;
    }

    public void Print(double elapsed)
    {
        PrintFrames("warmup", _warmupFrames);
        PrintFrames("flight", _flightFrames);
        PrintMemory("managed", elapsed, static s => s.Managed);
        PrintMemory("resident", elapsed, static s => s.Resident);

        // Generation 2 is the one that matters: it is the collection that can stop
        // the frame, and the only one a large-object allocation triggers. A frame
        // spike with no gen-2 collection behind it is not the GC's fault.
        GD.Print($"  gc       : gen0 {GC.CollectionCount(0) - _gen0}, "
               + $"gen1 {GC.CollectionCount(1) - _gen1}, gen2 {GC.CollectionCount(2) - _gen2}");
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
    /// The flat-memory verdict. Compares the median of the first half of the run
    /// against the median of the second half, which is the question that actually
    /// matters — first-versus-last would mostly measure the cold start, and
    /// min-versus-max would mostly measure where the GC happened to be.
    /// </summary>
    private void PrintMemory(string label, double elapsed, Func<MemorySample, long> select)
    {
        var flight = new List<long>();
        foreach (MemorySample sample in _memorySamples)
        {
            if (sample.Time > warmupSeconds) flight.Add(select(sample));
        }

        if (flight.Count < 4)
        {
            GD.Print($"  {label,-8} : too few samples for a trend");
            return;
        }

        int half = flight.Count / 2;
        double early = Median(flight.GetRange(0, half));
        double late = Median(flight.GetRange(half, flight.Count - half));
        double minutes = (elapsed - warmupSeconds) / 60.0;

        GD.Print($"  {label,-8} : {Mb(early):F1} MB -> {Mb(late):F1} MB over the run, "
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
