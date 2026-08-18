using System;

namespace VoxelGame;

/// <summary>
/// Every tunable number in the project (PLAN.md section 3). Nothing here may be
/// hardcoded anywhere else — <see cref="VoxelSize"/> and
/// <see cref="ViewDistanceChunks"/> get swept against frame time, and that
/// experiment has to stay a one-line change.
/// </summary>
public static class VoxelConstants
{
    /// <summary>Edge length of one LOD0 voxel, in meters.</summary>
    public const float VoxelSize = 0.25f;

    /// <summary>
    /// Voxels per chunk axis — a 32 m³ of voxels, an 8 m cube, 32 KB raw.
    /// Deliberately not assumed to be a power of two anywhere: the risk register
    /// (PLAN.md section 8) lists raising this to 48 as a live response to draw
    /// call pressure, which would silently break any shift-based coordinate math.
    /// </summary>
    public const int ChunkSize = 32;

    /// <summary>Vertical world extent in chunks — 512 voxels, 128 m.</summary>
    public const int WorldHeightChunks = 16;

    /// <summary>LOD0 load radius in chunks — 64 m.</summary>
    public const int ViewDistanceChunks = 8;

    /// <summary>
    /// Hard cap on mesh uploads per frame. The anti-stutter dial (PLAN.md section 4).
    ///
    /// Measured at phase 4: a straight-line flight uses only ~17% of this, because
    /// the pipeline is generation-bound rather than upload-bound at radius 8 with a
    /// ten-thread pool. Removing the cap entirely costs ~11 ms on the worst warmup
    /// frame and almost nothing in steady flight — so it is cheap insurance today
    /// and will matter more when LOD (section 6) multiplies the chunk count.
    /// </summary>
    public const int MeshUploadsPerFrame = 3;

    /// <summary>Leave at 1 until after phase 5, then raise to 4.</summary>
    public const int LodLevels = 1;

    /// <summary>Ring fraction where two levels both draw during a cross-fade.</summary>
    public const float LodFadeOverlap = 0.10f;

    /// <summary>Reserve two cores for the main thread and the OS.</summary>
    public static readonly int WorkerThreads = Math.Max(1, Environment.ProcessorCount - 2);

    // ---- Terrain generation (PLAN.md phase 3) ----
    //
    // Heights are in LOD0 voxels; noise wavelengths are in meters. Keeping the
    // two in different units is deliberate: the shape of the world is a physical
    // thing and must not move when VoxelSize is swept, but the heightmap is
    // stored as voxel indices and rounding it anywhere but at the end loses the
    // sub-voxel detail that makes a 0.25 m grid worth having.

    /// <summary>Default world seed. Terrain is a pure function of this and world position.</summary>
    public const int WorldSeed = 20260817;

    /// <summary>Water line, in LOD0 voxels — 24 m. No water surface is drawn yet
    /// (PLAN.md section 9); for now it only decides where sand goes.</summary>
    public const int SeaLevelVoxels = 96;

    /// <summary>Mean surface height, in LOD0 voxels — 28 m.</summary>
    public const int TerrainBaseVoxels = 112;

    /// <summary>Surface swing either side of the mean, in LOD0 voxels — ±24 m.</summary>
    public const float TerrainAmplitudeVoxels = 96f;

    /// <summary>
    /// Wavelength of the coarsest terrain octave, in meters. Roughly twice the
    /// LOD0 view distance, so a hill reads as a hill rather than as noise.
    /// </summary>
    public const float TerrainWavelengthMeters = 128f;

    /// <summary>
    /// Octaves at LOD0 — the finest is <c>128 / 2^6 = 2 m</c>. Going finer than
    /// that is counterproductive: the octave's amplitude falls below a voxel, so
    /// it adds no visible shape while fragmenting the flat regions greedy meshing
    /// depends on. Coarser levels drop the octaves that fall below their Nyquist
    /// limit (PLAN.md 6.6).
    /// </summary>
    public const int TerrainOctaves = 7;

    public const float TerrainLacunarity = 2.0f;

    /// <summary>
    /// Above the usual 0.5, which matters more here than at 1 m voxels. At 0.5 the
    /// fine octaves are too weak to tilt the surface much, mean slope lands near
    /// 0.13 voxels per voxel, and the terrain comes out as flat terraces ~2 m wide
    /// — the quarter-meter grid made visible. 0.58 puts the mean near 0.27, i.e.
    /// steps about 1 m apart, and leaves the finest octave 1.6 voxels of amplitude
    /// so it still shapes something. Measured, not guessed.
    /// </summary>
    public const float TerrainGain = 0.58f;

    /// <summary>How far the domain warp displaces a sample, in meters. This is what
    /// stops fBm ridges from reading as rolling blobs (PLAN.md phase 3).</summary>
    public const float DomainWarpMeters = 28f;

    /// <summary>Wavelength of the warp field, in meters.</summary>
    public const float DomainWarpWavelengthMeters = 96f;

    /// <summary>The warp only needs a broad shove; fine octaves in it just add noise to noise.</summary>
    public const int DomainWarpOctaves = 3;

    /// <summary>
    /// Voxels of soil above stone — the topmost is grass (or sand), the rest dirt.
    /// Also the safety margin in <see cref="HeightCache.Classify"/>: a chunk is
    /// only uniform stone once it is this far below every surface in its column.
    /// </summary>
    public const int SoilDepthVoxels = 4;

    /// <summary>Surfaces no higher than this above the water line are sand, not grass.</summary>
    public const int BeachHeightVoxels = 4;

    // ---- The player (PLAN.md phase 5) ----
    //
    // Deliberately in meters rather than voxels. A person is 1.8 m tall whatever
    // the grid does, and expressing the capsule in voxels would resize the player
    // the moment VoxelSize is swept — which is exactly the experiment these
    // constants exist to keep cheap.

    /// <summary>Total capsule height, caps included — 1.8 m, 7.2 voxels.</summary>
    public const float PlayerHeightMeters = 1.8f;

    /// <summary>Capsule radius — 0.3 m, 1.2 voxels.</summary>
    public const float PlayerRadiusMeters = 0.3f;

    /// <summary>Eye height above the feet. The body origin is the feet, not the center.</summary>
    public const float PlayerEyeHeightMeters = 1.62f;

    public const float WalkSpeed = 4.5f;

    public const float SprintSpeed = 8.0f;

    /// <summary>
    /// Not 9.81. Real gravity makes a jump hang for most of a second, which reads
    /// as floating; every platformer that feels good runs 2–3x Earth. Paired with
    /// <see cref="JumpHeightMeters"/> below, the apex arrives in 0.32 s.
    /// </summary>
    public const float PlayerGravity = 24.0f;

    /// <summary>
    /// Apex of a standing jump — 1.2 m, so you clear a 4-voxel wall and,
    /// with <see cref="StepHeightMeters"/> underneath it, most of what terrain
    /// throws at you without either.
    /// </summary>
    public const float JumpHeightMeters = 1.2f;

    /// <summary>Downward speed cap, so a fall through a hole in the world stays diagnosable.</summary>
    public const float TerminalVelocity = 60f;

    /// <summary>
    /// Grace period after leaving the ground during which a jump still counts.
    ///
    /// Not a nicety here. Running over voxel terrain at speed means leaving the
    /// ground constantly — every descending quarter-meter ledge throws the player
    /// a few centimeters into the air — and a strict on-the-floor test silently
    /// swallows jumps for a measured third of the time.
    /// </summary>
    public const float CoyoteSeconds = 0.12f;

    public const float GroundAcceleration = 60f;

    /// <summary>Air control. Weak enough that a jump commits you, strong enough to correct.</summary>
    public const float AirAcceleration = 12f;

    public const float GroundFriction = 50f;

    /// <summary>
    /// How high an obstacle the player walks over instead of into. This is the
    /// constant that makes quarter-meter voxels livable: terrain steps constantly,
    /// and a capsule blocked by a riser turns every hillside into a wall.
    ///
    /// Chosen against the measured terrain rather than copied from Minecraft's
    /// 0.6 m. <c>TerrainWalkabilityTests</c> histograms the rise a walker meets
    /// over one probe length: 98.7% of the world is flat or a single voxel, 99.97%
    /// is within two, and the worst case anywhere is exactly three — 0.75 m. A
    /// 0.6 m allowance therefore clears two voxels and leaves 0.03% of the world
    /// as invisible walls; 0.8 m clears all three and leaves none.
    /// </summary>
    public const float StepHeightMeters = 0.8f;

    /// <summary>
    /// How far past its own radius the step probe looks ahead. A capsule's lowest
    /// point is directly under its center, so a probe shorter than
    /// <see cref="PlayerRadiusMeters"/> comes back down onto the face it was
    /// trying to climb and reports a wall — the step never happens and hillsides
    /// become walls. Measured: at 0.13 m of probe the landing normal came back as
    /// (-0.97, 0.26, 0), which is the riser, not its top.
    /// </summary>
    public const float StepProbeSkinMeters = 0.05f;

    /// <summary>
    /// Distance a single step carries the body forward — far enough to put the
    /// capsule's center over the ledge instead of on its edge, which is the only
    /// place a capsule can actually stand.
    /// </summary>
    public const float StepAdvanceMeters = PlayerRadiusMeters + StepProbeSkinMeters;

    /// <summary>
    /// Longest a single step may take to walk up, however slowly the player is
    /// moving. Only a floor on the pace — a normal step finishes in about three
    /// ticks.
    /// </summary>
    public const float StepClimbMaxSeconds = 0.2f;

    /// <summary>
    /// Furthest the camera is ever allowed to trail the body — a hard stop, so
    /// nothing can walk the view away from the player.
    /// </summary>
    public const float ViewLagLimit = 0.5f;

    /// <summary>
    /// How long the camera takes to absorb a jump in the body's position, as an
    /// e-folding time.
    ///
    /// Steps no longer produce one — they are walked up over several ticks — but
    /// Godot's floor snapping still does: run off a ledge and it yanks the body
    /// down as much as <see cref="StepHeightMeters"/> inside a single tick, with
    /// no velocity behind it.
    /// </summary>
    public const float ViewSmoothingSeconds = 0.08f;

    /// <summary>
    /// Ceiling on how fast the camera is allowed to catch up, whatever the
    /// smoothing curve wants.
    ///
    /// An exponential closes the gap at <c>lag / tau</c>, which for a two-voxel
    /// drop is 6 m/s — the smoothing itself then becomes the jolt. Capping the
    /// rate leaves small pops to the exponential, where it is imperceptible, and
    /// gives large ones a constant, gentle slide instead.
    /// </summary>
    public const float ViewCatchupSpeed = 3.0f;


    /// <summary>
    /// Collision margin. The risk register (PLAN.md section 8) names raising this
    /// as the first response to jitter on trimesh seams, so it starts an order of
    /// magnitude above Godot's 0.001 default rather than waiting for the symptom.
    /// </summary>
    public const float PlayerSafeMargin = 0.01f;

    /// <summary>
    /// Steepest contact still counted as ground, in degrees. Godot's default 45°
    /// is meant for smooth terrain; a cubic voxel world has no slopes at all —
    /// every triangle is either horizontal or vertical.
    ///
    /// So an in-between normal never means "a steep hillside". It means the
    /// capsule's rounded bottom is resting on the <i>edge</i> where a ledge's top
    /// face meets its riser, and the contact normal is the direction from that
    /// edge to the capsule's center — measured at 47°, which the 45° default
    /// rejects. Rejecting it says the player is standing on a wall: they are
    /// reported airborne while visibly standing still, jumps are swallowed, and
    /// the step probe refuses to climb a ledge it is already touching.
    ///
    /// 60° accepts every edge contact and still rejects a real vertical face,
    /// whose normal has essentially no Y at all.
    /// </summary>
    public const float PlayerFloorMaxAngleDegrees = 60f;

    public const float MouseSensitivity = 0.0022f;

    /// <summary>Gap left under the feet when dropping the player in, so the first
    /// physics tick resolves downward instead of out of a wall.</summary>
    public const float SpawnClearanceMeters = 0.05f;

    /// <summary>Give up waiting for terrain and spawn on the generator's height anyway.</summary>
    public const float SpawnTimeoutSeconds = 20f;

    // ---- Collision streaming (PLAN.md phase 5) ----

    /// <summary>
    /// Collision shapes are built this far out and no further — 3 chunks, 24 m.
    /// Trimesh bodies are the most expensive thing per chunk in the project, and
    /// the player can only ever touch the few around them.
    /// </summary>
    public const int CollisionRadiusChunks = 3;

    /// <summary>
    /// Bodies survive one chunk further out than they are built, so a player
    /// pacing across a boundary does not rebuild the same shape every step.
    /// </summary>
    public const int CollisionKeepRadiusChunks = CollisionRadiusChunks + 1;

    /// <summary>
    /// Per-frame cap on shape builds, for the same reason
    /// <see cref="MeshUploadsPerFrame"/> exists: a <c>ConcavePolygonShape3D</c>
    /// builds a BVH over ~8,600 triangles, which is main-thread work that must not
    /// arrive all at once.
    ///
    /// Measured at 2.3 ms mean and 11.8 ms worst per shape — a third of a 6.9 ms
    /// frame each, far more expensive than a mesh upload. Two per frame put three
    /// frames over 33 ms in a minute of sprinting; one per frame is still 60/s of
    /// capacity against a measured demand of 8/s.
    /// </summary>
    public const int CollisionBuildsPerFrame = 1;

    // ---- Derived. Never write these numbers out by hand. ----

    public const int ChunkSizeSquared = ChunkSize * ChunkSize;

    /// <summary>Voxels in one chunk — also the byte length of a materialized chunk.</summary>
    public const int ChunkVoxelCount = ChunkSize * ChunkSize * ChunkSize;

    /// <summary>Edge length of one LOD0 chunk, in meters.</summary>
    public const float ChunkWorldSize = ChunkSize * VoxelSize;

    /// <summary>Vertical world extent in LOD0 voxels — 512, i.e. 128 m.</summary>
    public const int WorldHeightVoxels = WorldHeightChunks * ChunkSize;
}
