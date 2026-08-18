using System;
using System.Collections.Generic;
using Godot;

namespace VoxelGame;

/// <summary>
/// Debug harness for the phase 5 bar: "walk over hills, jump, and never fall
/// through a chunk boundary."
///
/// Run with <c>-- --walk &lt;seconds&gt;</c>. It sprints the player in a straight
/// line over generating terrain, jumping periodically, and reports the things that
/// are invisible from a screenshot:
///
/// <list type="bullet">
/// <item><b>Sinking.</b> Feet against the first loaded solid voxel below them,
/// every tick. The capsule's lowest point is directly under its center, so a
/// sustained positive gap is the player inside the generated world.</item>
/// <item><b>Getting stuck.</b> Distance per second. Quarter-meter terrain steps
/// constantly, and a capsule that cannot climb one turns a hillside into a wall
/// without ever looking wrong in a still frame.</item>
/// <item><b>Footing.</b> Time spent off the floor. Jitter across trimesh seams
/// (PLAN.md section 8) reads here as a body that keeps losing contact with ground
/// it is standing still on.</item>
/// </list>
/// </summary>
public partial class Walkthrough : Node
{
    private const double WarmupSeconds = 3.0;

    /// <summary>Jump often enough to land a few dozen times in a minute.</summary>
    private const double JumpIntervalSeconds = 4.0;

    /// <summary>Half a voxel below the surface is a sink worth calling out.</summary>
    private const float SinkLimit = VoxelConstants.VoxelSize * 0.5f;

    /// <summary>A second slower than this counts as being stuck on something.</summary>
    private const float StuckMetersPerSecond = VoxelConstants.SprintSpeed * 0.25f;

    private readonly RunStats _stats = new(WarmupSeconds);
    private readonly List<double> _secondBuckets = [];

    private ChunkManager _manager = null!;
    private PlayerController _player = null!;
    private double _duration;
    private double _elapsed;

    // Everything below is measured from the moment the player actually spawns.
    private double _walked;
    private double _spawnSeconds;
    private double _nextJump = JumpIntervalSeconds;
    private double _bucketEnds = 1.0;
    private double _bucketDistance;

    private Vector3 _start;
    private Vector3 _previous;
    private bool _started;

    private double _pathLength;
    private double _idealDistance;
    private long _ticks;
    private long _onFloorTicks;
    private long _submergedTicks;
    private int _jumps;

    private float _worstSink;
    private long _sunkTicks;
    private float _lowestFeet = float.MaxValue;
    private float _minGround = float.MaxValue;
    private float _maxGround = float.MinValue;
    private float _climb;
    private float _lastGround;

    private double _airborneSince = -1.0;
    private double _longestAirtime;
    private int _airborneEpisodes;

    private readonly List<float> _eyeWalking = [];
    private readonly List<float> _eyeAirborne = [];
    private float _lastEyeY = float.MinValue;
    private double _worstTickStep;
    private float _worstTickRise;

    private Vector3 _stallAt;
    private double _stallSecond;
    private double _worstBucket = double.MaxValue;
    private bool _stalled;

    /// <summary>True when <c>--walk &lt;seconds&gt;</c> was passed after a bare <c>--</c>.</summary>
    public static bool Requested(out float seconds) =>
        CommandLine.TryGetFloat(CommandLine.WalkFlag, out seconds);

    public static void InstallIfRequested(Node parent, ChunkManager manager, PlayerController? player)
    {
        if (!Requested(out float seconds)) return;

        if (player is null)
        {
            GD.PushError("--walk needs a player; it cannot be combined with --freecam.");
            return;
        }

        parent.AddChild(new Walkthrough { _manager = manager, _player = player, _duration = seconds });
    }

    public override void _Ready() =>
        GD.Print($"  WALK    : {_duration:F0} s sprinting at {VoxelConstants.SprintSpeed} m/s, "
               + $"jumping every {JumpIntervalSeconds:F0} s");

    public override void _Process(double delta)
    {
        _elapsed += delta;
        _stats.Sample(_elapsed, delta);
        TrackEye();

        if (_elapsed < _duration) return;

        Report();
        GetTree().Quit();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_player.Active)
        {
            // Still waiting for terrain under the spawn point. That wait is the
            // feature, so it is timed rather than hidden.
            _spawnSeconds = _elapsed;
            return;
        }

        Vector3 position = _player.GlobalPosition;

        if (!_started)
        {
            _started = true;
            _start = position;
            _previous = position;
            _lastGround = GroundBelow(position);

            // Face +X, matching the flythrough's heading so the two tools cross
            // the same terrain.
            _player.SetYaw(-Mathf.Pi / 2f);
        }

        _walked += delta;
        Drive();
        Measure(position, delta);

        _previous = position;
    }

    /// <summary>
    /// What the eye actually sees, sampled per rendered frame rather than per
    /// physics tick.
    ///
    /// The body is allowed to move in discrete jumps — that is how a capsule gets
    /// onto a ledge at all. What must not jump is the camera, and the two are not
    /// the same measurement: a 0.25 m body step is a 0.25 m camera jump only if
    /// nothing smooths it. Climbing a hill at a metre a second should read as
    /// about 7 mm per frame at 144 fps.
    /// </summary>
    private void TrackEye()
    {
        if (!_started) return;

        float y = _player.Camera.GlobalPosition.Y;

        if (_lastEyeY > float.MinValue)
        {
            // Split by footing. Airborne frames legitimately move the eye a long
            // way — a jump leaves at 7.6 m/s, and at 60 Hz physics against a 144
            // fps display that arrives as 126 mm every second or third frame.
            // What must be smooth is the ground: walking is where a jolt has no
            // physical excuse and reads as the world snapping.
            (_player.IsOnFloor() ? _eyeWalking : _eyeAirborne).Add(MathF.Abs(y - _lastEyeY));
        }

        _lastEyeY = y;
    }

    /// <summary>Hold sprint forward, and jump on a timer.</summary>
    private void Drive()
    {
        bool jump = _walked >= _nextJump;
        if (jump)
        {
            _nextJump += JumpIntervalSeconds;
            _jumps++;
        }

        _player.Scripted = new PlayerIntent(1f, 0f, jump, Sprint: true);
    }

    private void Measure(Vector3 position, double delta)
    {
        _ticks++;
        _idealDistance += (_player.Submerged
            ? VoxelConstants.SwimSpeed
            : VoxelConstants.SprintSpeed) * delta;
        if (_player.Submerged) _submergedTicks++;

        float ground = GroundBelow(position);
        float sink = ground - position.Y;

        if (sink > _worstSink) _worstSink = sink;
        if (sink > SinkLimit) _sunkTicks++;
        if (position.Y < _lowestFeet) _lowestFeet = position.Y;

        if (ground < _minGround) _minGround = ground;
        if (ground > _maxGround) _maxGround = ground;
        _climb += MathF.Max(ground - _lastGround, 0f);
        _lastGround = ground;

        if (_player.IsOnFloor())
        {
            _onFloorTicks++;
            if (_airborneSince >= 0.0)
            {
                _longestAirtime = Math.Max(_longestAirtime, _walked - _airborneSince);
                _airborneSince = -1.0;
            }
        }
        else if (_airborneSince < 0.0)
        {
            _airborneSince = _walked;
            _airborneEpisodes++;
        }

        double step = new Vector2(position.X - _previous.X, position.Z - _previous.Z).Length();
        _pathLength += step;
        _bucketDistance += step;

        // How far the body moved in a single tick, against what one tick of
        // sprinting is worth. This is the number that says "teleport": smooth
        // motion sits at the nominal step, and anything well above it is a jump
        // the eye reads as the world snapping.
        if (step > _worstTickStep) _worstTickStep = step;
        float rise = position.Y - _previous.Y;
        if (rise > _worstTickRise) _worstTickRise = rise;

        while (_walked >= _bucketEnds)
        {
            if (_bucketDistance < _worstBucket)
            {
                _worstBucket = _bucketDistance;
                _stallAt = position;
                _stallSecond = _bucketEnds;
                _stalled = true;
            }

            _secondBuckets.Add(_bucketDistance);
            _bucketDistance = 0.0;
            _bucketEnds += 1.0;
        }
    }

    private void Report()
    {
        GD.Print("");
        GD.Print("=== walkthrough ===");
        GD.Print($"  drive    : forward for {_walked:F1} s at land {VoxelConstants.SprintSpeed} "
               + $"/ water {VoxelConstants.SwimSpeed} m/s, "
               + $"{_jumps} jumps, {_ticks} physics ticks");

        if (!_started)
        {
            GD.Print("  spawn    : the player never spawned — no terrain under the spawn point.");
            _stats.Print(_elapsed);
            return;
        }

        double ideal = _idealDistance;
        Vector3 end = _player.GlobalPosition;
        double displacement = new Vector2(end.X - _start.X, end.Z - _start.Z).Length();

        GD.Print($"  spawn    : ready after {_spawnSeconds:F2} s, feet at {_start.Y:F2} m");
        GD.Print($"  path     : {_pathLength:F0} m walked of {ideal:F0} m at full speed "
               + $"({100.0 * _pathLength / Math.Max(ideal, 0.001):F0}%), {displacement:F0} m net");
        GD.Print($"  terrain  : ground {_minGround:F1} m to {_maxGround:F1} m, {_climb:F0} m climbed");

        PrintProgress();

        GD.Print($"  ground   : worst sink {_worstSink:F3} m below the surface, "
               + $"{_sunkTicks} ticks past {SinkLimit:F3} m, lowest feet {_lowestFeet:F2} m");
        GD.Print($"  footing  : on floor {100.0 * _onFloorTicks / Math.Max(_ticks, 1):F1}% of ticks, "
               + $"{_airborneEpisodes} airborne episodes, longest {_longestAirtime:F2} s");
        GD.Print($"  water    : submerged {100.0 * _submergedTicks / Math.Max(_ticks, 1):F1}% of ticks");
        PrintSmoothness();

        GD.Print($"  jumps/up : {_jumps} inputs, {_player.JumpsMade} ground jumps; "
               + "underwater inputs swim upward instead");

        _stats.Print(_elapsed);

        GD.Print($"  loaded   : columns {_manager.LoadedColumns}, chunks {_manager.LoadedChunks}, "
               + $"chunk renders {_manager.MeshNodes}, mesh instances {_manager.MeshInstances}");
        GD.Print($"  quads    : {_manager.OpaqueQuads} opaque, {_manager.FluidQuads} water, "
               + $"{_manager.FoliageQuads} foliage");
        GD.Print($"  collide  : {_manager.Colliders} bodies live, {_manager.TotalColliderBuilds} built, "
               + $"{_manager.TotalColliderFrees} freed, {_manager.PendingColliders} pending");
        GD.Print($"  shapes   : {_manager.TotalColliderMs:F0} ms of shape building total, "
               + $"{_manager.TotalColliderMs / Math.Max(_manager.TotalColliderBuilds, 1):F2} ms mean, "
               + $"{_manager.WorstColliderMs:F1} ms worst");
    }

    /// <summary>
    /// The "does it feel like teleporting" verdict: the largest single jump the
    /// body and then the camera made, against what one tick or one frame of
    /// movement is actually worth.
    /// </summary>
    private void PrintSmoothness()
    {
        double tick = VoxelConstants.SprintSpeed / 60.0;
        GD.Print($"  body     : worst tick moved {_worstTickStep:F3} m "
               + $"({_worstTickStep / tick:F1}x the {tick:F3} m a tick is worth), "
               + $"rose {_worstTickRise:F3} m");

        PrintEye("walking", _eyeWalking);
        PrintEye("airborne", _eyeAirborne);
    }

    private static void PrintEye(string label, List<float> steps)
    {
        if (steps.Count < 10)
        {
            GD.Print($"  eye {label,-9}: too few frames");
            return;
        }

        steps.Sort();
        GD.Print($"  eye {label,-9}: per frame p50 {steps[steps.Count / 2] * 1000f:F1} mm, "
               + $"p99 {steps[(int)(steps.Count * 0.99)] * 1000f:F1} mm, "
               + $"max {steps[^1] * 1000f:F0} mm over {steps.Count} frames");
    }

    /// <summary>
    /// Per-second distance. The mean hides a stall — ten seconds at full speed and
    /// one second stuck against a step averages out to something respectable.
    /// </summary>
    private void PrintProgress()
    {
        if (_secondBuckets.Count == 0)
        {
            GD.Print("  progress : too short to bucket");
            return;
        }

        double slowest = double.MaxValue;
        int stuck = 0;
        foreach (double metres in _secondBuckets)
        {
            slowest = Math.Min(slowest, metres);
            if (metres < StuckMetersPerSecond) stuck++;
        }

        GD.Print($"  progress : slowest second {slowest:F1} m, "
               + $"{stuck} of {_secondBuckets.Count} seconds under {StuckMetersPerSecond:F1} m");

        GD.Print($"  steps    : {_player.StepsTaken} steps climbed, "
               + $"{_player.BlockedTicks} ticks blocked ({100.0 * _player.BlockedTicks / Math.Max(_ticks, 1):F1}%)");

        if (!_stalled) return;

        // What the player was standing in front of. A profile of the ground ahead
        // says in one line whether a stall was terrain nobody could climb or a
        // step that should have been walked up.
        var profile = new System.Text.StringBuilder();
        for (float ahead = 0f; ahead <= 2.0f; ahead += 0.25f)
        {
            float x = _stallAt.X + ahead;
            float scanFrom = _stallAt.Y + VoxelConstants.StepHeightMeters + VoxelConstants.VoxelSize;
            float ground = _manager.TryGroundBelow(x, scanFrom, _stallAt.Z, out float actual)
                ? actual
                : _manager.SurfaceHeightMeters(x, _stallAt.Z);
            profile.Append($" {ground - _stallAt.Y:+0.00;-0.00;0.00}");
        }

        GD.Print($"  stall    : worst second ended at t={_stallSecond:F0} s, "
               + $"({_stallAt.X:F1}, {_stallAt.Y:F2}, {_stallAt.Z:F1}); ground ahead over 2 m:{profile}");
    }

    private float GroundBelow(Vector3 feet) =>
        _manager.TryGroundBelow(
            feet.X,
            feet.Y + VoxelConstants.VoxelSize,
            feet.Z,
            out float actual)
            ? actual
            : _manager.SurfaceHeightMeters(feet.X, feet.Z);
}
