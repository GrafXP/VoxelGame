using Godot;

namespace VoxelGame;

/// <summary>
/// What the player is trying to do this tick, separated from where the wish came
/// from. The keyboard fills it in normally; <see cref="Walkthrough"/> fills it in
/// for an unattended run, which is the only way "walk 480 m over hills without
/// falling through anything" gets measured rather than eyeballed.
/// </summary>
/// <param name="Forward">-1 back to +1 forward.</param>
/// <param name="Strafe">-1 left to +1 right.</param>
public readonly record struct PlayerIntent(float Forward, float Strafe, bool Jump, bool Sprint)
{
    public static readonly PlayerIntent Idle = default;
}

/// <summary>
/// The player (PLAN.md phase 5): a capsule on <see cref="CharacterBody3D"/> with
/// gravity, jump, mouse-look, walk and sprint, plus the two things that quarter-
/// meter voxels force on top of that.
///
/// <b>Stepping.</b> Terrain at 0.25 m rises in 1–2 voxel risers constantly, and a
/// capsule is stopped dead by anything taller than its radius. Without the step
/// logic below, hillsides read as walls and the phase bar — "walk over hills" —
/// is simply false. This is the "quarter-meter voxels first bite" that PLAN.md
/// warns about, and it bites in movement, not in physics jitter.
///
/// <b>Spawn safety.</b> The world exists as noise long before it exists as
/// geometry, so the player waits until the chunk under the spawn point actually
/// carries a collision body, then rides a real raycast down onto it. Skipping
/// that means falling through the world on every single launch.
///
/// The node builds its own capsule, head and camera from
/// <see cref="VoxelConstants"/> rather than coming from a scene file, so the body
/// dimensions have exactly one definition.
/// </summary>
public partial class PlayerController : CharacterBody3D
{
    private const float PitchLimit = Mathf.Pi / 2f - 0.01f;

    /// <summary>Named actions, declared in <c>project.godot</c> under <c>[input]</c>.</summary>
    private static readonly string[] RequiredActions =
    [
        "move_forward", "move_back", "move_left", "move_right", "jump", "sprint",
    ];

    private ChunkManager _world = null!;
    private Node3D _head = null!;
    private Camera3D _camera = null!;

    private float _yaw;
    private float _pitch;

    private bool _active;
    private float _coyote;
    private float _stepDebt;
    private float _spawnX;
    private float _spawnZ;
    private double _spawnWait;

    /// <summary>Set to drive the player from code instead of the keyboard.</summary>
    public PlayerIntent? Scripted { get; set; }

    public Camera3D Camera => _camera;

    /// <summary>False while waiting for terrain to load under the spawn point.</summary>
    public bool Active => _active;

    /// <summary>Feet height in meters — the body origin sits at the soles.</summary>
    public float FeetY => GlobalPosition.Y;

    /// <summary>Ticks where something was in the way of the next step of movement.</summary>
    public long BlockedTicks { get; private set; }

    /// <summary>Ticks where the obstacle turned out to be low enough to walk up.</summary>
    public long StepsTaken { get; private set; }

    /// <summary>Jumps that actually left the ground, as opposed to being asked for.</summary>
    public long JumpsMade { get; private set; }


    public void Bind(ChunkManager world) => _world = world;

    public override void _Ready()
    {
        AddChild(new CollisionShape3D
        {
            Name = "Capsule",
            Shape = new CapsuleShape3D
            {
                Height = VoxelConstants.PlayerHeightMeters,
                Radius = VoxelConstants.PlayerRadiusMeters,
            },
            // Godot centers a capsule on its own origin; the body origin is the
            // feet, because every other number in phase 5 — spawn height, step
            // height, eye height, the ground the walk test measures against — is
            // measured up from the floor.
            Position = new Vector3(0f, VoxelConstants.PlayerHeightMeters * 0.5f, 0f),
        });

        _head = new Node3D
        {
            Name = "Head",
            Position = new Vector3(0f, VoxelConstants.PlayerEyeHeightMeters, 0f),
        };
        AddChild(_head);

        _camera = new Camera3D { Name = "Eyes", Far = 512f };
        _head.AddChild(_camera);

        SafeMargin = VoxelConstants.PlayerSafeMargin;
        FloorMaxAngle = Mathf.DegToRad(VoxelConstants.PlayerFloorMaxAngleDegrees);

        // Snapping as far as a step is what keeps walking *down* stairs a walk
        // rather than a series of small falls.
        FloorSnapLength = VoxelConstants.StepHeightMeters;

        VerifyActions();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!_camera.Current) return;
        if (MouseCapture.HandleEvent(@event)) return;

        if (@event is not InputEventMouseMotion motion || !MouseCapture.Captured) return;

        _yaw -= motion.Relative.X * VoxelConstants.MouseSensitivity;
        _pitch = Mathf.Clamp(
            _pitch - motion.Relative.Y * VoxelConstants.MouseSensitivity, -PitchLimit, PitchLimit);

        // Yaw turns the body, pitch only the head: a capsule that pitches would
        // drag its collider through the floor when you look down.
        Rotation = new Vector3(0f, _yaw, 0f);
        _head.Rotation = new Vector3(_pitch, 0f, 0f);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_active)
        {
            UpdateSpawn(delta);
            return;
        }

        Move(Scripted ?? ReadInput(), (float)delta);
    }

    public void MakeCurrent() => _camera.MakeCurrent();

    /// <summary>Points the player along a world-space yaw, in radians.</summary>
    public void SetYaw(float yaw)
    {
        _yaw = yaw;
        Rotation = new Vector3(0f, _yaw, 0f);
    }

    // ---- Spawning ----

    /// <summary>
    /// Parks the player above the given column and starts waiting for the ground
    /// to exist. Physics stays off until it does.
    /// </summary>
    public void RequestSpawn(float x, float z)
    {
        _spawnX = x;
        _spawnZ = z;
        _spawnWait = 0.0;
        _active = false;

        Velocity = Vector3.Zero;
        GlobalPosition = new Vector3(x, _world.SurfaceHeightMeters(x, z) + 2f, z);
    }

    private void UpdateSpawn(double delta)
    {
        _spawnWait += delta;

        bool ready = _world.CollisionReadyAt(_spawnX, _spawnZ);
        if (!ready && _spawnWait < VoxelConstants.SpawnTimeoutSeconds) return;

        float ground = _world.SurfaceHeightMeters(_spawnX, _spawnZ);
        float feet = ground;
        string how = "generator height";

        if (ready)
        {
            // Ride a real ray down onto real geometry. The generator's height is
            // the right answer for where to *start* the ray and the wrong answer
            // to trust on its own — it knows nothing about what has been meshed.
            var query = PhysicsRayQueryParameters3D.Create(
                new Vector3(_spawnX, ground + 8f, _spawnZ),
                new Vector3(_spawnX, ground - 8f, _spawnZ));
            query.Exclude = new Godot.Collections.Array<Rid> { GetRid() };

            Godot.Collections.Dictionary hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
            if (hit.Count > 0)
            {
                feet = ((Vector3)hit["position"]).Y;
                how = "raycast";
            }
            else
            {
                GD.PushWarning("Spawn ray hit nothing despite a collider being present.");
            }
        }
        else
        {
            GD.PushWarning($"Terrain never loaded under the spawn point in "
                         + $"{VoxelConstants.SpawnTimeoutSeconds:F0} s; spawning on the generator's height.");
        }

        GlobalPosition = new Vector3(_spawnX, feet + VoxelConstants.SpawnClearanceMeters, _spawnZ);
        Velocity = Vector3.Zero;
        _active = true;

        GD.Print($"  Player  : spawned at ({_spawnX:F1}, {feet:F2}, {_spawnZ:F1}) by {how}, "
               + $"{_spawnWait:F2} s after asking");
    }

    // ---- Movement ----

    private PlayerIntent ReadInput()
    {
        // Releasing the mouse is the closest thing to a pause this build has, so
        // it stops the player rather than letting them walk off a cliff unattended.
        if (!MouseCapture.Captured) return PlayerIntent.Idle;

        return new PlayerIntent(
            Input.GetActionStrength("move_forward") - Input.GetActionStrength("move_back"),
            Input.GetActionStrength("move_right") - Input.GetActionStrength("move_left"),
            Input.IsActionPressed("jump"),
            Input.IsActionPressed("sprint"));
    }

    private void Move(PlayerIntent intent, float dt)
    {
        // Yaw only: looking at your feet must not slow you down.
        var wish = new Vector3(intent.Strafe, 0f, -intent.Forward);
        if (wish.LengthSquared() > 1f) wish = wish.Normalized();
        wish = wish.Rotated(Vector3.Up, _yaw);

        bool onFloor = IsOnFloor();
        float target = intent.Sprint ? VoxelConstants.SprintSpeed : VoxelConstants.WalkSpeed;

        // Walk slower until the ground a step covered for free has been paid back,
        // so climbing stairs cannot outrun walking on the flat.
        if (_stepDebt > 0f)
        {
            target *= 1f - VoxelConstants.StepDebtRepayFraction;
            _stepDebt = Mathf.Max(0f, _stepDebt - target * dt);
        }

        (float vx, float vz) = PlayerMotion.Accelerate(
            Velocity.X, Velocity.Z, wish.X, wish.Z, target, onFloor, dt);

        _coyote = onFloor ? VoxelConstants.CoyoteSeconds : Mathf.Max(0f, _coyote - dt);

        float vy = Velocity.Y;
        bool jumped = false;

        if (intent.Jump && _coyote > 0f)
        {
            vy = PlayerMotion.JumpVelocity(VoxelConstants.PlayerGravity, VoxelConstants.JumpHeightMeters);
            jumped = true;
            _coyote = 0f;
            JumpsMade++;
        }
        else if (onFloor)
        {
            // Keep the accumulated fall from surviving the landing; floor snapping
            // holds contact from here.
            if (vy < 0f) vy = 0f;
        }
        else
        {
            vy = Mathf.Max(vy - VoxelConstants.PlayerGravity * dt, -VoxelConstants.TerminalVelocity);
        }

        Velocity = new Vector3(vx, vy, vz);

        // Probe with the motion the player is *asking* for, not the motion they
        // have. Walking into a wall, move_and_slide zeroes the velocity every
        // tick, so velocity-derived motion shrinks below the collision margin and
        // the obstacle stops registering at all — the player accelerates from rest
        // into the same wall forever. Measured as a dead stop lasting a full
        // second on a staircase every walker should have climbed.
        if (!jumped && onFloor && TryStepUp(wish * target * dt))
        {
            // The step already carried the body forward, further than this tick's
            // allowance. Spending the allowance again on top of it is what turns
            // a staircase into a speed boost, so the horizontal velocity sits out
            // one call and is put straight back for the next tick.
            _stepDebt += VoxelConstants.StepAdvanceMeters - target * dt;

            Velocity = new Vector3(0f, vy, 0f);
            MoveAndSlide();
            Velocity = new Vector3(vx, Velocity.Y, vz);
            return;
        }

        MoveAndSlide();
    }

    /// <summary>
    /// Walks the body up onto a low obstacle, if that is what is in the way.
    ///
    /// Godot's <c>move_and_slide</c> has no step handling of its own: it slides
    /// along whatever it hits, and a voxel riser is a vertical wall whose slide
    /// direction is sideways. This is the standard up / forward / down probe, run
    /// against <see cref="PhysicsBody3D.TestMove"/> so nothing moves until all
    /// three answers agree.
    ///
    /// <b>The body is placed on the ledge, not merely lifted over it.</b> Lifting
    /// alone leaves the capsule's center still behind the riser's face with
    /// nothing beneath it, so Godot reports no floor, the snap-back sweep hits the
    /// vertical face and rejects it as too steep, and the player falls again —
    /// measured as a 0.44 m hop and a 0.13 s fall for every 0.25 m step. A capsule
    /// simply cannot stand on a ledge until its center is over it.
    ///
    /// The landing check is the other half: without it the player also "steps"
    /// over the lip of a hole, floating across gaps a step wide.
    /// </summary>
    private bool TryStepUp(Vector3 motion)
    {
        if (motion.LengthSquared() <= 0f) return false;

        Transform3D from = GlobalTransform;
        if (!TestMove(from, motion)) return false;                  // nothing in the way

        BlockedTicks++;

        var lift = new Vector3(0f, VoxelConstants.StepHeightMeters, 0f);
        if (TestMove(from, lift)) return false;                     // no headroom to rise into

        // Reach past the obstacle's face by the body's own radius, not by the
        // frame's motion. A capsule's lowest point is directly under its center,
        // so descending from anywhere short of that comes back down onto the face
        // it just cleared and reports a wall.
        Vector3 probe = motion.Normalized()
                      * (VoxelConstants.PlayerRadiusMeters + VoxelConstants.StepProbeSkinMeters);

        Transform3D raised = from.Translated(lift);
        if (TestMove(raised, probe)) return false;                  // still blocked: a real wall

        Transform3D advanced = raised.Translated(probe);
        var landing = new KinematicCollision3D();
        if (!TestMove(advanced, -lift, landing)) return false;      // a gap, not a step

        // A face too steep to stand on is something to slide off. In a cubic world
        // this rejects real walls and, thanks to the widened floor angle, accepts
        // the ledge edges that a capsule's rounded bottom actually lands on.
        if (landing.GetNormal().Y < Mathf.Cos(FloorMaxAngle)) return false;

        GlobalPosition = advanced.Origin
                       + landing.GetTravel()
                       + new Vector3(0f, VoxelConstants.PlayerSafeMargin, 0f);

        StepsTaken++;
        return true;
    }

    private static void VerifyActions()
    {
        foreach (string action in RequiredActions)
        {
            if (!InputMap.HasAction(action))
            {
                GD.PushError($"Input action '{action}' is missing from project.godot; "
                           + "the player will not respond to that key.");
            }
        }
    }
}
