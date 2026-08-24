# VoxelGame

Minecraft-like voxel world at 0.25 m voxel resolution, C# on stock Godot.
**The design and phase plan live in [PLAN.md](PLAN.md) — read it before making
architectural decisions.** This file covers only the local environment, the
workflow, and the engine gotchas that have already cost time once.

## Workflow

- **Phases are strictly sequential.** Do not start phase *n+1* until the
  "Done when" of phase *n* is literally true on screen.
- **Commit after finishing each phase**, once it builds and the "Done when" is
  verified — not before starting the next one.
- **Verify, don't assume.** Every phase so far has had at least one thing that
  looked obviously correct and wasn't. Build it, run it, look at it.
- **`--walk` is not deterministic.** Collider availability depends on worker-thread
  timing, and a different collider arrival changes the player's path, which
  compounds. A single run is a smoke check, not a distribution. Per the current
  project workflow, run it once unless the user explicitly requests a batch; do
  not silently turn verification into five repeated walkthroughs.

## Toolchain (verified 2026-08-17)

| | |
|---|---|
| Godot install | `I:\Tools\Godot_v4.7.1-stable_mono_win64\` — **not on PATH**, not in the repo |
| Editor binary | `Godot_v4.7.1-stable_mono_win64.exe` (GUI; stdout goes nowhere on Windows) |
| Console binary | `Godot_v4.7.1-stable_mono_win64_console.exe` — **use this one from a shell**, it's the only one that prints `GD.Print` to stdout |
| Version | `4.7.1.stable.mono.official.a13da4feb` |
| .NET SDK | 10.0.203 |
| Runtimes | 8.0.26, 9.0.15, 10.0.7 |
| Actual runtime used | **.NET 10.0.7** — the `net8.0` TFM rolls forward. Confirmed at runtime, not assumed. |
| `Godot.NET.Sdk/4.7.1` | Resolves from nuget.org; no local source or `NuGet.config` needed. (Also bundled at `GodotSharp\Tools\nupkgs\` if you ever go offline.) |
| GPU | NVIDIA GTX 1070 Ti, Vulkan 1.4.312, Forward+ |
| CPU count | 12 → `WorkerThreads` = 10 |

## Commands

Paths are absolute because the Godot binary is outside the repo.

```powershell
$godot = "I:\Tools\Godot_v4.7.1-stable_mono_win64\Godot_v4.7.1-stable_mono_win64_console.exe"
$proj  = "I:\Data\Programming\Godot\VoxelGame"

dotnet build VoxelGame.csproj                  # fast C# compile check, no engine needed
dotnet test Tests/VoxelGame.Tests.csproj       # unit suite (engine-free, ~1 s)

& $godot --headless --path $proj --build-solutions --quit   # build the way the editor does
& $godot --headless --path $proj --import                   # reimport assets / rebuild .godot cache
& $godot --headless --path $proj --quit-after 30            # run 30 frames, capture GD.Print output
& $godot --path $proj                                       # run windowed (mouse gets captured)
& $godot --path $proj -e                                    # open the editor

# Render a frame to a PNG and quit — the only way to check visuals without a human.
# From phase 4 it waits for streaming to go quiet before shooting; a fixed frame
# count photographs an empty sky, because the world is built by worker threads.
# From phase 5 it shoots from the player's eyes unless --freecam is also passed.
& $godot --path $proj --resolution 1280x720 -- --shot C:\path\to\out.png
& $godot --path $proj --resolution 1280x720 -- --freecam --shot C:\path\to\out.png

# Fly in a straight line for N seconds and print frame-time percentiles, stall
# count and memory drift. This is how "no stalls" gets checked — a 200 ms hitch
# every few seconds is glaring in motion and invisible in an average frame rate.
# Implies --freecam: it measures streaming, not the player.
& $godot --path $proj --resolution 1280x720 -- --fly 60

# Render one day as a contact sheet: N shots at even phases, world streamed once
# and then held still, so only the clock moves between frames. A 20-minute day
# cannot be verified by watching it, and this is the phase 5.1 equivalent of the
# A/B diff below. Writes <stem>_00.png .. <stem>_NN.png beside the --shot path.
& $godot --path $proj --resolution 1280x720 -- --daycycle 12 --shot C:\path\to\day.png

# Pin the clock and the weather. Every unattended run (--shot/--fly/--walk/
# --daycycle) already pins both, because a moving sun makes every pixel of an A/B
# diff differ and rain is not the same scene phase 4 was measured in.
& $godot --path $proj -- --time 0.25 --shot out.png     # 0 midnight, 0.25 sunrise, 0.5 noon
& $godot --path $proj -- --wetness 1 --shot out.png     # force the rain on
& $godot --path $proj -- --yaw -90 --shot out.png       # aim the view (degrees); -90 looks east
& $godot --path $proj -- --yaw 0 --pitch 38 --shot out.png   # pitch too: the sky is otherwise
                                                             # unphotographable, since the sun and
                                                             # moon spend most of their arc above a
                                                             # horizontally-aimed 21 deg half-FOV
& $godot --path $proj -- --hud --shot out.png            # include the normally-hidden debug HUD
& $godot --path $proj -- --x -30 --z 12 --shot out.png   # start a debug run at a chosen column

# Sprint the player in a straight line for N seconds. Reports distance against
# what full speed would have covered, per-second progress (a stall averages away
# to nothing), feet against the first generated solid below them, footing, jumps,
# frame times and shape-build cost. Every phase 5 bug was found here and none of
# them were visible in a screenshot.
& $godot --path $proj --resolution 1280x720 -- --walk 60
```

Notes that cost time to rediscover:

- `dotnet build` and Godot both write the assembly to `.godot\mono\temp\bin\Debug\`.
  Deleting that directory is the reliable way to force a genuinely clean rebuild.
- `--headless` runs fine with `Camera3D` / lights / `WorldEnvironment` (dummy
  renderer), so headless is a valid smoke test for anything non-visual — but it
  **cannot screenshot**, its renderer is a stub that returns an empty image.
  The `--shot` path above must run windowed.
- `--quit-after N` counts **frames**, not seconds.
- Args for the game itself go after a bare `--`; read them with `OS.GetCmdlineUserArgs()`.

### Verifying a subtle visual effect

Eyeballing a screenshot is unreliable for anything low-contrast — AO in phase 2
looked absent in three separate renders and was correct the whole time. When an
effect is hard to see, **render the scene twice with the effect on and off and
diff the images**, rather than staring harder:

```powershell
Add-Type -AssemblyName System.Drawing
$a=[System.Drawing.Bitmap]::FromFile("with.png"); $b=[System.Drawing.Bitmap]::FromFile("without.png")
# per-pixel |dR|+|dG|+|dB|, amplified into an output bitmap
```

The diff image shows exactly *where* the effect acts, which is usually the real
question. It is also worth building a synthetic scene whose correct answer is
obvious (a flat floor with one wall on it, for AO) instead of judging against
natural terrain, where anything can look plausible.

## Engine gotchas

These are verified against 4.7.1 specifically, not recalled from documentation.

- **Front faces are CLOCKWISE.** Probed the engine's own `BoxMesh`: for every
  triangle, the right-hand-rule normal of `(v0, v1, v2)` is the *exact opposite*
  of the stored surface normal. `NaiveMesher.Faces` is written counter-clockwise
  from outside and reversed at emission time. Get this wrong and chunks render
  inside-out, which looks like terrain that vanishes when you look at it.
- **`Transform3D` in `.tscn` is serialized ROW-major**, as
  `(Xx, Yx, Zx, Xy, Yy, Zy, Xz, Yz, Zz, Ox, Oy, Oz)` — that is, the basis
  *columns* are the axes, but the nine floats are written across rows. Writing
  the three axis vectors in sequence silently transposes the basis and points the
  camera somewhere else entirely. Verify with
  `GD.Print(-cam.GlobalTransform.Basis.Z)` — that is the forward vector.
- Godot resolves a C# script to a class **by file name**, so the top-level class
  name must match its file.
- **`FloorMaxAngle`'s 45° default is wrong for cubic voxels.** A voxel world has
  no slopes: every triangle is horizontal or vertical, so an in-between contact
  normal never means "steep hillside" — it means a capsule's rounded bottom is
  resting on the *edge* where a ledge's top meets its riser, and the normal points
  from that edge to the capsule center. Measured at 47°, which the default
  rejects, so the player was reported airborne while standing still, jumps were
  swallowed, and the step probe refused ledges it was already touching. 60°
  accepts every edge contact and still rejects a real wall (normal Y ≈ 0).
- **`move_and_slide` zeroes the velocity against a wall every tick.** Anything
  that derives a probe distance from the current velocity therefore shrinks below
  the collision margin while blocked and stops seeing the obstacle at all. Probe
  with the motion the player is *asking* for, not the motion they have.
- **`FloorSnapLength` is a teleport.** Run off a ledge and Godot yanks the body
  down by up to the whole snap length inside one tick, with no velocity behind
  it. It also silently undoes a manual step-up: the body was on the floor a
  moment ago and is standing on nothing until it gets over the ledge, which is
  exactly the case snapping exists to catch.
- **`ambient_light_energy` does nothing here, and never has.** With
  `ambient_light_source = Sky` and `ambient_light_sky_contribution` at its default
  of **1.0**, Godot ignores the energy value entirely — the docs say so, and it is
  measured: an **11x** change to it moved a 1280x720 render by a mean of
  **0.026 out of 765** per pixel. So `ambient_light_energy = 0.35` in `Main.tscn`
  has had no effect since phase 3, and the phase 3 note claiming it was what kept
  the palette from washing out was wrong about the mechanism (the pastel look is
  simply what full-sky ambient gives, and it is unchanged since phase 3 —
  A/B measured at ±2% terrain brightness).
  **The ambient level *is* the sky's brightness.** To change ambient, recolor the
  sky; to hold ambient down, keep the sky's luminance down. If a real energy dial
  is ever needed, `ambient_light_sky_contribution` must first drop below 1.
- **A `Sky`'s radiance map is baked once unless you ask otherwise**, so recoloring
  a sky at runtime recolors the *background* and leaves the world lit by the sky
  as it looked on the first frame. This produced the flagship bug of phase 5.1:
  midnight rendered as a black sky over a brightly sunlit landscape, and it was
  invisible in any single still frame taken at one time of day. Fix is two lines:
  ```csharp
  sky.RadianceSize = Sky.RadianceSizeEnum.Size128;   // Realtime caps this at 256
  sky.ProcessMode  = Sky.ProcessModeEnum.Realtime;   // note the spelling: Realtime, not RealTime
  ```
  Measured cost at 128: **none** — the flythrough is unchanged at max 6.9 ms.
- **`GPUParticles3D` needs `VisibilityAabb` set by hand from code.** The editor's
  "generate visibility AABB" button has no runtime equivalent, and the default box
  is derived from the emitter node alone — so a rain system is culled the moment
  you look up, which is the one direction you look in the rain. Also
  **`LocalCoords` must be `false`** for weather: with it true, particles already in
  flight are transformed with the emitter, so the rain travels with the player and
  it reads as the world moving rather than the weather.
- **Physics runs at 60 Hz and the display at 144.** The body therefore advances
  ~133 mm on one frame in three and 0 mm on the others, whatever else is right.
  It applies equally to every direction of movement, so it is not what an
  asymmetric "this direction feels wrong" complaint is about — but it is the
  floor on any per-frame smoothness measurement. Godot's `physics_interpolation`
  is the fix if it ever matters; it would need the look rotation moved off the
  interpolated transform to avoid adding input latency.

## Layout

Target structure is in PLAN.md §7. Currently present:

```
Core/
  VoxelConstants.cs    every tunable number — nothing hardcoded elsewhere
  VoxelType.cs         enum + opaque/collidable/fluid flags  (engine-free)
  VoxelPalette.cs      material colors  (needs Godot; split out to keep Core testable)
  Coords.cs            floor-safe world <-> chunk <-> local  (engine-free)
  ChunkKey.cs          (X, Y, Z, Lod)  (engine-free)
  Chunk.cs             nullable array + uniform value  (engine-free)
Meshing/
  PaddedSnapshot.cs    34³ copy + 26-neighbor border  (engine-free)
  MeshPass.cs          opaque/fluid membership + boundary rules  (engine-free)
  GreedyMesher.cs      shared opaque/fluid sweep, opaque-only AO
  FoliageMesher.cs     two alpha-cutout cross-quads per small plant (non-colliding)
  MeshData.cs          plain arrays + optional UVs; ToArrayMesh() is main-thread
  NaiveMesher.cs       phase 1 mesher, kept only as the quad-count baseline
                       (nothing calls it any more; the number is in Phase status)
Gen/
  Noise.cs             2D/3D Perlin + fBm + Nyquist octave clamp  (engine-free)
  HeightCache.cs       per-column heightmap + min/max + ChunkFill  (engine-free)
  CaveCarver.cs        trilinear 3D lattices + sound tunnel interval bound  (engine-free)
  TerrainFeatures.cs   compact plateaus/basins/ridges/terraces  (engine-free)
  MacroLandforms.cs    winding mountain ranges + terraced grand canyons  (engine-free)
  BiomeTable.cs        climate/relief fields -> fourteen blended biomes  (engine-free)
  PlantGenerator.cs    padded hashed placement + coarse solid trees  (engine-free)
  TerrainGenerator.cs  GetHeight(wx,wz,lod), BuildColumn, Generate  (engine-free)
World/
  ChunkJob.cs          job kinds + blocking priority JobQueue  (engine-free)
  ChunkManager.cs      streaming, worker pool, eviction, frame budget, colliders
  CollisionRing.cs     which chunks carry a body; build/keep radii  (engine-free)
Player/
  DebugFlyCamera.cs    phase 0 free-fly view, now only active when it is Current
  PlayerController.cs  CharacterBody3D, look, move, step, spawn safety
  PlayerMotion.cs      accelerate / brake / jump velocity  (engine-free)
  MouseCapture.cs      shared capture state, so the two cameras cannot disagree
Sky/
  SunPath.cs           sun arc, light/sky/glow/warmth curves  (engine-free)
  Weather.cs           one wetness value -> clouds, sun, fog, rain  (engine-free)
  CloudField.cs        2D noise -> cloud thickness in cloud voxels  (engine-free)
  DayCycle.cs          the clock; drives sun, moon, sky colors, fog. Owns the weather.
  SkyCube.cs           the sun and moon as actual cubes, parked 400 m out
  CloudLayer.cs        own grid at 8 m voxels, greedy-meshed, 5x5 treadmill
  Rain.cs              GpuParticles3D box that follows the camera
Tools/
  DebugHud.cs          F3 live overlay: frame/world/player/day/cloud diagnostics
  CommandLine.cs       the `--` arg surface in one place
  WorldSettle.cs       shared "wait for streaming to go quiet" used by both shot tools
  Screenshot.cs        `-- --shot <path>`; waits for the world to settle first
  DayCycleShots.cs     `-- --daycycle <n>`; one day as a contact sheet
  Flythrough.cs        `-- --fly <seconds>`; streaming measurement (implies --freecam)
  Walkthrough.cs       `-- --walk <seconds>`; player measurement
  RunStats.cs          frame percentiles, memory drift, GC counts
Tests/                 xunit; NOT in the .sln and excluded from the game csproj
Scenes/Main.tscn
Main.cs                bootstrap — ChunkManager, player, camera toggle (F), HUD (F3)
```

There is no `Scenes/Player.tscn` (PLAN.md §7 sketches one). The player builds its
capsule, head and camera in `_Ready` from `VoxelConstants` instead, so the body
dimensions have one definition rather than two that can drift apart — and it
avoids the `.tscn` transform trap below.

## Conventions

- Flat namespace `VoxelGame` throughout, regardless of folder.
- Nullable reference types are **enabled**. Keep the build at **0 warnings**.
- **Core stays free of Godot types** so it unit-tests without an engine. The test
  project links those files in directly (`<Compile Include="../Core/...">`)
  rather than referencing the game project, so anything that pulls in Godot
  cannot be tested there. `VoxelPalette` exists solely to keep `VoxelType` clean.
- The test tree is excluded from the game assembly via `<Compile Remove="Tests/**/*.cs" />`,
  and deliberately kept out of `VoxelGame.sln` so the Godot editor's build does
  not drag xunit along.
- Meshers emit **unit-cube coordinates**. World scale (`VoxelSize * 2^Lod`) is
  applied on the `MeshInstance3D` transform and nowhere else — this is what lets
  one mesher serve every LOD level (PLAN.md §6.2).
- Worker-thread code touches **no Godot API** (PLAN.md §4); plain `float[]` /
  `int[]` only. Pure structs like `Vector3` / `Color` are fine.

## Phase status

- **Phase 0 — Toolchain proof: done.** Builds from `dotnet` and from Godot's own
  MSBuild integration; scene loads, `_Ready` fires, free-fly camera works.
- **Phase 1 — Voxel data model and first cube: done.** 39 unit tests green.
  One 8 m chunk renders with correct outward normals and material layering.
  **Naive mesher baseline: 4996 quads / 9992 tris for the demo chunk.**
- **Phase 2 — Greedy meshing with AO: done.** 54 unit tests green.
  Same chunk: **1437 quads / 2874 tris, 71.2% fewer than naive**, and faster
  (~7 ms vs ~20 ms). A flat floor with one wall on it meshes to 34 quads.
  AO verified by A/B diff, not by eye — it darkens a one-voxel band at the wall
  foot and leaves the rest of the floor untouched, which is what proves the merge
  key is not smearing shading across merged quads.
- **Phase 3 — Terrain generator: done.** 91 unit tests green. A 5×5 column grid
  (400 chunk slots, 128 m tall) generates in ~50 ms; **286 uniform air + 74
  uniform stone + 40 meshed, so 10% of the volume does any work** and the
  underground never allocates. 27,765 quads in ~210 ms, single-threaded.
  Seamlessness verified by A/B, not by eye: meshing the grid with the neighbor
  lookup vs. without suppresses **2,526 interior border quads (8.3%)**, which is
  what proves the padded snapshots are reading real neighbors. Ground-level render
  shows no cracks, walls or holes across any chunk border.
  ~~`ambient_light_energy` is now **0.35** in `Main.tscn` — at the default the sky
  washed the palette out to pastel and the baked AO stopped reading entirely.~~
  **Corrected in phase 5.1: that value is inert and always was** (see the gotcha
  above — `ambient_light_sky_contribution` is 1.0, so Godot ignores the energy
  entirely; measured). Whatever fixed the wash-out in phase 3, it was not this. The
  pastel cast is simply what full-sky ambient gives, and it is unchanged from
  phase 3 through 5.1 to within ±2% of terrain brightness, A/B measured. To change
  the ambient level, change the sky's luminance.
  Terrain shaping was swept numerically, not eyeballed. The raised-relief pass
  now occupies 24–101 m of the 128 m world — 77 m of relief, up from 22 m — at a
  measured mean slope of 0.341 voxels per voxel. Scaling wavelength with amplitude
  is load-bearing: raising amplitude alone produced 0.327% blocked approaches;
  the shipped shape leaves only 0.006%. Its worst one-column step is 3 voxels
  against the current `SoilDepthVoxels` margin of 8 (raised from 6 when blended
  wet-biome soils landed). That margin, not universal walkability,
  is the invariant: skipping uniform-stone chunks is sound only while the worst
  step stays below it, and `TerrainGeneratorTests` asserts that.
- **Phase 4 — Streaming and threading: done.** 99 unit tests green. 10 worker
  threads, load radius 8 chunks as a **disc** (a square's corners sit 1.41x the
  view distance out, a third more columns for terrain you cannot see), jobs and
  data retained through radius 10. Cancelling jobs at radius 9 while keeping their
  request records to radius 10 was fixed in phase 5.2: returning toward one of
  those cancelled columns could otherwise leave it permanently unmeshed.
  **3 minutes / 4320 m of straight-line flight: p50 = p95 = p99 = 6.9 ms, max
  7.1 ms, 0 frames over 33 ms across 25,489 frames.** Memory flat — managed
  −0.2 MB/min, resident +0.7 MB/min (the +4.7 MB/min seen at 60 s is warm-up
  retention plateauing, not a leak). Loaded set stable at 292 columns / 4,111
  chunks / 317 mesh nodes, and **uploads − evictions == mesh nodes exactly**,
  which is the check that catches a node leak.
  The upload cap is *not* currently the binding constraint: flight uses ~17% of
  it, and removing it entirely costs only ~11 ms on the worst warmup frame. The
  pipeline is generation-bound at radius 8. Expect that to change with LOD.
  Known cosmetic issue, not phase 4: `VoxelPalette` Sand has a max channel of
  0.84 against 0.56 for everything else, so beaches clip to near-white once sun
  and ambient are added. Sand is 17.8% of the surface — measured, so the material
  rule is right and only the color is too hot.
- **Phase 5 — The player: done.** 118 unit tests green. `CharacterBody3D` with a
  1.8 m capsule, named input actions in `project.godot`, collision built only
  within 3 chunks from **the triangles the mesher already produced** —
  `ChunkRender` keeps the vertices and indices after upload (~50 KB/chunk; the
  normals and colors stay with the `ArrayMesh`) so nothing is meshed twice and
  nothing is read back off the GPU mid-frame. Spawn waits for a real body under
  the spawn column, then rides a raycast down onto it.
  **60 s / 436 m of sprinting: 91% of the distance full speed would cover, worst
  sink 0.025 m, 63 m climbed, all 14 jumps registered, p50 = p95 = p99 = 6.9 ms
  over 8,208 frames.** (91% rather than 100% is the climb paying for itself: the
  path up a step is longer than the ground it covers, so uphill is honestly slower
  than flat.) The phase 4 flythrough is unchanged at max 7.1 ms, and
  `uploads − evictions == mesh nodes` still holds.
  ⚠️ **This entry also claimed "0 of 59 seconds stalled". Corrected in 5.1: that
  was one lucky run reported as a property.** `--walk` is **not deterministic
  run-to-run** — collider availability depends on worker-thread timing, a
  different collider arrival changes the path, and the walk jumps on elapsed
  distance so the divergence compounds. Measured over 9 runs of the phase 5 build:
  distance 87–91%, and **3 of 9 runs stall** for 2–3 seconds in a hard climb.
  Judge a walk change against a **sample**, not a run.
  **Every phase 5 bug was invisible in a screenshot and obvious in `--walk`.** In
  order: the step probe descended onto the riser it was climbing (probe shorter
  than the capsule radius — the capsule's lowest point is under its center, so it
  must reach *past* the face); lifting without advancing left the body hovering
  and falling back (0.44 m hop per 0.25 m step); the 45° floor angle rejected
  ledge edges (see gotchas); and a velocity-derived probe stopped detecting walls
  once `move_and_slide` had zeroed the velocity, dead-stopping the player for a
  full second on climbable ground.
  **A step is walked, not taken.** The destination has to be forward as well as
  up — a capsule cannot rest on a ledge until its center is over one — but moving
  it there in a single tick is 0.35 m along and up to 0.67 m up, 2.6x what a tick
  of sprinting is worth, and on a fine staircase that fires on *every* tick.
  Reported as "walking up feels like teleporting", and no amount of camera
  smoothing survives it: the smoothing saturated and passed 147 mm per frame
  straight through. Covering the same line over the two or three ticks it would
  take to walk that far costs nothing, and it settles the speed question without
  bookkeeping — an earlier "step debt" throttle existed only to stop stairs being
  a shortcut. Interpolating the body kinematically clips the riser corner by a
  couple of centimeters for those ticks, which is where the 0.025 m of sink comes
  from. The metrics that catch a regression here are **body worst tick** (1.1x a
  tick's nominal movement; it was 2.6x) and **eye per frame while walking**.
  Two smaller things the walk test found: jumps asked for mid-climb were
  swallowed until the climb was made interruptible, and the remaining per-frame
  eye movement is the 60 Hz/144 fps mismatch, not the player (see gotchas).
  `StepHeightMeters` is **0.8, not Minecraft's 0.6**, chosen from measurement — a
  choice made against the terrain, and the one number here worth re-checking if
  terrain shaping changes. `TerrainWalkabilityTests` histograms the rise a walker
  meets over one probe length. With localized landforms, 94.080% is within one
  voxel, 98.807% within two, 99.584% within three, and 0.416% exceeds the step
  allowance. That nonzero tail is intentional: not every mountain face needs to
  be walkable.
  The test guards against ordinary terrain becoming broadly impassable; it does
  not require the worst sample in the world to fit under the player's step.
  `CollisionBuildsPerFrame` is **1**: a `ConcavePolygonShape3D` over a chunk costs
  2.0 ms mean / 11.8 ms worst, far more than a mesh upload, and 2 per frame put
  three frames over 33 ms in a minute. Demand is ~9/s against 60/s of capacity.
  Known, not currently costly: each build allocates a ~103 KB faces array, which
  is over .NET's 85 KB large-object threshold, so ~54 MB/min goes to the LOH and
  drives ~16 gen-2 collections a minute. No frame over 33 ms in the runs above,
  but pool the array if that ever changes.
- **Phase 5.1 — Sky, weather and the day cycle: done.** 157 unit tests green.
  One phase value drives the sun, moon, sky colors, fog and ambient; one *wetness*
  value drives cloud coverage, sun energy, fog density and the rain. Clouds are
  blocky and greedy-meshed but live **outside the voxel grid** — their own 5×5
  treadmill of 256 m tiles at **8 m voxels**, which is the project's first geometry
  at a coarser voxel scale and a deliberate rehearsal for LOD: **the mesher needed
  no change at all**, only the scale on the tile transform, which is exactly what
  PLAN.md 6.2 promises.
  **3 min / 4320 m flight: p50 = p95 = p99 = max = 6.9 ms over 25,491 frames, 0
  over 33 ms** — phase 4's max was 7.1 ms, so the sky costs nothing measurable.
  292 columns / 4111 chunks / 317 mesh nodes unchanged, `uploads − evictions ==
  mesh nodes` still holds, resident drift +0.3 MB/min. Clouds over that run: 303
  tile builds, 19 live, **0.40 ms mean / 2.59 ms worst on the main thread**.
  **Both real bugs were invisible in a single still frame and obvious the moment
  twelve frames were laid side by side, which is what `--daycycle` is for.**
  (1) The sky's radiance map is baked once, so midnight rendered as a black sky
  over a brightly sunlit landscape — see the gotcha above. (2) Zeroing the sun's
  energy at elevation 0 to dodge shadow acne made sunrise the worst-looking minute
  of the day: nothing warm lit the ground, so the world came out *blue under an
  orange sky*. Acne belongs to the shadow, not the light — the energy band now
  straddles the horizon (~43% at touchdown) and only the shadow is gated.
  Three smaller things measurement caught: cloud tile meshing costs ~7 ms whatever
  the content (the greedy sweep is content-independent), so it moved to a worker
  and main-thread cost fell **6.29 → 1.19 ms mean**; the weather and cloud-density
  fields are gradient noise and never reach their nominal extremes, so both bands
  are set from measured percentiles or the heaviest storm caps at half strength;
  and a 0.04 m raindrop passing 0.5 m from the eye is 70 px of solid white, so
  rain looked like falling marble pillars until the drops went to 0.015 m.
  The deck is sized by **reach**, not looks. After the relief increase, the binding
  case is a player in the deepest valley, about 120 m below the deck; it first
  enters the frame roughly 305 m away. 8 m voxels buy 1,280 m of deck at the same
  25 draw calls that the original 2 m voxels spent on 320 m.
  Cloud meshing runs on a **dedicated `BelowNormal` thread, not the task pool** —
  the first version used `Task.Run`, which runs at normal priority and therefore
  preempts the ten chunk workers the player's collision shapes are waiting on. It
  was chased as a walk regression and turned out not to be one (see the phase 5
  correction above), but the convention stands on its own.
  **`--walk` was measured as a distribution, not a run:** 8 runs of 5.1 give
  87–91% distance with 3 stalling, against 9 runs of phase 5 giving 87–91% with 3
  stalling. Indistinguishable — which is how the phase 5 over-claim came to light.
  **The sun and the moon are cubes** (`Sky/SkyCube.cs`), not the sky shader's disc —
  real geometry parked 400 m along their direction and following the camera, so
  terrain and clouds occlude them and the sun sets behind a hill. Verified as an
  8-frame arc sheet: it visibly tracks across the sky. Three things it needed, all
  found by looking: fog disabled on the material (at 400 m clear-weather fog eats
  80% of it), per-face brightness baked into vertex colors (it cannot be lit for
  real — it *is* the light source, and a flat unshaded cube reads as a hexagon),
  and **different overdrive for the two bodies** — past ~1 the faces clip into a
  glowing blob with a six-sided silhouette, which is right for a sun and wrong for
  a moon, so sun 1.35 / moon 0.9. `--pitch` was added to photograph them at all;
  the previous entry here flagged the sun as unverifiable for exactly that reason.
  **Rain is rarer and falls only under thick cloud.** The wet band moved from 0.62
  to 0.70 of the weather field, taking it from raining ~11% of the time to ~3.4%.
  The cloud gate had a trap worth remembering: gating on the presence of *any*
  cloud is nearly a no-op, because by the time the weather is wet enough to rain the
  deck has closed over **81%** of the sky. Gating on cloud *thickness* (≥2 voxels)
  puts it at **36%** of the ground, and a 1440 m flight under a forced storm
  measures rain on 58% of frames at mean cover 0.51 — showers with edges, not a
  global effect. Intensity rides `AmountRatio`, the only one of `Amount`/`Emitting`/
  `AmountRatio` that does not restart the particle system.
- **Debug HUD: done.** `Tools/DebugHud.cs` installs a readable F3 overlay with
  live FPS/frame time, camera mode and chunk address, position/velocity/footing,
  player counters, clock/sun/wetness, streaming queues and mesh accounting,
  collider and cloud build timings, and managed/resident memory. It is visible in
  interactive play and hidden from unattended tools unless `--hud` is supplied.
  Its upper-right streaming panel has live view- and generation-distance spin
  boxes (Esc releases the cursor). View independently controls mesh visibility,
  fog and shadow reach; generation controls requested/cached terrain and may lead
  view. The UI enforces generation >= view, a collision-safe four-chunk generation
  minimum and a 16-chunk/128 m full-resolution cap. Any change forces a desired-set
  diff without requiring the camera to cross a chunk boundary.
- **Phase 5.2 — Overhangs and caves: done.** 175 tests green. `Noise` now has
  deterministic bounded 3D gradient noise/fBm; `CaveCarver` samples three fields
  on a 4-voxel trilinear lattice. Two broad fields carve on
  `a² + b² < 0.03²`, producing a sparse connected network rather than blobs; the
  third is anisotropic and folds only the bounded ±12-voxel surface band. The
  interval bound reduces corresponding lattice cells rather than one loose range
  for the whole chunk: **30 of 200 sampled chunks can contain a tunnel, 26
  actually do, and 12 contain a 0.75 m × 2 m passage**. End to end, **155 of 187
  deep chunks (82.9%) remain uniform stone and never allocate**.
  Ordinary carving keeps an 8-voxel ceiling and floor. The original mouth rule
  intersected a narrow tunnel with an unrelated rare overhang gate: its flood-fill
  test proved one voxel component reached daylight, but the resulting diagonal
  pinhole was neither discoverable nor guaranteed usable. Surface crossings now
  widen the same cave field from radius 0.03 to 0.05 and keep that widened throat
  for 4 m below the protected ceiling. The regression requires 0.5–2% of sampled
  surface columns to breach and floods the full 0.75 m x 2 m player volume from
  open sky to grounded deep-cave clearance, rather than flooding single voxels.
  Surface walkability is measured from generated topmost solids rather than the
  heightmap; the distribution regression remains green while preserving legitimate
  cliffs, overhangs and mouths instead of requiring every approach to be walkable.
  `ChunkManager.TryGroundBelow` makes walkthrough footing follow cave floors, and
  spawn parking clears the full overhang band. A single 20 s walkthrough aimed
  across the widened mouth covered 119 m, descended 3 m below its spawn level,
  held worst sink to 0.021 m and had no steady-state frame stalls.
  Streaming now counts active worker jobs when deciding that the world is settled,
  and cancellation shares the eviction radius so cancelled request records cannot
  leave permanent interior holes. The outer 64 m LOD0 boundary is hidden by depth
  fog from 42–61 m until section 6 supplies the planned distant rings.
  A terrain-shaping follow-up adds `TerrainFeatures`: hash-jittered compact
  plateaus, basins, ridges and terraced shelves spaced on 96 m cells, with
  20–32 m radii and 10–20 m of local relief. Shelf features blend toward their
  center's broad-terrain anchor instead of inheriting a rounded hill, while ridge
  crests follow the underlying range. Their supports cannot overlap, placement is
  seam-continuous, and the existing cave/overhang fields cut the resulting larger
  landforms. The eight-voxel classification slope margin and the measured
  walkability distribution both remain guarded by tests. Cloud geometry now
  ignores environment fog, keeping the 42–61 m ground mist below the 144 m deck.
  The pre-followup 60 s flight baseline was p50/p95 6.9 ms, p99 7.1 ms, max
  16.4 ms and zero frames over 33 ms. The one requested post-fix walkthrough held
  the same 6.9 ms steady-state p99 with zero stalls and 767 live mesh nodes, still
  inside the risk register's expected 600–1,100 range.
  A second `MacroLandforms` pass handles the scale the local primitives cannot:
  deterministic 480–680 m winding mountain chains and grand-canyon corridors on
  a non-overlapping 768 m placement grid. Ranges are 140–220 m wide with 35–50 m
  of peak-modulated lift. Canyons are 120–180 m rim-to-rim; they uplift their rim
  plateau before four short smooth step transitions descend through broad benches
  to a narrow river channel, so their dry walls retain 22.5–37.5 m of relief even
  around the world's ordinary 64 m elevation. World ceiling, dry-floor and biome
  affinity limits stay continuous, and a focused regression covers deterministic
  variety, dimensions, core relief and the eight-voxel classifier slope margin.
- **Phase 5.3 — Water: done.** 186 tests green. `VoxelType` behavior is now an
  explicit `IsOpaque` / `IsCollidable` / `IsFluid` flag table: terrain owns all
  opaque collision, clouds are opaque but non-colliding, and water is fluid only.
  `ChunkFill.Water` keeps wholly submerged open chunks uniform and allocation-free;
  mixed chunks fill only `surfaceY < y <= SeaLevelVoxels`, so caves below the
  authoritative heightmap remain dry. The measured seed has **15.6% open water**
  and 1,263 shoreline probes in the 1,024-voxel-wide census. Water generation already
  honors each chunk's LOD units, and a regression ensures the surface straddles a
  mixed chunk at all four planned levels, so section 6 will not expose distant
  seabed or need a separate ocean plane.
  `GreedyMesher` runs opaque and fluid passes over one padded snapshot. Both read
  AO from opaque voxels only; the fluid pass suppresses water faces against opaque
  banks and lake beds. Each rendered chunk owns opaque and optional transparent
  children, but only retained opaque triangles can enter collision. The water
  material is double-sided, depth-writing, alpha 0.55, and drawn after terrain.
  Above-water and underwater renders verify the flat translucent surface, visible
  underside and blue exponential underwater fog. `ChunkManager.VoxelAt` now gives
  the main thread the loaded-voxel lookup phase 6's DDA will reuse. Body and eye
  submersion are intentionally separate: the body gets 3 m/s swimming, drag and
  passive buoyancy while the eye alone switches fog; Space becomes swim-up.
  The single requested 20 s water-to-shore walkthrough crossed the open-water
  span with zero sink and held **6.9 ms steady-state p99 / zero stalls**, 607 live
  chunk renders and flat memory. It then exposed the disabled low-step probe on a
  rising seabed; the same fully checked land step probe now applies while swimming
  near the bottom. Per the one-run workflow, that follow-up was build/unit verified
  rather than hidden behind repeated walkthroughs.
- **Phase 5.4 — Biomes and plants: done.** 195 tests green. Temperature and
  moisture at 1,024 m plus broad relief at 1,280 m produce normalized weights for
  fourteen regions: Plains, Meadow, Forest, Woodland, Desert, Steppe, Savanna,
  Jungle, Taiga, Swamp, Tundra, Mountains, Badlands and Alpine. Terrain still
  evaluates one height function: amplitude, octave gain, soil depth, snow line,
  height offset and domain warp are continuously blended parameters. A separate
  180 m field varies terrain, soil, rock exposure and vegetation density inside
  each biome instead of making every forest or desert a copy. The measured worst
  change across one 0.25 m column is 0.000603 amplitude, 0.000129 gain, 0.005679
  soil voxels, 0.046548 height voxels and 0.000711 warp, so there is still no
  biome-border cliff.
  Appearance uses exactly 16 temperature/moisture tint bands in the greedy merge
  key; only 28 of 32,000 adjacent probe columns crossed a tint boundary. Snow is
  a real opaque/collidable voxel type. A 48 m selector turns the blended weights
  into connected cover patches: grass, moss, dry grass, podzol, mud, sand, red
  sand, gravel, exposed stone and snow all occur in the measured seed. That makes
  ecotones visibly mixed instead of one sharp material swap.
  Trees use one hash-jittered candidate per 6 m cell and every column scans the
  12-voxel canopy padding. A regression reproduces a border-crossing tree from
  both sides and proves a chunk generated alone is byte-identical after its 3x3
  neighborhood was generated. Trunks are 0.5 m thick; broadleaf, conifer, acacia
  and tall jungle canopies are solid volumes on a 4-voxel/1 m lattice. Their
  conservative tested ceilings are 468, 492, 444 and 468 quads against the
  500-quad limit. Trunks and leaves use
  the ordinary opaque collision mesh, so trunks block and canopy tops are floors.
  Grass, flowers, shoreline reeds, cave-floor mushrooms, dry grass, ferns and
  succulents are deterministic alpha-scissor cross-quads in a third,
  non-colliding mesh pass. Tree and ground-cover density are blended biome
  parameters and inherit the same internal-variation field.
  Placement is grounded against the final interpolated overhang/cave surface,
  not the primary heightmap: the first version left most vegetation floating by
  the several voxels separating those two surfaces. Accepted candidates now use
  an allocation-free global lattice sample that is bit-exact with chunk sampling;
  cave mouths with no surface in the bounded band reject the plant entirely.
  The forest render settled with 667 visible chunk nodes and showed continuous
  tinted land, solid crowns and small-plant cutouts. The one requested 20 s
  walkthrough held **6.9 ms steady-state p95/p99, 7.1 ms max and zero stalls**.
  Its straight-line bot hit solid trunks and therefore covered only 20%; it cannot
  steer around the obstacles this phase deliberately adds. The moving scene
  measured 850 chunk renders / 1,399 `MeshInstance3D`, with 651,908 opaque, 9,088
  water and only 7,716 foliage quads. The instance count is above the risk
  register's 600–1,100 signal, but measured frame time does not scale yet; keep it
  visible in the HUD and use the documented vertical-stack merge if LOD does not
  relieve it.
- **Terrain-scale follow-up: done.** 211 tests green. The vertical world is now
  256 m, with kilometre-scale mountain chains lifting 120–170 m and terraced
  canyon systems carrying 90–130 m of relief. Narrow cross-range fractures cut
  crest-to-crevasse relief above 190 m in the measured seed. The nearest sampled
  peak reaches 195.6 m above a cloud deck whose top is 168 m. Macro mountain
  envelopes blend from the ordinary 3 m overhang density band to broad 24 m
  folds, producing cliff shelves and true undercuts without making lowlands pay
  that generation cost. A padded height ring keeps uniform stone chunks beside
  abrupt drops eligible for meshing, so ultra-steep heightfield steps render as
  cliff walls instead of holes. The default spawn moved to the walkable southern
  shoulder at (0, 32) m with the new mountain rising ahead. One requested 10 s
  walkthrough climbed 57 m, held a 6.9 ms steady-state p99 with zero stalls, and
  intentionally encountered 17.1% blocked ticks on the mountain approach.
- Next: **phase 6** — world modification (DDA voxel raycast, brushes, dirty
  propagation to the neighbors whose padded snapshots just went stale).
