# Quarter-Meter Voxels — MVP Implementation Plan

A Minecraft-like voxel world at 4x the resolution: engine, terrain generator, player, and world modification.

| | |
|---|---|
| **Engine** | Godot 4.7.1.stable.mono.official (`a13da4feb`) | I:\Tools\Godot_v4.7.1-stable_mono_win64
| **Language** | C# / `net8.0` TFM, `rollForward: LatestMajor` |
| **Toolchain** | .NET SDK 10.0.203 (runtimes 8.0.26, 9.0.15, 10.0.7 present) |
| **Voxel size** | 0.25 m |
| **Chunk** | 32³ voxels = 8 m cube |
| **Phases** | 0 – 5, then 5.1 – 5.4, then 6 – 7, then LOD (section 6) |

---

## 1. The constraint that shapes everything

**"Like Minecraft but smaller voxels" is not a parameter change — it is the entire engineering problem.** Every design decision below exists to pay for it. Going from 1 m to 0.25 m voxels costs:

- **64x** the voxels per m³
- **16x** the surface quads to mesh
- **4x** the chunks per axis of view

The practical consequence: **you cannot have Minecraft's view distance at Minecraft's fidelity without level of detail.** The MVP therefore ships a short view distance (64 m) with distance fog, and LOD is the first thing built after it — see section 6, which is designed now and built after phase 5. Pretending otherwise is how voxel projects die at month three.

The other consequence is that single-voxel editing becomes fiddly — a 0.25 m cube is a pebble. **Brush-based editing (sphere/box with a radius) is an MVP requirement, not a nice-to-have.**

---

## 2. Decisions locked before writing code

These are the calls that are expensive to reverse later. Each one trades something real.

| Decision | Choice | Why | Rejected |
|---|---|---|---|
| Language | C# throughout | GDScript is too slow for greedy meshing at this voxel density; C# gives you `Span`, structs, real threads, and no engine rebuild. | GDScript; C++ GDExtension |
| Engine mod | None — pure C# on stock Godot | No MSVC or SCons installed, so a custom engine build is a multi-day detour before line one of gameplay. | Zylann `godot_voxel` module |
| Surface extraction | Greedy meshing, merge key includes AO | Collapses flat regions into few quads — the single biggest win at small voxel sizes. AO must join the key or merged quads shade wrong. | Naive per-face; marching cubes |
| Appearance | Vertex colors + baked AO | No atlas, no UVs, no texture bleeding, one material. At 0.25 m a stretched 16×16 tile looks worse than flat color anyway. | Texture atlas |
| Thread safety | Padded 34³ snapshot per mesh job | Copy chunk + 1-voxel border from neighbors up front (~38 KB), then mesh with zero locks and zero neighbor reads. | Locking neighbors during meshing |
| Chunk memory | Nullable array + uniform value | Most chunks are pure air or pure stone. Store one byte until first write, then materialize 32 KB. Kills the vast majority of memory. | Always-allocated flat array |
| Terrain noise | Pure C#, no Godot types | Zero marshalling per sample, trivially threadable, unit-testable without an engine. Deterministic from `(seed, worldPos)`. | Godot `FastNoiseLite` per voxel |
| **LOD structure** | **Nested clipmap rings, doubling** | **Each level is an independent chunk grid at 2x voxel scale. Constant cost per ring, far simpler than a sparse octree, and the mesher never learns LOD exists.** | **Sparse octree; linear ring spacing** |
| Player collision | `CharacterBody3D` + trimesh, near chunks only | Fastest route to "I can walk on it," and rigidbodies/props drop in later for free. Build shapes only within ~3 chunks. | Custom swept-AABB (see risks) |
| Edit targeting | DDA voxel raycast | Returns the exact voxel *and* the exact face normal for placement, works past the collision radius, unaffected by mesh seams. | Physics raycast against trimesh |
| Persistence | Per-chunk edit deltas | Terrain is deterministic, so save only what the player changed: `index -> value`. Regenerate and replay on load. | Serializing full chunks |
| Clouds | Own grid, outside the chunk data | They move. As voxels, every cloud column stops being uniform air, re-meshes on every drift step, and ends up in phase 7's edit deltas as terrain nobody touched. | Cloud voxels in the world; sky-shader clouds |
| Caves | Heightmap carved by a 3D field on an interpolated lattice | Keeps `HeightCache` classification, so phase 3's underground skip survives, and takes 45x fewer noise samples than per-voxel 3D. | Full 3D density terrain; per-voxel 3D noise |
| Water | A voxel type with its own mesh pass | A global sea-level plane can never hold a lake, a pool or a flooded cave mouth — each becomes a hand-built exception. A type is one enum entry and one pass. | Single sea-level quad; fluid simulation |
| Structures | Deterministic padded-column scan | Generation must stay a pure function of `(seed, key)`: ten workers, arbitrary order, constant eviction, and phase 7 replays deltas over a regenerated world. | Deferred writes into whichever neighbors are loaded |
| Biomes | Blend terrain *parameters*; switch nothing | Selecting a different height function per biome puts a cliff on every border. Blending weights is continuous by construction and costs a few multiplies per column. | Per-biome height functions chosen by type |

---

## 3. Constants — one file, all tunable

Put these in `Core/VoxelConstants.cs` on day one and never hardcode them anywhere else. You *will* be sweeping `VoxelSize` and `ViewDistanceChunks` against your frame time, and that experiment has to be a one-line change.

```csharp
VoxelSize            = 0.25f    // meters
ChunkSize            = 32       // voxels per axis -> 8 m cube, 32 KB raw
WorldHeightChunks    = 32       // 1024 voxels -> 256 m; macro peaks clear the clouds
ViewDistanceChunks   = 8        // LOD0 radius = 64 m
GenerationDistanceChunks = 8    // generated/cache radius; may lead view at runtime
MinViewDistanceChunks = 2
MinGenerationDistanceChunks = 4 // never smaller than the collision keep ring
MaxStreamingDistanceChunks = 16 // 128 m cap while every chunk is still LOD0
StreamingHysteresisChunks = 2   // cache/eviction ring beyond generation
MeshUploadsPerFrame  = 3        // hard cap - this is your anti-stutter dial
WorkerThreads        = Environment.ProcessorCount - 2

// LOD - see section 6. Leave at 1 until after phase 5, then raise to 4.
LodLevels            = 1        // 4 -> voxels of 0.25/0.5/1/2 m, 512 m total reach
LodFadeOverlap       = 0.10f    // ring fraction where both levels draw during cross-fade
```

Phases 5.1 – 5.4 add these. Same rule: one file, nothing hardcoded elsewhere.

```csharp
// 5.1 - sky, weather.  BUILT: these are the values it shipped with.
SecondsPerDay          = 1200     // 20 min, same as Minecraft
SunPeakEnergy          = 1.1f
MoonPeakEnergy         = 0.10f
SunArcTilt             = -0.35f   // leans the arc toward the camera's default facing
SunHorizonFade         = 0.12f    // sin(elev) where the sun is full strength and starts casting
SunHorizonBelow        = 0.10f    // ...and how far BELOW the horizon it still lights. See 5.1.
TwilightBand           = 0.25f    // sky/glow/warmth band either side of the horizon
ShadowMaxDistance      = 64f      // = view distance, not Godot's 100 m default
WeatherPeriodSeconds   = 480f
WeatherWetThreshold    = 0.62f    // both set from the field's MEASURED percentiles,
WeatherWetFull         = 0.78f    // not from its nominal [0,1] range - see 5.1
CloudAltitudeMeters    = 144f     // ordinary terrain below; macro summits pierce the deck
CloudVoxelMeters       = 8.0f     // 32x VoxelSize - reaches the deck from the deepest valley
CloudTileRadius        = 2        // 5x5 tiles of 256 m = 1280 m across
CloudThresholdClear    = 0.56f    // -> 26% of sky covered (measured)
CloudThresholdRain     = 0.42f    // -> 81% (measured)
CloudDensityFull       = 0.76f    // measured ceiling, not 1.0 - see 5.1
CloudDriftMetersPerSec = 1.5f
RainParticles          = 5000
RainFallSpeed          = 15f
RainBoxMeters          = 20f      // lifetime = box height / fall speed, no longer
RainDropWidthMeters    = 0.015f   // NOT 0.04 - rain falls through the camera, see 5.1
RainMinWetness         = 0.15f    // below this the weather is wet but nothing is drawn
RainCloudThicknessVoxels = 2      // rain needs THICK cloud, or it falls everywhere. See 5.1.
SkyBodyDistanceMeters  = 400f     // inside the 512 m far plane; terrain still occludes it
SunCubeMeters          = 26f      // ~3.7 degrees at that distance
MoonCubeMeters         = 18f
SunOverdrive           = 1.35f    // faces clip -> glowing blob, six-sided silhouette
MoonOverdrive          = 0.9f     // faces survive -> reads as a solid cube

// There is deliberately no ambient-light constant. `ambient_light_energy` is inert
// while `ambient_light_sky_contribution` is 1.0 (measured), so the ambient level IS
// the sky's brightness and the day cycle controls it by recoloring the sky.

// 5.2 - overhangs and caves
CaveLatticeVoxels      = 4        // 9^3 samples per chunk instead of 32^3
CaveWavelengthMeters   = 48f
CaveOctaves            = 1        // broad network; finer fields defeat the uniform-chunk bound
CaveThreshold          = 0.03f    // a²+b² < threshold² -> sparse, player-sized tunnels
CaveMouthRadius        = 0.05f    // widen the same tunnel field while it meets open sky
CaveMouthDepthVoxels   = 16       // keep the widened throat 4 m below the ceiling handoff
CaveCeilingVoxels      = 8        // >= SoilDepthVoxels, or caves open into grass fields
CaveFloorVoxels        = 8
OverhangBandVoxels     = 12       // bounded, so HeightCache.Classify survives
OverhangWavelengthMeters = 24f
OverhangVerticalWavelengthMeters = 6f
OverhangOctaves        = 2
OverhangStrength       = 1.7f     // clamp back to [-1,1], so the band stays sound
TerrainFeatureCellMeters = 96f    // sparse hash-jittered placement grid
TerrainFeatureJitterMeters = 8f   // hides the placement cells without overlap
TerrainFeatureRadiusMinMeters = 20f
TerrainFeatureRadiusMaxMeters = 32f
TerrainFeatureAmplitudeMinVoxels = 40f   // 10 m localized relief
TerrainFeatureAmplitudeMaxVoxels = 80f   // 20 m localized relief
MacroLandformCellMeters = 768f           // separate horizon-scale placement grid
MacroLandformLongRadiusMinMeters = 240f  // 480–680 m end-to-end corridors
MacroLandformLongRadiusMaxMeters = 340f
MountainRangeShortRadiusMinMeters = 70f  // 140–220 m wide
MountainRangeShortRadiusMaxMeters = 110f
MountainRangeAmplitudeMinVoxels = 140f   // 35–50 m lift
MountainRangeAmplitudeMaxVoxels = 200f
GrandCanyonShortRadiusMinMeters = 60f    // 120–180 m rim-to-rim
GrandCanyonShortRadiusMaxMeters = 90f
GrandCanyonDepthMinVoxels = 90f          // 22.5–37.5 m terraced cut
GrandCanyonDepthMaxVoxels = 150f

// 5.3 - water
WaterAlpha             = 0.55f
UnderwaterFogDensity   = 0.06f
SwimSpeed              = 3.0f
BuoyancySpeed          = 2.0f
WaterGravityScale      = 0.25f

// 5.4 - biomes and plants
BiomeWavelengthMeters  = 1024f    // a biome must be larger than the view distance
BiomeReliefWavelengthMeters = 1280f
BiomeVariationWavelengthMeters = 180f
BiomePatchWavelengthMeters = 48f
BiomeTintSteps         = 16       // quantized, or the greedy merge key stops matching
PlantSpacingMeters     = 6f
MaxPlantRadiusVoxels   = 12       // sets the padded scan: 56^2 columns, not 32^2
FoliageLatticeVoxels   = 4        // canopy snapped to 1 m
TreeQuadBudget         = 500      // asserted by a test, not aspirational
```

At these numbers a full view volume is 17×17 columns × 16 vertical = ~4,600 chunk slots, of which only the few hundred that actually straddle the terrain surface get meshed and drawn. Everything else is a single byte of "all air" or "all stone."

---

## 4. The chunk pipeline

Every chunk moves through these five stages in order. Stages 1–3 run on worker threads and touch **no Godot API**; stages 4–5 are **main-thread only** and must be budgeted per frame.

```
  [WORKER]        [WORKER]         [WORKER]        [MAIN]          [MAIN]
  Generate   ->   Snapshot    ->   Greedy mesh ->  Upload      ->  Collide
  ---------       ---------        -----------     ----------      ----------
  Pure C#         Copy self +      3 axis          ArrayMesh       Concave-
  noise ->        1-voxel          sweeps ->       .AddSurface-    PolygonShape3D
  byte[] or       borders into     float[]/int[]   FromArrays      .SetFaces,
  uniform         a 34^3 padded    with AO in      + attach        near chunks
  value.          buffer.          vertex          MeshInstance3D. only (LOD0
                  Lock-free        colors.         Capped per      only). Freed
  Deterministic   from here on.                    frame.          out of range.
  from seed+lod.
```

**The frame budget on upload is the most important line in the codebase.** Meshing being fast does not save you — draining a 400-chunk result queue in one frame is a half-second freeze. Drain at most `MeshUploadsPerFrame`, sorted by distance to the player, and let the rest wait.

Chunks that are uniform (all air, all stone) skip stages 2–5 entirely. They have no surface, so they produce no mesh and no node.

---

## 5. Build phases

Strictly sequential — each phase ends at something you can see or walk on, and the next one depends on it. Do not start phase *n+1* until the "Done when" of phase *n* is literally true on screen.

Four items below are marked **[LOD-ready]**. They cost about half an hour total now and save days of rewriting when section 6 lands. Do not skip them.

**Phases 5.1 – 5.4 are the world, not the engine.** They sit between the player and world modification because none of them changes the shape of the chunk pipeline — but each one adds voxel types, mesh passes and generation stages that phase 6's dirty propagation would otherwise have to be extended for, four separate times. Building them first means the edit path gets written once, against the finished voxel model. They are also where the 0.25 m constraint from section 1 bites hardest after meshing itself: a lacy tree canopy or a per-voxel 3D cave field will each cost more than everything built so far, and the phases below are largely about not paying that.

### Phase 0 — Toolchain proof

New Godot project at the repo root, C# solution generated, one `Node3D` scene, one script that logs on `_Ready`. A free-fly debug camera with mouse capture and WASD.

Verify the build actually round-trips before writing anything real: Godot 4.7.1 targets `net8.0` with `rollForward: LatestMajor`, and the 8.0.26, 9.0.15 and 10.0.7 runtimes are installed, so this should just work — but confirm it rather than discovering it in phase 4.

> **Done when:** you can fly around an empty scene with a build that compiles from the Godot editor.

### Phase 1 — Voxel data model and a first cube

Define `VoxelType` (Air, Stone, Dirt, Grass, Sand) with a color table. Write `Chunk` with the nullable-array-plus-uniform-value layout, and coordinate conversion helpers — world <-> chunk <-> local, with correct floor division for negative coordinates.

**[LOD-ready] Give the chunk key a level field now**, even though everything runs at level 0 until section 6:

```csharp
readonly record struct ChunkKey(int X, int Y, int Z, byte Lod);
```

Retrofitting a level into every dictionary, job, queue and lookup later is a genuinely miserable afternoon. Adding it now is one extra field that reads `0` everywhere.

Then render *one* hardcoded chunk with a deliberately naive mesher: for every solid voxel, emit the faces whose neighbor is air. Slow and ugly on purpose. It proves the array layout, the winding order, and the coordinate math.

> ⚠️ **Watch:** negative-coordinate floor division is the classic silent bug here. `-1 / 32 == 0` in C#, not `-1`. Write the helper once, unit-test it, never inline it.

> **Done when:** a single 8 m chunk of terrain-shaped blocks renders with correct outward-facing normals.

### Phase 2 — Greedy meshing with ambient occlusion

Replace the naive mesher. Sweep each of the three axes, build a per-slice mask, merge runs into maximal quads. Compute per-vertex AO from the three neighbors around each corner and fold it into the vertex color alongside the material color.

Add the padded 34³ snapshot now rather than later — it is what makes phase 4 threadable, and retrofitting it means rewriting the mesher's whole addressing scheme.

**[LOD-ready] Keep the mesher LOD-agnostic.** It reads a 32³ array and emits **unit-cube coordinates**; world scale is applied on the `MeshInstance3D` transform (`VoxelSize * 2^Lod`), never inside the mesher. Hold this line and one mesher serves every LOD level forever, unchanged.

> ⚠️ **Watch:** two adjacent quads with identical material but different AO must **not** merge. Include the four AO values in the merge key or you get shading smeared across whole walls.

> **Done when:** the same chunk renders with visibly fewer triangles and soft dark creases in the corners.

### Phase 3 — Terrain generator

Pure C# fBm noise, no Godot types anywhere in this file. 2D heightmap as the primary driver — a handful of octaves, plus domain warping so ridges stop looking like rolling blobs. Material by depth below surface: grass, then dirt, then stone, with sand near the water line.

The 2D-dominant approach matters: sampling 3D noise for all 32,768 voxels of a chunk is roughly 32x the work of sampling a 32×32 heightmap. Reserve 3D noise for a later cave pass where overhangs actually earn their cost.

**[LOD-ready] The height function takes a level from day one**, even if it ignores it at first:

```csharp
float GetHeight(int wx, int wz, int lod);   // octaves = BaseOctaves - lod
```

**[LOD-ready] Build `HeightCache`: a per-column heightmap plus its min and max.** You generate the 33×33 heightmap per column anyway; keeping `minH`/`maxH` alongside it costs nothing and buys the underground skip immediately:

- Chunk entirely below `minH` → mark uniform Stone. Never generate voxels, never mesh.
- Chunk entirely above `maxH` → mark uniform Air. Same.
- Only chunks straddling the surface do real work.

That is a couple of comparisons per chunk and it makes vertical depth nearly free — you could go 512 m down for almost nothing. It is also exactly what section 6's LOD shell logic needs later.

> **Done when:** a 5×5 grid of chunks generates a continuous, seamless landscape with no cracks at chunk borders, and chunks well below ground report uniform without ever allocating an array.

### Phase 4 — Streaming and threading

The `ChunkManager`: track the player's chunk position, compute the desired set
within `GenerationDistanceChunks`, diff it against the loaded set, and enqueue
load/unload work. A separate runtime `ViewDistanceChunks` hides warm generated
meshes outside the visible disc and drives clear-weather fog plus directional
shadow reach. F3 exposes both distances as live spin boxes; generation is always
at least view, both are capped at 16 chunks while the world is full-resolution
LOD0, and reducing generation preserves the two-chunk eviction hysteresis. Worker
threads pull jobs from a priority queue ordered by distance to the player;
finished meshes land in a concurrent result queue drained on `_Process` under the
per-frame cap.

Uniform chunks short-circuit: no mesh job, no `MeshInstance3D`, no entry in the render set. With the phase 3 height cache this is the majority of the view volume.

Free the mesh, the `MeshInstance3D`, and the chunk data on unload. Cancel in-flight jobs for chunks that left the view before they finished — a player sprinting in a straight line generates a lot of instantly-stale work.

> ⚠️ **Watch:** all Godot node and resource calls stay on the main thread. Workers produce plain `float[]` / `int[]` only.

> **Done when:** you fly in a straight line for a minute over generating terrain with no stalls and flat memory.

### Phase 5 — The player

`CharacterBody3D` with a capsule, gravity, jump, mouse-look, walk and sprint. Collision meshes built only for chunks within ~3 of the player, using the triangles the mesher already produced — do not mesh twice.

Spawn safety: raycast down from high above the spawn point and drop the player onto the surface only once the chunks under them have actually finished loading. Otherwise the player falls through the world on every launch.

> ⚠️ **Watch:** this is where quarter-meter voxels first bite. See the risk register on `move_and_slide` jitter over trimesh seams.

> **Done when:** you can walk over hills, jump, and never fall through a chunk boundary.

### Phase 5.1 — Sky, weather and the day cycle

Nothing in this phase touches the voxel data, the pipeline or the mesher's
output. That is the point of putting it first: it is the one block of world
building that cannot destabilize anything already measured, and it gives every
later phase a lit, moving world to be verified against.

**The day cycle.** `Sky/DayCycle.cs` drives everything off one phase value in
`[0, 1)`: the `DirectionalLight3D` rotation, its energy and color, the three
`ProceduralSkyMaterial` colors, and the environment's fog color and ambient
energy. The sun's transform in `Main.tscn` stops being authoritative and becomes
the noon reference.

> ⚠️ **Watch — this was the phase's flagship bug.** A `Sky`'s radiance map is baked
> **once** unless you set `sky.ProcessMode = Realtime`, and with a Sky ambient
> source that map is what lights the world. Recoloring the sky therefore recolors
> the *background* and leaves the terrain lit by the sky as it looked on frame one:
> midnight rendered as a black sky over a brightly sunlit landscape. It is
> invisible in any single still frame taken at one time of day, which is exactly
> what the contact sheet below exists to catch.

> ⚠️ **Watch:** `ambient_light_energy` is **inert** in this project and always has
> been — with `ambient_light_source = Sky` and `ambient_light_sky_contribution` at
> its default of 1.0, Godot ignores it (measured: an 11x change moved a render by
> 0.026 of 765 per pixel). **The ambient level is the sky's brightness**, so the day
> cycle controls it by recoloring the sky and there is no energy dial to reach for.
> The corollary matters for 5.2: "raise the ambient to light the caves" is not a
> thing that can be done.

Hold the sun's **shadow** off near the horizon — a directional light at a glancing
angle rakes shadows across the entire world and the acne is spectacular — but do
**not** hold back its light for the same reason. Zeroing the energy at elevation 0
is the obvious reading of "fade in at the horizon" and it makes sunrise the worst
minute of the day: with nothing warm lighting the ground, the terrain is lit only
by a blue-purple zenith while the fog takes its color from a bright orange horizon,
and the world comes out *blue under an orange sky*. Let the energy band straddle the
horizon (~40% at touchdown) and gate only the shadow.

Give the night its own second `DirectionalLight3D` at 180° with a low, cool energy
rather than recoloring the sun through zero — and give it its *own* curve, not the
sun's mirrored: the moon is at the sun's antipode, so a straddling band would light
the world twice through every sunrise and sunset. Set
`DirectionalShadowMaxDistance` to the view distance (64 m), not Godot's 100 m
default, or a third of the shadow map is spent past the fog.

Two more places where a nominal range is not the real one, and both look like
taste until measured. The **weather** field and the **cloud density** field are
gradient noise, which never approaches its nominal extremes: normalizing either
against a ceiling of 1 caps the world's heaviest storm at half strength and leaves
the thickest clouds unreachable. Set both bands off measured percentiles.

**You cannot verify a 20-minute cycle by watching it.** Two additions to the
`Tools/` surface, in the same spirit as `--shot` and `--walk`:

- `-- --time <0..1>` freezes the cycle at a phase.
- `-- --daycycle <n> <dir>` renders `n` shots at even phases across one day, so a
  sunrise is checked as a contact sheet instead of by staring out of a window.

> ⚠️ **Watch:** `--shot` must **pin the cycle to a fixed phase** unless `--time`
> overrides it. The A/B diff workflow in CLAUDE.md compares two renders pixel by
> pixel; a sun that moved between them makes every pixel differ, and the whole
> verification technique stops working.

**Clouds are blocky, greedy-meshed, and deliberately outside the voxel grid.**
They move — and in the chunk data that means every cloud column stops being
uniform air, gets streamed, gets re-meshed on every drift step, and eventually
lands in phase 7's edit deltas as terrain the player never touched. A separate
`Sky/CloudLayer.cs` owning its own buffers costs one class and disturbs nothing.

Build the slab as a `ChunkSize`-shaped buffer, a few voxels thick, thresholded
from 2D noise, and run it through `PaddedSnapshot` and `GreedyMesher`
**unchanged** — same AO, same merge, same code path, blocky clouds for free.
Drift is a **transform, not a re-mesh**: keep a 3×3 treadmill of tiles around the
player and re-tile only when it crosses a boundary.

**This is a free rehearsal for section 6.** The cloud voxel is 8 m — 32x
`VoxelSize` — and the only thing in the project that knows is the
`MeshInstance3D` transform. If the mesher needs so much as a flag to draw clouds
at a coarser scale, section 6.2's whole premise is wrong, and it is enormously
cheaper to discover that here than three phases into LOD. (It did not: the mesher
was untouched.)

Size the deck by **reach**, not by looks. From eye level the deck only enters the
frame at a horizontal distance of `(altitude - eye) / tan(halfFovY)`. The first
2 m deck stopped where it became visible; 4 m fixed that for the original terrain,
then the raised relief made a player in the deepest valley the binding case at
roughly 305 m. Doubling again gives 8 m voxels and 1,280 m across *at the same
25-node draw-call count*, where widening the treadmill to r=3 would have cost 49.

Mesh the tiles **off the main thread**, split where section 4 splits the world
pipeline. The greedy sweep costs the same ~7 ms on a three-voxel cloud slab as on a
full terrain chunk — it is 3 axes × 33 planes × 1024 cells whatever the content —
and 25 of those on the main thread is 25 hitching frames on every rebuild.
Generation and the snapshot stay on the main thread (~1 ms together); the snapshot
is a private immutable copy the moment it is built, so the worker shares nothing.

Keep clouds **opaque** for now. A translucent blocky mesh at altitude sorts per
object against the terrain and against itself, and transparency is a fight phase
5.3 already has to have. No cloud shadows either: at `CloudAltitudeMeters` the
shadow frustum would have to cover roughly twice the view distance, spending the
shadow map on sky to get a soft grey band on the ground. The cloud material also
disables environment fog: the depth mist is there to hide the finite ground ring,
not to rise through and erase sky geometry at 144 m.

**The sun and the moon are cubes**, not the sky shader's round disc — everything
else in this world is a cube. Real geometry parked a fixed distance along the
body's direction and following the camera, so it reads as being at infinity while
still being an object: **terrain and clouds occlude it**, and the sun genuinely
sets behind a hill. Two things it needs that are easy to miss: fog disabled on the
material (at 400 m even clear-weather fog eats 80% of it, and rain removes it
entirely), and per-face brightness baked into vertex colors — it cannot be lit for
real, because it *is* the light source, and an unshaded cube in one flat color
reads as a hexagon rather than a cube.

The sun and moon then want **different overdrive**, and there is no single value
that serves both. Past ~1 the faces clip together into a glowing blob whose
silhouette is still plainly six-sided, which is what a sun should look like; below
1 the baked shading survives and it reads as a solid object, which is what the
moon should look like.

**Rain is `GPUParticles3D` in a box that follows the camera**, drawing a small
elongated `BoxMesh` — blocky rain, literally. Three 4.7.1 specifics that each
cost an afternoon:

- **`LocalCoords` must be `false`.** With it true, in-flight particles are glued
  to the emitter, so the rain travels with the player instead of falling past
  them. It looks like the world is moving, not the weather.
- **Set `VisibilityAabb` explicitly**, sized to the emission box. The editor's
  "generate visibility AABB" is not available from code, and the default is
  derived from the emitter node — so the rain vanishes the moment you look up.
- **Lifetime = box height ÷ fall speed.** Anything longer and rain keeps falling
  below the world in a column the player drags around.

And one thing that is not an engine gotcha at all, just geometry nobody thinks
about: **rain falls through the camera**, so the nearest drops are centimeters away
and subtend a fixed *angle*. A drop 0.04 m wide passing 0.5 m from the eye is 70
pixels of solid white at 720p — the first attempt looked like falling marble
pillars. 0.015 m reads as a streak. Emit into a narrower box too (20 m, not 32):
drops that thin are invisible past ~15 m, so a wider box spends its particles on
rain nobody can see and leaves the rain you can see looking sparse.

**Gate emission three ways, and make the gates different in kind.** Wetness is
*weather* — is it raining anywhere. Sky above is *shelter* — one
`SurfaceHeightMeters(x, z)` lookup per frame against the camera's Y, which is what
stops rain falling through the roof of every phase 5.2 cave. Cloud cover overhead
is *place*.

That third gate is the one with a trap in it. Gating on the presence of *any* cloud
is nearly a no-op: by the time the weather is wet enough to rain, the deck's
threshold has already dropped and **81% of the sky is covered**, so "under a cloud"
means "almost everywhere". Gate on cloud **thickness** instead and rain falls on
36% of the ground — showers with edges you can walk out of. Sample it over a grid
the width of the emitter rather than at a point, in the deck's own drifting frame,
so a shower fades at its edges and travels with the cloud causing it. Vary the
intensity with `AmountRatio`: it is the only one of `Amount`, `Emitting` and
`AmountRatio` that does **not** restart the system, and cover changes every few
steps as a deck edge passes overhead.

**Weather is one value, not three effects.** `Sky/Weather.cs` runs a slow 1D
noise over time into a wetness in `[0, 1]` that simultaneously raises cloud
coverage, drops sun energy, lifts fog density and starts the emitter. Driving all
four from one number is the entire difference between "it is raining" and "three
unrelated things switched on."

Fold in the known cosmetic defect from phase 4 while the lighting is open:
`VoxelPalette` Sand has a max channel of 0.84 against 0.56 for everything else,
so beaches clip to near-white — and a day cycle multiplying light energy through
noon makes it worse. Fix the color, not the material rule; sand is 17.8% of the
surface and that fraction was measured.

> **Done when:** you can watch a sunrise as a contact sheet, blocky clouds drift
> overhead and read as clouds from the ground, rain starts and stops on its own
> and does not fall indoors — and `--fly 60` returns the same percentiles as
> phase 4.
>
> **Built.** See CLAUDE.md phase status for the numbers. Both bugs worth
> remembering were invisible in a single still frame and obvious the moment twelve
> of them were laid side by side: the stale sky radiance, and the sun that stopped
> lighting the world at the exact moment a sunrise becomes interesting.

### Phase 5.2 — Overhangs and caves

> **Built.** Three engine-free 3D fields are sampled on the 4-voxel lattice: two
> form the tunnel network and one anisotropic field folds the bounded surface
> band into overhangs. The configured cave field is deliberately broad and sparse:
> a 200-chunk lattice census finds 30 possible / 26 actually occupied chunks, and
> the end-to-end terrain census keeps **155 of 187 deep chunks (82.9%) uniform
> stone without allocating**. The original rare overhang-field gate was replaced
> after playtesting found no discoverable entrances: where the tunnel reaches the
> protected surface shell, the same two-field network widens from radius 0.03 to
> 0.05 and stays wide for 4 m below the ceiling handoff. A flood-fill regression
> now proves both open-sky/deep-network connectivity and floods the full 0.75 m x
> 2 m player volume through the throat rather than accepting a pinhole.
> The pre-followup 60 s flythrough held p50/p95 at 6.9 ms, p99 at 7.1 ms, max
> 16.4 ms and zero frames over 33 ms. After widening usable entrances, the single
> requested walkthrough kept a 6.9 ms steady-state p99 with zero stalls and 767
> live mesh nodes, within the risk register's expected 600–1,100 range.
> `TryGroundBelow` makes walkthrough footing follow generated voxels in caves, and
> F3 shows the same state live. Streaming cancellation now shares the eviction
> radius so a cancelled request cannot leave a permanent interior hole, active
> worker jobs participate in the settle condition, and depth fog hides the finite
> 64 m outer edge until section 6's LOD rings are built.
>
> A post-5.2 terrain-shaping pass adds sparse, deterministic plateaus, basins,
> ridges and terraced shelves. Each feature has compact hash-jittered support, so
> it creates a recognizable local landform instead of changing the whole world
> with another noise octave. Plateaus, basins and terraces blend toward a local
> height anchor to form real shelves; ridges follow the underlying range. The
> existing cave and overhang fields then cut these larger masses. The classifier's
> eight-voxel slope margin remains green, while the walkability census deliberately
> permits a 0.416% tail above the player's step allowance—cliffs are terrain, not
> a movement-system failure.
>
> `MacroLandforms` is a second, deliberately slower placement layer for forms
> that must dominate the horizon rather than one clearing. Its compact,
> hash-jittered 768 m cells place 480–680 m winding corridors. Mountain chains
> are 140–220 m wide, rise 35–50 m where world headroom permits, and modulate
> their crest into connected peaks and saddles. Grand canyons are 120–180 m
> rim-to-rim: their envelope first uplifts a plateau so the average-height world
> has enough dry vertical room, then four smooth step functions cut walls and
> broad benches down to a narrow river channel. Both profiles blend through zero
> at their compact support, remain continuous across placement cells, and are
> applied after local landmarks so those details do not flatten the macro shape.

The first phase where the world stops being a heightfield, and therefore the
first phase that can undo phase 3's economics. Phase 3 is cheap because
`HeightCache` decides whole chunks without touching a voxel — 286 uniform air +
74 uniform stone against 40 meshed, so 10% of the volume does any work. Naive 3D
noise invalidates every one of those decisions and costs 32x the samples on top.
Almost every design choice below exists to keep that census.

**Keep the 2D heightmap as the primary driver.** The surface stays `GetHeight`.
3D noise only *carves*, and — inside a bounded band — *bulges*. That keeps
`Classify` meaningful, keeps the phase 3 metrics comparable, gives phase 5.3 a
one-line definition of where water goes, and makes "caves at LOD0 only" (6.5)
fall out with no extra machinery.

**Carve on an interpolated lattice, not per voxel.** Sample the cave field on a
4-voxel lattice — 9³ = 729 samples per chunk against 32,768, a **45x saving** —
and trilinearly interpolate between the corners. Cave features are meters across;
per-voxel 3D noise at 0.25 m buys a marginally less regular wall for 45x the
generation cost. This is exactly the argument in 6.6, arriving one phase early.

**The lattice's min and max are the new `HeightCache`.** Build the 9³ lattice
first and reduce each corresponding 4³-voxel cell before writing a single voxel.
The cell-level reduce is tighter than one interval for the whole chunk: field A
approaching zero in one corner and field B in the opposite corner cannot create a
false positive.

- If every cell's interval has `a² + b² >= threshold²`, there is no cave anywhere
  in the chunk: it stays uniform stone, never allocates and never meshes.
- Anything else does real work and evaluates the trilinear reconstruction per voxel.

> ⚠️ **Watch:** this bound is only valid because the reconstruction is
> **trilinear**. Interpolating between lattice corners never leaves the range of
> those corners, so the min/max genuinely bounds the field. A smoother cubic
> filter overshoots its control points, the bound quietly becomes a lie, and you
> get holes in chunks that were classified solid — a bug that will look like a
> meshing fault and is not one.

**Two fields, not one — tunnels rather than swiss cheese.** A single field
thresholded near an extreme gives disconnected blobs. Two decorrelated fields,
carving only where *both* are near zero, gives the intersection of two surfaces,
which is a curve: a connected tunnel network you can actually walk through. Two
evaluations per lattice point, and after the lattice saving that is still ~20x
cheaper than one evaluation per voxel.

**Overhangs are a bounded band, on purpose.** Add a 3D term to the surface test
only within ±`OverhangBandVoxels` of `GetHeight`. Bounded means `Classify` needs
its margins widened by the band amplitude and nothing else changes. An unbounded
3D density surface means no heightmap, no classification, and the full 32x
generation cost — which is the trade phase 3 refused, and it should stay refused
until there is measured frame time to spend on it.

**Leave the surface alone except at deliberate mouths.** Keep at least
`SoilDepthVoxels` of clearance below the surface free of ordinary cave carving,
and a floor near bedrock. When the tunnel itself reaches that shell, widen its
two-field radius from 0.03 to 0.05 until it meets the outside and keep that radius
for 4 m below the ceiling handoff so standing clearance cannot pinch at the join.
Using the same field guarantees the opening continues into the network; the earlier
requirement that an unrelated recessed-overhang gate overlap it made the few
openings too narrow and hard to find. `TerrainGeneratorTests` separately assert the
floor, normal ceiling, a 0.5–2% surface-mouth band, open-sky/deep-network
connectivity and a full player-volume path through the throat.

Three consequences to **check rather than assume**, because all three are already
instrumented:

- `StepHeightMeters = 0.8` was chosen against the measured terrain, and CLAUDE.md
  names terrain shaping as the one thing that should trigger a re-check.
  `TerrainWalkabilityTests` histograms the rise a walker meets over one probe
  length; overhangs change that distribution. Re-run it and record the result,
  but do not tune the player to clear every rise: rare cliffs and overhang faces
  are legitimate obstacles. The regression is ordinary terrain becoming broadly
  impassable, not a nonzero blocked bucket.
- **`Walkthrough`'s footing metric used to compare the feet against `GetHeight`.**
  In a cave the feet are legitimately 20 m below it, so it now scans loaded voxel
  data downward and uses the first actual solid as ground, with the heightmap only
  as a fallback when data is unavailable.
- Spawn rides a raycast down onto the first real body, which lands it on a cave
  roof rather than inside the cave. That is correct; no change needed.

> ⚠️ **Watch:** caves will look flat and boring, and **the fix is not ambient
> light.** Ambient is 0.35 because that is what makes baked AO read at the
> surface; raising it to light the caves flattens the entire world above ground.
> Propagated light (section 9) is the real answer, and this phase is the argument
> for promoting it. A player-mounted `OmniLight3D` is a four-line stopgap and
> should be labeled as one.

Caves generate at LOD0 only (6.5), so a cave mouth visible at 70 m will vanish
when its chunk swaps level. Known, accepted, and cheap to live with — it is a
hole in a hillside at distance.

> **Done when:** you can walk into a hillside and come out somewhere else; the
> chunk census still reports the large majority of underground chunks uniform
> without allocating; and the phase 4 flythrough percentiles are unchanged.

### Phase 5.3 — Water

> **Built.** Water is the sixth generated voxel material and its behavior is
> separated into opaque, collidable and fluid flags. Fully submerged open chunks
> collapse to uniform water; mixed chunks fill strictly above the heightmap through
> sea level, leaving caves dry. The seed census measures 15.6% open water and
> 1,263 shoreline probes. One padded snapshot feeds opaque and fluid greedy passes;
> AO remains opaque-only and buried fluid faces are suppressed. Rendered chunks
> carry separate opaque and double-sided, depth-writing transparent children, but
> collision retains only opaque triangles. `ChunkManager.VoxelAt` drives blue
> underwater fog and the player's drag, buoyancy, 3 m/s swim state and swim-up.
> Water is already generated in every LOD's own units, and the sea surface is
> asserted to straddle a mixed chunk at all four planned levels, so phase 6 needs
> neither an LOD0 cutoff nor a fallback ocean plane. Above/below-water renders are
> green. The single requested 20 s water-to-shore walkthrough held 6.9 ms
> steady-state p99, zero stalls and zero sink; it found that the rising seabed also
> needs the normal checked low-step probe, which now applies while submerged.

**Water is a voxel type, not a plane.** A single global quad at sea level is
twenty minutes of work and is genuinely the right answer for an ocean — but it
can never hold a lake in a hollow, a pool on a plateau, or a flooded cave mouth,
and every one of those becomes a hand-built exception. A voxel type is one enum
entry and one meshing pass, and everything else follows.

**Solidity has to become a table first.** `IsSolid` is currently
`type != VoxelType.Air`, and water breaks it three ways simultaneously: it does
not collide, it does not occlude the terrain behind it, and it *does* occlude
itself. Replace the single predicate with flags:

| | Air | Stone / Dirt / Grass / Sand | Water |
|---|---|---|---|
| **`IsOpaque`** — occludes in the opaque pass; the only thing that casts AO | no | yes | no |
| **`IsCollidable`** — enters the collision trimesh | no | yes | no |
| **`IsFluid`** — occludes itself in the water pass | no | no | yes |

Do that refactor first, on its own, before any water exists. It is small and
mechanical now; phase 5.4 adds several more types that each want a different
combination of the three, and by then it is not.

**Two passes over one snapshot.** The mesher runs twice against the same
`PaddedSnapshot`: once with the opaque set, once with the fluid set. The sweep,
the merge and the AO computation are untouched — only the solidity test and the
face-skip rule change. Two details that are not obvious and both produce visible
artifacts:

- **AO always reads the opaque set, in both passes.** If water contributed
  occlusion, every shoreline would grow a dark rim and every lake bed would be
  shaded as though buried.
- **The water pass skips faces whose outward neighbor is opaque.** Otherwise the
  bottom of a lake emits a full sheet of downward-facing water quads buried
  inside the sand — invisible, and at 0.25 m there are a great many of them.

**Water is above the surface, never below it.** Fill at
`y <= SeaLevelVoxels && y > surfaceY(x, z)`, against the *heightmap* surface
rather than the carved voxels. That single rule means phase 5.2's caves never
flood, with no fluid simulation and no flood fill — the ocean is by definition
above the terrain surface and a cave is by definition below it. It is only
possible because 5.2 kept the heightmap authoritative.

The price: a cave mouth opening below the water line shows air behind an ocean
wall. It is rare, it is visible only if you go looking, and the fix — a
per-column flood fill seeded from the sea — is not worth an MVP.

**Uniform water is as cheap as uniform stone.** `ChunkFill` gains a `Water` case
for chunks entirely below sea level and entirely above the column's max surface.
It never allocates and never meshes — and skipping the mesh is *safe*, because
the chunk above a uniform-water chunk is either more uniform water or the chunk
that straddles the water line, which is `Mixed` and carries the surface quads.
There is no arrangement in which a uniform-water chunk has an exposed top.

**Rendering** is a second `MeshInstance3D` per chunk with a transparent material,
drawn after the opaque one. The Godot specifics that matter:

- `CullMode = Disabled` — the surface has to be visible from underneath.
- `DepthDrawMode = Always`. The default lets two water quads blend over each
  other, and the sea goes visibly darker wherever surfaces overlap.
- Transparency sorts per object, so two water surfaces at different heights can
  sort wrong. Coplanar sea does not care; a lake above the sea in the same view
  will occasionally flicker. Known, not worth solving.
- **Underwater is sold by the fog, not by the water.** When the camera's eye voxel
  is water, swap the environment fog color and raise its density. One voxel
  lookup per frame, and it does more than any amount of surface shading.

**The world query this phase needs is the one phase 6 needs.**
`ChunkManager.VoxelAt(worldPos)` — is my eye submerged, are my feet — is the same
lookup the DDA raycast walks voxel by voxel. Build it here, main-thread only, and
phase 6 starts with it already in place.

**Swimming** is a submerged state in `PlayerMotion`: gravity scaled down, a
buoyancy term toward the surface, a lower top speed, and jump becomes swim-up.
Collision needs no work at all — water is not collidable, so the trimesh built
from `ChunkRender`'s retained triangles never sees it.

> ⚠️ **Watch — this one reaches into section 6.** If water exists only at LOD0,
> the sea stops at 64 m and you stand on a beach looking out over exposed seabed.
> The cheap answer is cheap precisely because sea level is globally flat: one
> large quad at `SeaLevelVoxels` covering the outer rings, with LOD0 water drawn
> over it. Decide it now. Discovering it midway through LOD is what turns section
> 6 into a rewrite.

> **Done when:** you can walk down a beach and swim out into the sea; the surface
> reads as a plane from above and from below; caves under the water line are dry;
> and the flythrough percentiles hold with a second transparent surface per chunk
> in the frame.

### Phase 5.4 — Biomes and plants

Two halves in a fixed order. Biomes decide what grows and where, so biomes land
first and get verified on their own before a single tree exists.

#### Part A — biomes

Three very-low-frequency 2D fields — temperature, moisture and broad relief — are
looked up in a Whittaker-style table: Plains, Meadow, Forest, Woodland, Desert,
Steppe, Savanna, Jungle, Taiga, Swamp, Tundra, Mountains, Badlands and Alpine.
Beaches already fall out of height against sea level and are not a biome. Sample
at a wavelength an order of magnitude beyond the view distance — around 1 km —
so that a biome is a place you travel through rather than a patch you step over.
A slower 180 m variation field changes the expression of a biome (roughness,
soil, rock exposure and vegetation density), while a 48 m field selects connected
surface-material patches. These fields vary a biome internally without replacing
the continuously blended large-scale identity.

> ⚠️ **Watch:** **blend the parameters, never switch the type.** The classic
> border artifact is a cliff where a low-amplitude biome meets a high-amplitude
> one, because the height function changed discontinuously across a single column.
> Compute biome *weights* per column, lerp the terrain parameters — amplitude,
> gain, soil depth — and then evaluate **one** height function with the blended
> parameters. Continuous by construction, and it costs a handful of multiplies on
> a per-column path that already exists.

**Per-biome color is free, and that is the phase 2 appearance decision paying
off.** Appearance is vertex colors, so a biome tint is a different `Color` handed
to the mesher: no atlas, no shader, no second material, no seams.

> ⚠️ **Watch:** **a continuously varying tint destroys greedy meshing.** Color is
> in the merge key. Give every column its own slightly different green and no two
> quads ever merge again — the flat-region collapse phase 2 bought, 71% fewer
> quads, is simply gone. **Quantize the tint** to a small number of steps (start
> at 16 and measure) so large regions share exactly one color. The metric is
> phase 2's: quads per meshed chunk against the 1,437 baseline. If tinting costs
> more than a few percent, the quantization is too fine.

Snow is a voxel type rather than a tint — above the snow line it changes what the
surface *is*, and it wants its own palette entry and its own material rule.

> **Part A done when:** you can walk from grassland into desert and the transition
> is a gradient in both material and terrain shape with no border cliff, and quads
> per meshed chunk are within a few percent of the phase 2 baseline.

#### Part B — plants

**Section 1's constraint arrives here in the one place where the obvious
implementation is catastrophic rather than merely expensive.** A Minecraft oak is
5 blocks tall. At 0.25 m, a real 8 m tree is 32 voxels tall with a 2-voxel trunk
and a canopy 5 m across — roughly 3,300 voxel cells. Fill that canopy the way
Minecraft does, lacy with gaps, and about half of those cells are leaves with
three faces exposed each: **~5,000 quads for one tree, against 1,437 for an
entire meshed chunk today.** Greedy meshing cannot merge any of it, because there
is nothing flat to merge.

Three answers, all of them in from the start:

1. **Solid canopies.** A leaf volume with no interior gaps collapses to a handful
   of quads instead of thousands. At 0.25 m a solid blob reads as a tree; voxel
   confetti reads as noise. The cheap version is also the better-looking one.
2. **A coarse foliage lattice.** Snap the canopy to a 0.5–1 m grid — the same
   trick as the clouds in 5.1 and the cave lattice in 5.2, and by this point it
   should be a reflex. 4–16x fewer quads, and the tree stays legibly blocky.
3. **A quad budget with a test behind it.** Pick a per-tree ceiling — 500 quads,
   a third of a chunk, is a reasonable start — and assert it. Density then follows
   from the budget rather than from taste.

**Trees cross chunk borders, and there is exactly one way to do that here.**
Generation must stay a pure function of `(seed, ChunkKey)`: it runs on ten
workers in arbitrary order, chunks are evicted and regenerated constantly, and
phase 7 replays edit deltas over a world it assumes regenerates identically.

- **Scan a padded column region.** When generating a chunk, evaluate plant
  placement for every column within `MaxPlantRadiusVoxels` of it and write only
  the parts that land inside. A 3 m radius means scanning 56×56 columns instead
  of 32×32 — 3x the *placement tests*, which are a hash and a compare, not noise
  samples. Nothing else in the pipeline changes.
- **Reject deferred writes outright** — generating a tree into whichever
  neighbors happen to be loaded at the time. The result depends on load order, it
  desynchronizes on eviction, and it silently breaks persistence. It is the
  standard way a voxel project acquires a class of bug it never fully fixes.

Placement is a hash, not noise: one candidate per cell of `PlantSpacingMeters`,
jittered inside its cell by a hash of `(seed, cellX, cellZ)`. O(1) per cell, no
rejection sampling, naturally spaced, trivially reproducible from either side of
a chunk border.

**Small plants are cross-quads, not voxels** — grass tufts, flowers, reeds at the
5.3 waterline, mushrooms in the 5.2 caves. Two crossed quads with alpha scissor,
emitted into a third `MeshData` per chunk and never touched by the greedy sweep.
They must not collide and must not occlude, which the flag table from 5.3 already
covers.

> ⚠️ **Watch:** that makes **three `MeshInstance3D` per surface chunk** — opaque,
> water, foliage — against a risk register whose top entry is already draw calls.
> It is survivable because only surface-straddling chunks (about 10%) carry water
> or foliage at all. Measure the node count; do not trust the 10%.

> **Part B done when:** a forest has trees with trunks you can walk around and
> canopies you can stand on; **generating a chunk in isolation produces
> byte-identical voxels to generating it inside a grid** — the one test that
> catches every cross-border structure bug; quads per forest chunk stay inside
> budget; and the flythrough percentiles hold.

### Phase 6 — World modification

Amanatides–Woo DDA raycast from the camera, stepping voxel to voxel out to ~8 m, returning the hit voxel and the face normal. Break sets the voxel to Air; place sets the neighbor across the hit normal to the held material — refusing if it would intersect the player's capsule.

Brushes from the start: radius 0 (single), 2, and 4, sphere and box. Then a wireframe preview of the affected region, because at this scale you genuinely cannot tell which pebble you are aiming at.

On edit, mark the chunk dirty and re-mesh at top priority. **If the edit touches a border voxel, mark the neighboring chunks dirty too** — their padded snapshots are now stale and they will show holes or floating faces otherwise. A radius-4 brush can dirty all 26 neighbors.

> **Done when:** you can carve a tunnel through a hill and build a bridge out the other side, with no seams left behind.

### Phase 7 — Persistence

Per-chunk edit deltas as `Dictionary<int, byte>`, region-filed into buckets of 16×16 chunks so you are not opening thousands of tiny files. On load: generate from the seed, then replay the delta over it. Save the seed and player transform alongside.

Flush dirty deltas on unload and on a timer, not only on quit — a crash should cost seconds of building, not a session.

> **Done when:** you build something, quit, relaunch, and it is exactly where you left it.

---

## 6. Level of detail

**Build this after phase 5, not before** — you need to be walking at ground level to tune the ring radii and to judge whether the seams actually read. But it is designed here because four phase 1–4 decisions depend on it.

### 6.1 Why it is worth it

For heightfield terrain, visible surface area within radius R scales as R², so quads in a ring = area ÷ voxel_size². Halving the resolution merges **8** voxels of volume but produces **4x fewer surface quads** — and quads are what cost you.

Pair each doubling of voxel size with a doubling of radius and something elegant happens:

| Level | Voxel size | Chunk world size | Ring (r = 64 m) | Quad cost |
|---|---|---|---|---|
| LOD0 | 0.25 m | 8 m | 0 – 64 m | 1.00 C |
| LOD1 | 0.50 m | 16 m | 64 – 128 m | 0.75 C |
| LOD2 | 1.00 m | 32 m | 128 – 256 m | 0.75 C |
| LOD3 | 2.00 m | 64 m | 256 – 512 m | 0.75 C |
| | | | **512 m** | **3.25 C** |

**Every level costs the same 0.75 C** — ring area grows exactly as fast as quad density falls. You get **512 m of view distance for 3.25x the cost of 64 m**. Reaching 512 m without LOD would be 64x, so LOD is roughly **20x cheaper for the same distance**.

Do not use linear ring spacing (`r, 2r, 3r`). An LOD3 ring covering only 3r–4r gives up 8x fidelity to save 0.11 C — full ugliness for almost no saving. Doubling is the sweet spot.

It also fixes the draw-call risk in section 8: an LOD3 chunk covers 512x the volume of an LOD0 chunk, so the distant rings add very few draw calls.

### 6.2 Structure: clipmap, not octree

Nested boxes. Each level is its own independent chunk grid; you keep only the shell of it not covered by the finer level inside. `LodClipmap.cs` owns ring membership and level selection.

The trick that makes it cheap: **keep 32³ voxels per chunk at every level — only the voxel scale changes.** Chunk world size goes 8 → 16 → 32 → 64 m. Because the phase 2 mesher emits unit-cube coordinates, it needs no changes at all; the scale lands on the `MeshInstance3D` transform.

### 6.3 Seams — the actual hard part

Where a 0.25 m chunk meets a 0.5 m chunk the surfaces do not line up and you see vertical slivers of sky through the ground.

**Use skirts.** At each chunk's horizontal borders, extend the boundary quads downward by one voxel of the *coarser* neighbor's size. One extra row of quads per border, ~20 lines in `Skirts.cs`, invisible in play. This is what shipped games do. Transvoxel and proper stitching are aimed at smooth marching-cubes terrain; for cubic voxels they are not worth the complexity.

For the **pop** when a chunk swaps level, Godot gives it to you free — all three confirmed present in 4.7.1:

```csharp
meshInstance.VisibilityRangeBegin   = ringNear;
meshInstance.VisibilityRangeEnd     = ringFar;
meshInstance.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
```

Overlap adjacent ranges by `LodFadeOverlap`. Keep the band narrow — both meshes draw inside it.

### 6.4 Downsampling rule

When merging 8 voxels into 1, **do not take a plain majority including air** — terrain erodes half a voxel per level and you get holes. Instead:

1. **Any solid child → solid.** Bloat is far less objectionable than holes.
2. **Material = most common among the solid children**, ties broken toward the topmost. Keeps grass on top instead of stone bleeding through at distance.

### 6.5 Below the surface

The good news: **the greedy mesher already emits zero faces for fully-enclosed regions.** An all-stone chunk produces an empty mesh. Underground costs nothing to render, at any level.

So underground is a *generation* problem, not a rendering one — and phase 3's `HeightCache` min/max already solves it. Which means:

**Distant levels need no underground data at all.** The player cannot dig at 400 m, so LOD2+ stores only the surface shell: everything below is implied solid, everything above implied air.

The one thing that breaks the "solid below the surface" assumption is caves. The fix falls out naturally: **generate caves at LOD0 only.** They are invisible at distance anyway, and 3D noise is the most expensive generation step — so you skip it exactly where you can least afford it.

### 6.6 The gotcha that will bite you: noise aliasing

For coarse levels, **do not generate at full resolution and downsample** — that costs full-res generation everywhere and defeats the entire point. Sample the noise directly at the coarse grid spacing.

But naive coarse sampling **aliases**: high-frequency octaves fold into low-frequency garbage, distant terrain shimmers as you walk, and transitions pop hard because coarse-sampled noise ≠ the average of fine-sampled noise.

The fix is to mipmap the noise function itself — **drop octaves whose wavelength falls below the level's Nyquist limit**, roughly anything finer than `2 * VoxelSize * 2^lod`. That is what the `lod` parameter on `GetHeight` is for. It kills the aliasing, smooths the transitions, *and* makes generation another 4^L cheaper.

This is the single highest-value detail in this section.

### 6.7 What not to build

- **Frustum culling.** Godot already culls every `VisualInstance3D` against its AABB, for free. And cull by frustum but *load* by radius — loading by frustum means turning 180° stalls the game.
- **Occlusion culling.** `OccluderInstance3D` exists but needs baked occluders. Wrong fit for terrain that changes when you dig.
- **`ImporterMesh.GenerateLods`.** It is a triangle decimator. It would smear the blocky aesthetic and reduces no voxel data.

---

## 7. Project layout

```
VoxelGame/
  project.godot
  VoxelGame.csproj
  PLAN.md
  Core/
    VoxelConstants.cs      // every tunable number
    VoxelType.cs           // enum + opaque/collidable/fluid flags (5.3) + color table
    Coords.cs              // world <-> chunk <-> local, floor-safe
    ChunkKey.cs            // (X, Y, Z, Lod) - Lod from day one
    Chunk.cs               // nullable array + uniform value
  World/
    ChunkManager.cs        // streaming, job queue, frame budget, VoxelAt (5.3)
    ChunkJob.cs            // generate / mesh work items
    LodClipmap.cs          // ring membership, level selection, fade ranges
    WorldEdit.cs           // brushes, dirty propagation
    ChunkStore.cs          // region files, edit deltas
  Meshing/
    GreedyMesher.cs        // 3 axis sweeps, AO merge key, unit-cube output
    MeshPass.cs            // opaque / water solidity + face-skip rules (5.3)
    PaddedSnapshot.cs      // 34^3 lock-free copy
    FoliageMesher.cs       // cross-quads for tufts and flowers (5.4)
    Skirts.cs              // border skirt quads to hide LOD seams
  Gen/
    Noise.cs               // pure C# fBm, no Godot types
    HeightCache.cs         // per-column heightmap + min/max, octaves by LOD
    TerrainGenerator.cs    // heightmap -> materials
    CaveCarver.cs          // 3D lattice, min/max reduce, trilinear carve (5.2)
    BiomeTable.cs          // temperature/moisture -> blended terrain parameters (5.4)
    PlantPlacer.cs         // hashed jitter grid over a padded column region (5.4)
    TreeBuilder.cs         // trunk + solid canopy on a coarse lattice (5.4)
  Sky/
    DayCycle.cs            // sun, moon, sky colors, fog, ambient - one phase value (5.1)
    CloudLayer.cs          // own grid, greedy-meshed, 5x5 treadmill, 8 m voxels (5.1)
    Rain.cs                // GPUParticles3D box that follows the camera (5.1)
    Weather.cs             // one wetness value driving all four effects (5.1)
  Player/
    PlayerController.cs    // CharacterBody3D, look, move, swim (5.3)
    VoxelRaycast.cs        // DDA
  Tools/
    DebugHud.cs            // F3 live frame/world/player/day/cloud diagnostics
    DayCycleShots.cs       // -- --daycycle <n> <dir>, a day as a contact sheet (5.1)
  Scenes/
    Main.tscn
    Player.tscn
```

---

## 8. Risk register

The things most likely to actually cost you a weekend, and what to do when they do.

| Risk | Signal | Response |
|---|---|---|
| **Draw call count** | ~600–1,100 `MeshInstance3D` at r=8; frame time scales with chunk count, not triangle count | Merge each vertical stack of chunks in a column into one mesh, or raise `ChunkSize` to 48³. Trades edit latency for draw calls — measure before choosing. LOD (section 6) also relieves this substantially. |
| **Character on trimesh** | `move_and_slide` jitters or catches on seams between chunk collision meshes | Raise `safe_margin` first. If it persists, replace physics movement with swept-AABB against the voxel grid directly — more code, but exact and seam-free. This is why phase 6 uses a DDA raycast rather than a physics one: editing stays correct either way. |
| **Upload hitches** | Periodic frame spikes when crossing chunk borders | Lower `MeshUploadsPerFrame`. If spikes persist, the cost is in building `Godot.Collections.Array` — pre-size it and reuse buffers. |
| **Global illumination** | SDFGI or any baked GI flickers and lags when voxels change | Turn it off. Ship `DirectionalLight3D` + mesh-baked AO + fog. Dynamic geometry and precomputed GI are fundamentally at odds; do not spend the MVP fighting it. |
| **LOD seams** | Vertical slivers of sky visible where levels meet | Skirts (6.3). If they persist, the skirt is sized to the wrong neighbor — it must use the *coarser* level's voxel size. |
| **LOD popping / shimmer** | Distant terrain crawls as you walk; chunks visibly snap between levels | Almost always missing octave clamping (6.6), not a fade problem. Fix the Nyquist clamp before touching `VisibilityRange`. |
| **View distance** | 64 m feels claustrophobic once you are actually walking around | Expected — that is what section 6 is for. Resist raising `ViewDistanceChunks` as a fix; cost grows with the square. |
| **Foliage quad explosion** (5.4) | One forest chunk costs more than ten terrain chunks; quads per chunk jumps by an order of magnitude | Solid canopies, canopy snapped to a coarse lattice, and a per-tree quad budget asserted by a test. This is the largest single cost risk after meshing itself — a lacy 5 m canopy is ~5,000 quads against 1,437 for a whole chunk. |
| **Cave generation cost** (5.2) | Worker queue backs up; the flythrough goes from generation-bound to generation-starved | Widen `CaveLatticeVoxels` before anything else, and check the per-chunk early-out is actually firing — if the uniform-stone census collapsed, the lattice min/max reduce is wrong, not slow. |
| **Biome tint vs. greedy meshing** (5.4) | Quad count per meshed chunk climbs well past the 1,437 baseline after tinting lands | Coarsen `BiomeTintSteps`. Continuous per-column color and greedy meshing are fundamentally incompatible; the only question is how few steps still look continuous. |
| **Transparent sorting** (5.3) | Water surfaces flicker or darken where they overlap | `DepthDrawMode = Always` fixes the double-blend. Per-object sort errors between water at different heights are inherent to Godot's transparent queue — accept them, coplanar sea does not show them. |
| **Particles culled** (5.1) | Rain vanishes when you look up, or when the emitter leaves the frustum | Set `VisibilityAabb` explicitly. It cannot be generated from code the way the editor button does it. |

---

## 9. After the MVP

Deliberately out of scope, in the order they will pay off most. LOD is not on this list because it has been promoted to section 6; caves, overhangs and water are not on it because they have been promoted to phases 5.2 and 5.3.

1. **Propagated light** — flood-filled sky and block light in the voxel data, sampled into vertex colors. This has become the most valuable item on the list rather than merely the first: phase 5.2 digs caves that are lit only by ambient, and ambient cannot be raised to fix them without flattening the surface world (see 5.2). It is the only real answer, and it is worth considering promoting it to phase 5.5 rather than leaving it here.
2. **Fluid flow** — water that spreads, falls and settles, instead of filling exactly to `SeaLevelVoxels`. Turns 5.3's flooded-cave-mouth compromise into a non-issue and makes digging into a lake mean something. Genuinely expensive: it is per-voxel simulation with cross-chunk propagation, which is the one thing the whole architecture is built to avoid.
3. **Greedy meshing across chunk borders** — removes the faint quad seams visible at chunk edges.
4. **Cloud shadows** — a band of shadow moving over the ground. Needs the directional shadow frustum extended to `CloudAltitudeMeters`, roughly twice the view distance, so it is a shadow-map budget question rather than a rendering one.
5. **Wind** — a vertex shader displacing the 5.4 cross-quad foliage, driven by the same wetness value as the weather. Cheap, and it does more for how alive the world looks than anything else on this list.
6. **Structures** — villages, ruins, dungeons. The 5.4 padded-scan approach extends to them directly, but the scan radius grows with the structure and a 40 m village is not a 3 m tree; it wants a coarser structure grid with its own pass.
7. **GPU meshing** — `RenderingDevice` compute shaders, confirmed available in this build. Only worth it once you have profiled and know meshing is actually your bottleneck.
