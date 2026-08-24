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

    /// <summary>
    /// Vertical world extent in chunks — 1,024 voxels, 256 m. The upper half is
    /// mostly allocation-free air outside the macro ranges, but gives exceptional
    /// peaks enough room to rise through and above the cloud deck.
    /// </summary>
    public const int WorldHeightChunks = 32;

    /// <summary>Default LOD0 view radius in chunks — 64 m.</summary>
    public const int ViewDistanceChunks = 8;

    /// <summary>Default generation radius. Kept equal to view distance at startup.</summary>
    public const int GenerationDistanceChunks = ViewDistanceChunks;

    /// <summary>Runtime range exposed by the F3 streaming controls.</summary>
    public const int MinViewDistanceChunks = 2;
    public const int MinGenerationDistanceChunks = 4;
    public const int MaxStreamingDistanceChunks = 16;

    /// <summary>
    /// Data survives this far beyond generation distance to prevent rebuild churn
    /// while the camera crosses a chunk boundary.
    /// </summary>
    public const int StreamingHysteresisChunks = 2;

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

    /// <summary>Water line, in LOD0 voxels — 52 m. Water occupies every voxel
    /// above a lower heightmap surface through this index.
    ///
    /// Placed by measurement rather than by taste: at this line 14% of the world's
    /// columns come out sand, against the 17.8% phase 4 measured before the relief
    /// was raised. Moving it one chunk further up doubles that.</summary>
    public const int SeaLevelVoxels = 208;

    /// <summary>
    /// Mean surface height, in LOD0 voxels — 64 m, the middle of the world.
    ///
    /// The broad base field remains centered here; macro ranges and canyon rims
    /// apply their own explicit headroom limits before the generator's final
    /// safety clamp. A clamp that fires would form a dead-flat ceiling or floor.
    /// </summary>
    public const int TerrainBaseVoxels = 256;

    /// <summary>
    /// Surface swing either side of the mean, in LOD0 voxels — ±62 m nominal.
    ///
    /// Nominal, because gradient fBm never reaches its own extremes: measured over
    /// 736k samples across 6 km the field spans −0.651 to +0.601, so the surface
    /// base terrain really lands between 24 m and 101 m. Macro landforms are a
    /// separate layer and can raise summits above 190 m.
    /// </summary>
    public const float TerrainAmplitudeVoxels = 248f;

    /// <summary>
    /// Wavelength of the coarsest terrain octave, in meters.
    ///
    /// Scaled with <see cref="TerrainAmplitudeVoxels"/> on purpose: amplitude over
    /// wavelength is slope, and slope is what decides whether the world is
    /// walkable. Raising the amplitude 2.6x at the old 128 m wavelength takes the
    /// mean slope from 0.264 to 0.440 voxels per voxel and the fraction of the
    /// world that is a wall to a walker from 0.001% to 0.327% — measured. Scaling
    /// both together lands at 0.341 and 0.065%, so the hills got taller without
    /// getting steeper. Longer than the 64 m view distance, which means a hill is
    /// now something you walk over rather than see the whole of.
    /// </summary>
    public const float TerrainWavelengthMeters = 320f;

    /// <summary>
    /// Octaves at LOD0 — the finest is <c>320 / 2^7 = 2.5 m</c>. Going finer than
    /// that is counterproductive: the octave's amplitude falls below a voxel, so
    /// it adds no visible shape while fragmenting the flat regions greedy meshing
    /// depends on. One more than the old 7 because the base wavelength grew by
    /// 2.5x and the finest octave has to stay near 2 m. Coarser levels drop the
    /// octaves that fall below their Nyquist limit (PLAN.md 6.6).
    /// </summary>
    public const int TerrainOctaves = 8;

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
    /// stops fBm ridges from reading as rolling blobs (PLAN.md phase 3). Scaled
    /// with <see cref="TerrainWavelengthMeters"/> — a warp that displaces by a
    /// fixed distance is a progressively smaller nudge as the features grow.</summary>
    public const float DomainWarpMeters = 70f;

    /// <summary>Wavelength of the warp field, in meters.</summary>
    public const float DomainWarpWavelengthMeters = 240f;

    /// <summary>The warp only needs a broad shove; fine octaves in it just add noise to noise.</summary>
    public const int DomainWarpOctaves = 3;

    // ---- Localized landforms ----

    /// <summary>
    /// World-space grid used only to place sparse feature primitives. A feature
    /// has compact support smaller than half this spacing, so neighboring cells
    /// cannot stack into an unbounded cliff and the grid itself never appears.
    /// </summary>
    public const float TerrainFeatureCellMeters = 96f;

    /// <summary>Maximum jitter of a feature center inside its placement cell.</summary>
    public const float TerrainFeatureJitterMeters = 8f;

    /// <summary>Smallest horizontal feature radius.</summary>
    public const float TerrainFeatureRadiusMinMeters = 20f;

    /// <summary>Largest horizontal feature radius; kept below half the cell spacing.</summary>
    public const float TerrainFeatureRadiusMaxMeters = 32f;

    /// <summary>Smallest localized height change — ten meters.</summary>
    public const float TerrainFeatureAmplitudeMinVoxels = 40f;

    /// <summary>
    /// Largest localized height change — twenty meters. Together with the cubic
    /// transition widths this stays below the soil/classification slope margin.
    /// </summary>
    public const float TerrainFeatureAmplitudeMaxVoxels = 80f;

    // ---- Macro landforms ----

    /// <summary>Placement grid for horizon-scale ranges and canyon systems.</summary>
    public const float MacroLandformCellMeters = 1536f;

    /// <summary>Maximum center jitter; leaves non-overlapping compact supports.</summary>
    public const float MacroLandformJitterMeters = 48f;

    /// <summary>Half-length range for macro features: 1.12–1.44 km end to end.</summary>
    public const float MacroLandformLongRadiusMinMeters = 560f;
    public const float MacroLandformLongRadiusMaxMeters = 720f;

    /// <summary>Mountain chains are 240–400 m wide.</summary>
    public const float MountainRangeShortRadiusMinMeters = 120f;
    public const float MountainRangeShortRadiusMaxMeters = 200f;

    /// <summary>Grand canyons are 200–320 m wide, including their outer rims.</summary>
    public const float GrandCanyonShortRadiusMinMeters = 100f;
    public const float GrandCanyonShortRadiusMaxMeters = 160f;

    /// <summary>
    /// Mountain lift is 120–170 m before biome affinity/headroom limiting. The
    /// heightmap leaves a 24 m density band above it, so the tallest generated
    /// rock remains inside the 256 m world.
    /// </summary>
    public const float MountainRangeAmplitudeMinVoxels = 480f;
    public const float MountainRangeAmplitudeMaxVoxels = 680f;

    /// <summary>Canyon relief is 90–130 m before the dry-floor limit.</summary>
    public const float GrandCanyonDepthMinVoxels = 360f;
    public const float GrandCanyonDepthMaxVoxels = 520f;

    /// <summary>
    /// Voxels of soil above stone — the topmost is grass (or sand), the rest dirt.
    /// Also the safety margin in <see cref="HeightCache.Classify"/>: a chunk is
    /// only uniform stone once it is this far below every surface in its column.
    ///
    /// 8 rather than the 4 phase 3 shipped, because the margin has to stay clear of
    /// the steepest single-voxel step the surface makes and the taller terrain
    /// pushed that from 2 voxels to 3 (<c>TerrainGeneratorTests</c> asserts it).
    /// The extra two voxels let wet forests and swamps carry deeper blended soil.
    /// At 4 the margin would be one voxel from being wrong, and being wrong here
    /// means a uniform stone chunk with an exposed face — a hole in the ground.
    /// </summary>
    public const int SoilDepthVoxels = 8;

    /// <summary>Surfaces no higher than this above the water line are sand, not grass.</summary>
    public const int BeachHeightVoxels = 4;

    // ---- Overhangs and caves (PLAN.md phase 5.2) ----

    /// <summary>
    /// Spacing of the 3D control lattice in LOD0 voxels — one meter. A chunk
    /// therefore needs 9³ control points rather than 32³ noise samples.
    /// </summary>
    public const int CaveLatticeVoxels = 4;

    /// <summary>Base wavelength of the two tunnel density fields.</summary>
    public const float CaveWavelengthMeters = 48f;

    /// <summary>
    /// Broad octave in each tunnel field. Finer octaves make almost every chunk's
    /// control range straddle zero, defeating the min/max uniform-stone early-out.
    /// </summary>
    public const int CaveOctaves = 1;

    /// <summary>Horizontal size of overhang features.</summary>
    public const float OverhangWavelengthMeters = 24f;

    /// <summary>
    /// Vertical wavelength of the implicit surface field. Shorter than the
    /// horizontal wavelength so the density can fold back and form a real
    /// undercut rather than merely displacing the heightmap up and down.
    /// </summary>
    public const float OverhangVerticalWavelengthMeters = 6f;

    /// <summary>
    /// Two octaves end at a 3 m vertical wavelength, safely above the 2 m Nyquist
    /// limit of the one-meter control lattice.
    /// </summary>
    public const int OverhangOctaves = 2;

    /// <summary>
    /// Gain applied before clamping the overhang field back to <c>[-1, 1]</c>.
    /// It steepens folds without widening the classification band.
    /// </summary>
    public const float OverhangStrength = 1.7f;

    /// <summary>
    /// Tunnel radius in two-field density space. A voxel is carved when
    /// <c>a² + b² &lt; threshold²</c>; the value is tuned from the generated census.
    /// </summary>
    public const float CaveThreshold = 0.03f;

    /// <summary>
    /// Radius of the cave field while it crosses the protected surface shell.
    /// Wider than <see cref="CaveThreshold"/> so a tunnel that reaches daylight
    /// opens into a visible, player-sized mouth instead of a one-voxel pinhole.
    /// The mouth still follows the same two fields as the deep tunnel, so it is a
    /// widened continuation of the network rather than an unrelated surface hole.
    /// </summary>
    public const float CaveMouthRadius = 0.05f;

    /// <summary>
    /// How far the widened mouth continues below the protected ceiling. Without
    /// this throat, the radius snapped back to the narrow deep tunnel at exactly
    /// the point a standing player needed vertical clearance.
    /// </summary>
    public const int CaveMouthDepthVoxels = 16;

    /// <summary>Stone kept below the lowest possible surface before carving may begin.</summary>
    public const int CaveCeilingVoxels = 8;

    /// <summary>Uncarved voxels kept above the bottom of the world.</summary>
    public const int CaveFloorVoxels = 8;

    /// <summary>
    /// Maximum vertical displacement of the heightmap by the 3D overhang field —
    /// three meters. Its hard bound is what keeps height-cache classification sound.
    /// </summary>
    public const int OverhangBandVoxels = 12;

    /// <summary>
    /// Maximum mountain-only density band — 24 m on either side of the primary
    /// ridge height. It fades in with the range envelope, leaving ordinary
    /// terrain on the cheaper three-metre band above.
    /// </summary>
    public const int MountainOverhangBandVoxels = 96;

    /// <summary>Horizontal scale of the broad mountain cliff density field.</summary>
    public const float MountainOverhangWavelengthMeters = 80f;

    /// <summary>
    /// Vertical scale of mountain folds. A long vertical wavelength makes whole
    /// shelves and undercut faces instead of stacks of one-metre floating noise.
    /// </summary>
    public const float MountainOverhangVerticalWavelengthMeters = 24f;

    public const int MountainOverhangOctaves = 2;

    public const float MountainOverhangStrength = 2.1f;

    // ---- Water (PLAN.md phase 5.3) ----

    /// <summary>Surface opacity on the separate transparent water material.</summary>
    public const float WaterAlpha = 0.55f;

    /// <summary>Exponential fog density while the player's eye voxel is water.</summary>
    public const float UnderwaterFogDensity = 0.06f;

    /// <summary>Maximum horizontal movement speed while submerged.</summary>
    public const float SwimSpeed = 3.0f;

    /// <summary>Passive ascent speed and the speed reached while swimming upward.</summary>
    public const float BuoyancySpeed = 2.0f;

    /// <summary>Fraction of ordinary gravity used to approach the buoyant swim velocity.</summary>
    public const float WaterGravityScale = 0.25f;

    // ---- Biomes and plants (PLAN.md phase 5.4) ----

    /// <summary>A biome is a place travelled through, not a patch visible end-to-end.</summary>
    public const float BiomeWavelengthMeters = 1024f;

    /// <summary>Broad field separating smooth lowlands from rugged climate peers.</summary>
    public const float BiomeReliefWavelengthMeters = 1280f;

    /// <summary>Sub-biome terrain and vegetation variation visible within one biome.</summary>
    public const float BiomeVariationWavelengthMeters = 180f;

    /// <summary>Connected surface-material patches inside biomes and ecotones.</summary>
    public const float BiomePatchWavelengthMeters = 48f;

    /// <summary>Four temperature by four moisture tint bands preserve greedy merges.</summary>
    public const int BiomeTintSteps = 16;

    public const float PlantSpacingMeters = 6f;

    /// <summary>Three metres; a chunk scans this far out for crossing canopies.</summary>
    public const int MaxPlantRadiusVoxels = 12;

    /// <summary>One-metre blocks shape solid canopies without voxel confetti.</summary>
    public const int FoliageLatticeVoxels = 4;

    public const int TreeQuadBudget = 500;

    /// <summary>One small-plant candidate per square metre before biome/hash rejection.</summary>
    public const int SmallPlantSpacingVoxels = 4;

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
    /// over one probe length: with localized landforms 94.080% is within one
    /// voxel, 98.807% within two, and 99.584% within three. A 0.8 m allowance handles the
    /// ordinary terraced ground while deliberately leaving rare cliffs as real
    /// obstacles. The goal is reliable traversal of normal terrain, not a
    /// guarantee that every mountain face can be walked straight up.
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

    /// <summary>
    /// Default start is a walkable southern shoulder with the spawn mountain
    /// rising ahead. Command-line X/Z flags still override both coordinates.
    /// </summary>
    public const float DefaultSpawnXMeters = 0f;
    public const float DefaultSpawnZMeters = 32f;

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

    // ---- Sky, weather and the day cycle (PLAN.md phase 5.1) ----
    //
    // Everything here is presentation. None of it touches voxel data, the chunk
    // pipeline or the mesher's output — which is exactly why it is safe to put
    // between the player and world modification.

    /// <summary>Length of one full day, in seconds. 20 minutes, same as Minecraft.</summary>
    public const float SecondsPerDay = 1200f;

    /// <summary>
    /// Where a fresh launch starts the clock. 0 is midnight, 0.25 sunrise, 0.5
    /// noon, 0.75 sunset — so this is mid-morning, with the sun high enough to
    /// light the world and low enough to cast shadows worth looking at.
    /// </summary>
    public const float DayStartPhase = 0.35f;

    /// <summary>
    /// Phase every unattended run is pinned to unless <c>--time</c> says
    /// otherwise.
    ///
    /// Not a nicety: the A/B diff workflow in CLAUDE.md compares two renders pixel
    /// by pixel, and a sun that moved between them makes every pixel differ. A
    /// moving sun would also make <c>--fly</c> and <c>--walk</c> measure a
    /// slightly different scene on every run.
    /// </summary>
    public const float UnattendedPhase = 0.35f;

    public const float SunPeakEnergy = 1.1f;

    /// <summary>Moonlight, in the same units. Enough to navigate by, not enough to work by.</summary>
    public const float MoonPeakEnergy = 0.10f;

    /// <summary>
    /// How far the sun's arc is tilted out of the vertical plane it would
    /// otherwise sweep. A sun that passes exactly through the zenith lights every
    /// vertical face equally at noon and flattens the whole world for the middle
    /// of the day; tilting the arc keeps one side of every hill brighter than the
    /// other. It also keeps the light direction away from straight up, which is
    /// the one direction <see cref="Godot.Node3D.LookAt(Godot.Vector3)"/> cannot
    /// resolve.
    ///
    /// Negative so the arc leans toward -Z, which is the direction the player camera
    /// faces on spawn. With a positive tilt the sun spends the whole day behind the
    /// viewer and the sky material's sun disc is never once in frame — the day cycle
    /// worked perfectly and had no visible sun in any screenshot of it.
    /// </summary>
    public const float SunArcTilt = -0.35f;

    /// <summary>
    /// Elevation — as sin(angle above horizon) — at which the sun reaches full
    /// strength, and above which it starts casting a shadow. 0.12 is about 7°.
    ///
    /// The shadow threshold is the load-bearing half: a directional light grazing
    /// the horizon rakes shadows across the entire world at an angle the shadow map
    /// cannot resolve, and the acne is spectacular.
    /// </summary>
    public const float SunHorizonFade = 0.12f;

    /// <summary>
    /// How far <i>below</i> the horizon the sun still delivers light.
    ///
    /// The energy band straddles the horizon rather than starting at it, so the sun
    /// is at roughly 40% strength at the moment it touches down. Holding the energy
    /// at zero until elevation 0 — the obvious reading of "fade in at the horizon"
    /// — made sunrise the worst-looking minute of the day: no warm direct light at
    /// all, so the ground was lit only by a blue-purple zenith under a bright orange
    /// sky. See <see cref="SunPath.SunLight"/>.
    /// </summary>
    public const float SunHorizonBelow = 0.10f;

    /// <summary>
    /// Half-width of the twilight, as sin(angle) either side of the horizon — the
    /// band over which the sky lights and darkens, and over which the horizon
    /// burns.
    ///
    /// Much wider than <see cref="SunHorizonFade"/>, and it has to be. Sunlight
    /// must be gone the moment the sun is or it shines through the planet;
    /// skylight must outlast it or sunset becomes a light switch thrown on the
    /// most interesting minute of the day. 0.25 is about 14 degrees either side.
    /// </summary>
    public const float TwilightBand = 0.25f;

    /// <summary>
    /// Directional shadow range. Godot's default is 100 m; the world only exists
    /// to <see cref="ViewDistanceChunks"/>, so anything past that spends shadow
    /// map resolution on fog.
    /// </summary>
    public const float ShadowMaxDistanceMeters = ViewDistanceChunks * ChunkWorldSize;

    // Ambient light has no energy dial in this project, and that is a measured
    // fact rather than a choice. With `ambient_light_source = Sky` and
    // `ambient_light_sky_contribution` at its default of 1.0, Godot ignores
    // `ambient_light_energy` entirely: an 11x change to it moved a 1280x720 render
    // by a mean of 0.026 out of 765 per pixel. The `ambient_light_energy = 0.35`
    // that has sat in Main.tscn since phase 3 has never done anything at all.
    //
    // So the ambient level *is* the sky's brightness, and the day cycle controls it
    // by recoloring the sky — which in turn only works because DayCycle sets the
    // sky's process mode to Realtime. See SunPath.SkyLight and CLAUDE.md.

    /// <summary>
    /// Depth fog reaches full opacity. Unlike the old 0.004 exponential fog, this
    /// guarantees that the finite LOD0 terrain ring disappears before its 64 m
    /// boundary. LOD eventually replaces the boundary rather than the fog hiding it.
    /// </summary>
    public const float FogMaxDensity = 1f;

    /// <summary>Clear-weather fade begins across the outer third of the LOD0 ring.</summary>
    public const float FogDepthBeginClear = ViewDistanceChunks * ChunkWorldSize * 0.65f;

    /// <summary>Clear-weather terrain is fully hidden before the loaded edge.</summary>
    public const float FogDepthEndClear = ViewDistanceChunks * ChunkWorldSize * 0.95f;

    /// <summary>Heavy rain brings the near edge of the fog inward.</summary>
    public const float FogDepthBeginRain = 20f;

    /// <summary>Heavy rain closes visibility completely at this distance.</summary>
    public const float FogDepthEndRain = 40f;

    /// <summary>
    /// Wavelength of the weather field, in seconds — how long one swing from dry
    /// to wet and back takes, roughly. Weather is one slow noise over time rather
    /// than a random roll, so it drifts instead of flickering.
    /// </summary>
    public const float WeatherPeriodSeconds = 480f;

    /// <summary>
    /// Where the weather field starts counting as wet, and where it saturates.
    ///
    /// Both are thresholds on <see cref="Weather.RawAt"/>'s own distribution, set
    /// from measured percentiles rather than taste. Gradient noise does not reach
    /// its nominal extremes: rescaling the wet band against a nominal ceiling of
    /// 1 instead of the real one caps the world's worst storm at about half
    /// strength. <c>WeatherTests</c> reports the percentiles and asserts what
    /// fraction of a long run this leaves raining.
    /// </summary>
    public const float WeatherWetThreshold = 0.70f;

    /// <inheritdoc cref="WeatherWetThreshold"/>
    public const float WeatherWetFull = 0.80f;

    /// <summary>
    /// Wetness below which no rain is drawn at all.
    ///
    /// Separate from <see cref="WeatherWetThreshold"/> on purpose: the threshold
    /// decides when the weather turns, this decides when it is worth rendering.
    /// Together with the cloud gate in <see cref="Rain"/> they are what stop rain
    /// from being the ambient state of the world.
    /// </summary>
    public const float RainMinWetness = 0.15f;

    /// <summary>
    /// How thick the cloud overhead must be before it rains, in cloud voxels.
    ///
    /// Gating on the mere presence of cloud is nearly a no-op: by the time the
    /// weather is wet enough to rain the deck has already closed over 81% of the
    /// sky, so "under a cloud" means "almost everywhere". Requiring real thickness
    /// is what gives a shower edges you can walk out of.
    /// </summary>
    public const int RainCloudThicknessVoxels = 2;

    // ---- Clouds ----
    //
    // Deliberately outside the voxel grid (PLAN.md phase 5.1). They move, and in
    // the chunk data that would mean every cloud column stops being uniform air,
    // re-meshes on every drift step, and eventually lands in phase 7's edit
    // deltas as terrain nobody placed.

    /// <summary>
    /// Cloud deck altitude, in meters. Ordinary terrain remains below it, while
    /// exceptional macro ranges deliberately climb through the deck and expose
    /// summits above the clouds.
    ///
    /// Bounded from both sides, and the lower bound is the interesting one. The
    /// deck only enters the frame past <c>(altitude - eye) / tan(halfFovY)</c>, and
    /// with 77 m of relief the eye is anywhere from 24 m to 101 m — so the binding
    /// case is a player in the deepest valley, who needs the deck to reach
    /// <c>(144 - 24) / 0.39 = 305 m</c>. That is what set
    /// <see cref="CloudVoxelMeters"/>. Higher than this and the sky goes empty in
    /// valleys; lower and too much ordinary terrain would enter it.
    /// </summary>
    public const float CloudAltitudeMeters = 144f;

    /// <summary>
    /// Edge length of one cloud voxel — 8x <see cref="VoxelSize"/>.
    ///
    /// This is the first thing in the project drawn at a coarser voxel scale, and
    /// it is a deliberate rehearsal for PLAN.md section 6: the only thing that
    /// knows is the <c>MeshInstance3D</c> transform. If the mesher had needed so
    /// much as a flag, 6.2's premise would be wrong.
    ///
    /// 8 m rather than the 2 m first tried, and the reason is reach, not looks.
    /// From eye level the deck only enters the top of the frame at a horizontal
    /// distance of <c>(altitude - eye) / tan(halfFovY)</c>, and each doubling of
    /// the voxel doubles the tile and therefore the deck's reach <i>at the same
    /// 25 draw calls</i>, where widening the treadmill to r=3 would have cost 49.
    /// Clouds are far away and blocky is the point, so the coarser voxel costs
    /// nothing that matters.
    ///
    /// 4 m was enough while terrain ran from 19 m to 41 m. With 77 m of relief the
    /// binding case became a player standing in the deepest valley, 120 m below the
    /// deck, who needs 305 m of reach against the 256 m that 4 m voxels gave — the
    /// sky went empty in exactly the places with the best view of it. 8 m reaches
    /// 512 m and settles it.
    /// </summary>
    public const float CloudVoxelMeters = 8f;

    /// <summary>Thickest a cloud gets, in cloud voxels — 24 m.</summary>
    public const int CloudThicknessMaxVoxels = 3;

    /// <summary>
    /// Tiles kept around the player in each direction, so the deck is a
    /// (2r+1)² treadmill — 5×5 tiles of 256 m, 1,280 m across. The large reach
    /// keeps some deck in view from the deepest valley without adding draw calls.
    /// </summary>
    public const int CloudTileRadius = 2;

    public const float CloudWavelengthMeters = 320f;

    public const int CloudOctaves = 4;

    /// <summary>
    /// Density above which a column carries cloud, in clear weather. The noise is
    /// centered on 0.5, so this is a threshold rather than a coverage fraction —
    /// <c>CloudFieldTests</c> measures what fraction of sky it actually covers.
    /// </summary>
    public const float CloudThresholdClear = 0.56f;

    /// <summary>The same threshold in the heaviest rain — lower, so the deck closes over.</summary>
    public const float CloudThresholdRain = 0.42f;

    /// <summary>
    /// Steps the weather-driven threshold is quantized to. Changing it rebuilds
    /// every tile, so it must not follow a continuously drifting wetness value.
    /// </summary>
    public const int CloudThresholdSteps = 8;

    /// <summary>
    /// Density at which the deck reaches <see cref="CloudThicknessMaxVoxels"/>.
    ///
    /// Measured off the field, not assumed to be 1 — the same trap as
    /// <see cref="WeatherWetFull"/>. Gradient noise tops out well short of its
    /// nominal range, so ramping thickness toward a ceiling of 1 leaves the
    /// thickest clouds in the world unreachable and the deck reads as a flat
    /// slab. <c>CloudFieldTests</c> reports the percentiles.
    /// </summary>
    public const float CloudDensityFull = 0.76f;

    public const float CloudDriftMetersPerSecond = 1.5f;

    /// <summary>
    /// Per-frame cap on cloud tile builds, for the same reason
    /// <see cref="MeshUploadsPerFrame"/> exists: the first frame wants all 25 at
    /// once, and that is a visible hitch on startup.
    /// </summary>
    public const int CloudTileBuildsPerFrame = 1;

    // ---- Rain ----

    /// <summary>
    /// Drops in flight. Each is a 12-triangle box, so this is ~72k triangles —
    /// cheap next to a single meshed chunk, and it has to be dense to read as
    /// rain rather than as drizzle.
    /// </summary>
    public const int RainParticles = 5000;

    /// <summary>Constant, not accelerating: gravity on a raindrop is a rounding error over 24 m.</summary>
    public const float RainFallSpeed = 15f;

    /// <summary>
    /// Footprint of the emitter, centered on the camera.
    ///
    /// 20 m rather than the 32 m first tried. Thin drops are invisible past about
    /// 15 m, so a wider box spends most of its particles on rain nobody can see
    /// and leaves the rain you <i>can</i> see looking sparse.
    /// </summary>
    public const float RainBoxMeters = 20f;

    /// <summary>Drops are born this far above the camera and die this far below it.</summary>
    public const float RainTopMeters = 14f;

    public const float RainBottomMeters = 10f;

    /// <summary>
    /// Drop dimensions. Long and very thin, and the width matters far more than
    /// it looks.
    ///
    /// Rain falls through the camera, so the nearest drops are centimeters away
    /// and a drop 0.5 m from the eye covers a fixed <i>angle</i>: at 0.04 m wide
    /// that is 70 pixels of solid white at 720p. The first attempt looked like
    /// falling marble pillars. At 0.015 m the same drop is a streak, which is what
    /// rain looks like.
    /// </summary>
    public const float RainDropLengthMeters = 0.9f;

    /// <inheritdoc cref="RainDropLengthMeters"/>
    public const float RainDropWidthMeters = 0.015f;

    // ---- The sun and the moon as objects ----

    /// <summary>
    /// How far out the sun and moon cubes are parked. Inside the camera's 512 m far
    /// plane, and far enough that terrain within the 64 m view distance occludes
    /// them properly — which is what makes the sun set behind a hill rather than
    /// through it.
    /// </summary>
    public const float SkyBodyDistanceMeters = 400f;

    /// <summary>Sun cube edge length. 20 m at 400 m subtends about 2.9 degrees.</summary>
    public const float SunCubeMeters = 26f;

    /// <summary>The moon reads as smaller than the sun, as it should.</summary>
    public const float MoonCubeMeters = 18f;

    /// <summary>
    /// How far past full white the sky bodies are driven. Their material is
    /// unshaded, so albedo is the final color, and a sun peaking at the same value
    /// as the sky behind it reads as a pale sticker instead of a light source. The
    /// faces clip together at this level and the cube reads as a glowing blob — but
    /// its silhouette stays plainly six-sided. 1.35 is the balance point: bright enough
    /// to read as a light, dim enough that the darkest of the three visible faces
    /// (0.55 x 1.35 = 0.74) stays distinguishable from the two that clip.
    /// </summary>
    public const float SunOverdrive = 1.35f;

    /// <summary>
    /// Below 1, so the moon keeps its baked face shading and reads as a solid object
    /// rather than a lamp. There is no single value that suits both bodies.
    /// </summary>
    public const float MoonOverdrive = 0.9f;

    // ---- Derived. Never write these numbers out by hand. ----

    /// <summary>Cloud voxels per tile axis, and the reason a tile can be a <see cref="Chunk"/>.</summary>
    public const int CloudTileVoxels = ChunkSize;

    /// <summary>Edge length of one cloud tile, in meters — 256 m.</summary>
    public const float CloudTileWorldSize = CloudTileVoxels * CloudVoxelMeters;

    /// <summary>How long a drop lives: the distance it must cover over its speed.</summary>
    public const float RainDropLifetime = (RainTopMeters + RainBottomMeters) / RainFallSpeed;

    public const int ChunkSizeSquared = ChunkSize * ChunkSize;

    /// <summary>Voxels in one chunk — also the byte length of a materialized chunk.</summary>
    public const int ChunkVoxelCount = ChunkSize * ChunkSize * ChunkSize;

    /// <summary>Edge length of one LOD0 chunk, in meters.</summary>
    public const float ChunkWorldSize = ChunkSize * VoxelSize;

    /// <summary>Vertical world extent in LOD0 voxels — 1,024, i.e. 256 m.</summary>
    public const int WorldHeightVoxels = WorldHeightChunks * ChunkSize;
}
