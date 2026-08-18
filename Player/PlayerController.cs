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
/// gravity, jump, mouse-look, walk and sprint, plus the three things that
/// quarter-meter voxels force on top of that.
///
/// <b>Stepping.</b> Terrain at 0.25 m rises in 1–3 voxel risers constantly, and a
/// capsule is stopped dead by anything taller than its radius. Without the step
/// logic below, hillsides read as walls and the phase bar — "walk over hills" —
/// is simply false. This is the "quarter-meter voxels first bite" that PLAN.md
/// warns about, and it bites in movement, not in physics jitter.
///
/// <b>Climbing takes time.</b> A capsule cannot be carried onto a ledge
/// continuously — the only place it can stand is with its center over the ledge,
/// so the step is a move to a computed destination. Making that move instantly is
/// what "it feels like teleporting" is made of: 0.35 m forward and up to 0.67 m
/// up inside one tick, 2.6 times what a tick of sprinting is worth, and on a fine
/// staircase it happens on every tick. So the body walks the step instead, over
/// the two or three ticks it would take to cover that distance anyway.
///
/// <b>View smoothing.</b> What is left of that problem is Godot's floor snapping,
/// which drops the body up to a step height in one tick with no velocity behind
/// it. Movement the velocity cannot account for is handed to the camera as a debt
/// and paid back over the next tenth of a second.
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

    private static readonly Vector3 HeadRest = new(0f, VoxelConstants.PlayerEyeHeightMeters, 0f);

    private ChunkManager _world = null!;
    private Node3D _head = null!;
    private Camera3D _camera = null!;

    private float _yaw;
    private float _pitch;

    private bool _active;
    private bool _submerged;
    private float _coyote;

    // A step in progress: the body walks this line over a few ticks instead of
    // being placed at the far end of it in one.
    private Vector3 _climbFrom;
    private Vector3 _climbTo;
    private float _climbElapsed;
    private float _climbDuration;
    private bool _climbing;

    /// <summary>
    /// How far the camera is still behind the body, in the body's own frame.
    /// Non-zero only in the tenth of a second after the body jumps.
    /// </summary>
    private Vector3 _viewLag;

    private float _spawnX;
    private float _spawnZ;
    private double _spawnWait;

    /// <summary>Set to drive the player from code instead of the keyboard.</summary>
    public PlayerIntent? Scripted { get; set; }

    public Camera3D Camera => _camera;

    /// <summary>False while waiting for terrain to load under the spawn point.</summary>
    public bool Active => _active;

    /// <summary>Whether the capsule's center voxel was water on the latest physics tick.</summary>
    public bool Submerged => _submerged;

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

        _head = new Node3D { Name = "Head", Position = HeadRest };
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

    /// <summary>
    /// Eases the camera back onto the body after the body jumped.
    ///
    /// On render frames rather than physics ticks, because this exists entirely
    /// for the eye: at 144 fps against a 60 Hz tick, smoothing in lockstep with
    /// physics would still deliver the movement in visible 60 Hz jumps.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_viewLag == Vector3.Zero) return;

        // Exponential, so the rate does not depend on the frame rate — but never
        // closing faster than the cap, because an exponential opens at
        // <c>lag / tau</c>, which for a two-voxel step is 6 m/s and is itself the
        // jolt it was added to remove.
        Vector3 eased = _viewLag * Mathf.Exp(-(float)delta / VoxelConstants.ViewSmoothingSeconds);
        Vector3 capped = _viewLag.MoveToward(
            Vector3.Zero, VoxelConstants.ViewCatchupSpeed * (float)delta);

        _viewLag = eased.LengthSquared() > capped.LengthSquared() ? eased : capped;
        if (_viewLag.Length() < 0.001f) _viewLag = Vector3.Zero;

        _head.Position = HeadRest - _viewLag;
    }

    public void MakeCurrent() => _camera.MakeCurrent();

    /// <summary>Points the player along a world-space yaw, in radians.</summary>
    public void SetYaw(float yaw)
    {
        _yaw = yaw;
        Rotation = new Vector3(0f, _yaw, 0f);
    }

    /// <summary>
    /// Aims the view up or down, in radians. Debug tooling only — it exists so an
    /// unattended shot can be pointed at something in the sky, which is otherwise
    /// unphotographable: the sun and moon spend most of their arc above a
    /// horizontally-aimed 21-degree half-FOV.
    /// </summary>
    public void SetPitch(float pitch)
    {
        _pitch = Mathf.Clamp(pitch, -PitchLimit, PitchLimit);
        _head.Rotation = new Vector3(_pitch, 0f, 0f);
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
        _submerged = false;

        Velocity = Vector3.Zero;
        float clearOverhang = VoxelConstants.OverhangBandVoxels * VoxelConstants.VoxelSize;
        GlobalPosition = new Vector3(x, _world.SurfaceHeightMeters(x, z) + clearOverhang + 2f, z);
        _climbing = false;
        ClearViewLag();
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
        ClearViewLag();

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
        bool eyeSubmerged = _world.VoxelAt(_camera.GlobalPosition).IsFluid();
        bool submerged = _world.VoxelAt(
            GlobalPosition + Vector3.Up * (VoxelConstants.PlayerHeightMeters * 0.5f)).IsFluid();
        _submerged = submerged;
        float target = submerged
            ? VoxelConstants.SwimSpeed
            : intent.Sprint ? VoxelConstants.SprintSpeed : VoxelConstants.WalkSpeed;
        FloorSnapLength = submerged ? 0f : VoxelConstants.StepHeightMeters;

        // A step already in progress owns the body until it finishes, which takes
        // about three ticks — unless the player jumps, which has to be allowed to
        // interrupt it. Three ticks is short, but a jump swallowed because you
        // happened to ask for it while stepping over a kerb is not something a
        // player can see the reason for.
        if (_climbing)
        {
            if (!intent.Jump)
            {
                AdvanceClimb(dt);
                return;
            }

            // Jump from wherever the climb had reached rather than completing it
            // first: snapping to the far end is a teleport of most of a step, and
            // the jump itself carries the body clear of the riser it was halfway
            // over.
            _climbing = false;
        }

        // Yaw only: looking at your feet must not slow you down.
        var wish = new Vector3(intent.Strafe, 0f, -intent.Forward);
        if (wish.LengthSquared() > 1f) wish = wish.Normalized();
        wish = wish.Rotated(Vector3.Up, _yaw);

        bool onFloor = IsOnFloor();

        _coyote = submerged
            ? 0f
            : onFloor ? VoxelConstants.CoyoteSeconds : Mathf.Max(0f, _coyote - dt);

        // Steering authority follows the coyote window, not the floor flag.
        // Running over broken ground leaves the floor constantly, and dropping to
        // air control every time makes it feel like skating.
        (float vx, float vz) = PlayerMotion.Accelerate(
            Velocity.X, Velocity.Z, wish.X, wish.Z, target, submerged || _coyote > 0f, dt);

        float vy = Velocity.Y;
        bool jumped = false;

        if (submerged)
        {
            vy = PlayerMotion.SwimVertical(vy, intent.Jump, eyeSubmerged, dt);
        }
        else if (intent.Jump && _coyote > 0f)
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
        // The same low-step probe matters on a lake bed: buoyancy can hold the
        // capsule a few centimeters off the floor, so submerged counts as enough
        // contact to inspect a wall. The full up/forward/down probe still rejects
        // cliffs and gaps exactly as it does on land.
        if (!jumped && (onFloor || submerged)
            && TryFindStep(wish * target * dt, out Vector3 destination))
        {
            BeginClimb(destination, target);
            AdvanceClimb(dt);
            return;
        }

        float yBefore = GlobalPosition.Y;
        MoveAndSlide();

        // Floor snapping is the other thing that moves the body without a velocity
        // behind it: run off a ledge and it yanks the body down as much as a whole
        // step height in one tick. Same treatment as a step — the eye gets it back
        // gradually. Only downward, and only from the floor: a body that stopped
        // short of where its velocity aimed has simply landed, and the camera
        // should land with it.
        float unexplained = GlobalPosition.Y - yBefore - vy * dt;
        if (unexplained < 0f && onFloor) AddViewLag(new Vector3(0f, unexplained, 0f));
    }

    /// <summary>
    /// Finds where the body would have to stand to be up on a low obstacle, or
    /// reports that the obstacle is not a step.
    ///
    /// Godot's <c>move_and_slide</c> has no step handling of its own: it slides
    /// along whatever it hits, and a voxel riser is a vertical wall whose slide
    /// direction is sideways. This is the standard up / forward / down probe, run
    /// against <see cref="PhysicsBody3D.TestMove"/> so nothing moves until all
    /// three answers agree.
    ///
    /// The destination is forward as well as up, and that is not optional: a
    /// capsule's lowest point is directly under its center, so it cannot rest on a
    /// ledge until its center is over one. Lifting straight up instead leaves it
    /// hanging behind the riser's face with nothing beneath it — measured as 43%
    /// of ticks airborne, each ending in a drop.
    ///
    /// The landing check is the other half: without it the player also "steps"
    /// over the lip of a hole, floating across gaps a step wide.
    /// </summary>
    private bool TryFindStep(Vector3 motion, out Vector3 destination)
    {
        destination = default;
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
        Vector3 probe = motion.Normalized() * VoxelConstants.StepAdvanceMeters;

        Transform3D raised = from.Translated(lift);
        if (TestMove(raised, probe)) return false;                  // still blocked: a real wall

        Transform3D advanced = raised.Translated(probe);
        var landing = new KinematicCollision3D();
        if (!TestMove(advanced, -lift, landing)) return false;      // a gap, not a step

        // A face too steep to stand on is something to slide off. In a cubic world
        // this rejects real walls and, thanks to the widened floor angle, accepts
        // the ledge edges that a capsule's rounded bottom actually lands on.
        if (landing.GetNormal().Y < Mathf.Cos(FloorMaxAngle)) return false;

        destination = advanced.Origin
                    + landing.GetTravel()
                    + new Vector3(0f, VoxelConstants.PlayerSafeMargin, 0f);

        return true;
    }

    /// <summary>
    /// Starts walking the body up onto a ledge, at the pace it was already moving.
    ///
    /// <b>This is the difference between climbing and teleporting.</b> Putting the
    /// body straight onto the ledge moves it a third of a meter forward and up to
    /// three voxels up inside one tick — 2.6 times what a tick of sprinting is
    /// worth — and on a fine staircase that happens on <i>every</i> tick. No
    /// amount of camera smoothing survives that: measured, the smoothing saturated
    /// and passed 147 mm per frame straight through to the eye.
    ///
    /// Covering the same line over the few ticks it would take to walk that far
    /// costs nothing and removes the artifact at the source. It also settles the
    /// speed question the honest way — the path up a step is longer than the
    /// ground it covers, so climbing is slightly slower than walking on the flat,
    /// with no bookkeeping needed to stop stairs being a shortcut.
    /// </summary>
    private void BeginClimb(Vector3 destination, float pace)
    {
        _climbFrom = GlobalPosition;
        _climbTo = destination;
        _climbElapsed = 0f;
        _climbDuration = Mathf.Min(
            (destination - _climbFrom).Length() / Mathf.Max(pace, 0.1f),
            VoxelConstants.StepClimbMaxSeconds);
        _climbing = true;

        StepsTaken++;
    }

    /// <summary>
    /// Moves the body along the step, and holds it there: physics is suspended for
    /// the two or three ticks a climb lasts. The probe already proved the whole
    /// path is clear, and letting gravity or floor snapping have an opinion in the
    /// middle of it is what pulls the player back off the ledge.
    /// </summary>
    private void AdvanceClimb(float dt)
    {
        _climbElapsed += dt;

        float t = _climbDuration <= 0f ? 1f : Mathf.Clamp(_climbElapsed / _climbDuration, 0f, 1f);
        Vector3 next = _climbFrom.Lerp(_climbTo, t);

        // Keep the real velocity, so the tick after the climb carries on at speed
        // rather than accelerating from a standstill.
        Velocity = new Vector3(Velocity.X, 0f, Velocity.Z);
        GlobalPosition = next;

        // Mid-climb counts as being on the ground: the player is on a stair, and
        // a jump asked for here should work.
        _coyote = VoxelConstants.CoyoteSeconds;

        if (t >= 1f) _climbing = false;
    }

    /// <summary>
    /// Hands the camera a displacement the body made in one tick, to be given back
    /// over the next tenth of a second.
    ///
    /// Stored in the body's own frame so it can be applied straight to the head,
    /// which rides the body's yaw. Converting once at the moment of the jump is
    /// exact enough: nobody turns far inside 0.1 s.
    /// </summary>
    private void AddViewLag(Vector3 worldDisplacement)
    {
        Vector3 local = GlobalTransform.Basis.Inverse() * worldDisplacement;

        // Capped, so a burst of steps cannot walk the camera away from the body.
        _viewLag = (_viewLag + local).LimitLength(VoxelConstants.ViewLagLimit);
        _head.Position = HeadRest - _viewLag;
    }

    private void ClearViewLag()
    {
        _viewLag = Vector3.Zero;
        _head.Position = HeadRest;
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
