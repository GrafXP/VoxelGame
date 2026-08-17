# Quarter-Meter Voxels — MVP Implementation Plan

A Minecraft-like voxel world at 4x the resolution: engine, terrain generator, player, and world modification.

| | |
|---|---|
| **Engine** | Godot 4.7.1.stable.mono.official (`a13da4feb`) | I:\Tools\Godot_v4.7.1-stable_mono_win64
| **Language** | C# / `net8.0` TFM, `rollForward: LatestMajor` |
| **Toolchain** | .NET SDK 10.0.203 (runtimes 8.0.26, 9.0.15, 10.0.7 present) |
| **Voxel size** | 0.25 m |
| **Chunk** | 32³ voxels = 8 m cube |
| **Phases** | 0 – 7, then LOD (section 6) |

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

---

## 3. Constants — one file, all tunable

Put these in `Core/VoxelConstants.cs` on day one and never hardcode them anywhere else. You *will* be sweeping `VoxelSize` and `ViewDistanceChunks` against your frame time, and that experiment has to be a one-line change.

```csharp
VoxelSize            = 0.25f    // meters
ChunkSize            = 32       // voxels per axis -> 8 m cube, 32 KB raw
WorldHeightChunks    = 16       // 512 voxels -> 128 m of vertical world
ViewDistanceChunks   = 8        // LOD0 radius = 64 m
MeshUploadsPerFrame  = 3        // hard cap - this is your anti-stutter dial
WorkerThreads        = Environment.ProcessorCount - 2

// LOD - see section 6. Leave at 1 until after phase 5, then raise to 4.
LodLevels            = 1        // 4 -> voxels of 0.25/0.5/1/2 m, 512 m total reach
LodFadeOverlap       = 0.10f    // ring fraction where both levels draw during cross-fade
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

The `ChunkManager`: track the player's chunk position, compute the desired set within `ViewDistanceChunks`, diff it against the loaded set, and enqueue load/unload work. Worker threads pull jobs from a priority queue ordered by distance to the player; finished meshes land in a concurrent result queue drained on `_Process` under the per-frame cap.

Uniform chunks short-circuit: no mesh job, no `MeshInstance3D`, no entry in the render set. With the phase 3 height cache this is the majority of the view volume.

Free the mesh, the `MeshInstance3D`, and the chunk data on unload. Cancel in-flight jobs for chunks that left the view before they finished — a player sprinting in a straight line generates a lot of instantly-stale work.

> ⚠️ **Watch:** all Godot node and resource calls stay on the main thread. Workers produce plain `float[]` / `int[]` only.

> **Done when:** you fly in a straight line for a minute over generating terrain with no stalls and flat memory.

### Phase 5 — The player

`CharacterBody3D` with a capsule, gravity, jump, mouse-look, walk and sprint. Collision meshes built only for chunks within ~3 of the player, using the triangles the mesher already produced — do not mesh twice.

Spawn safety: raycast down from high above the spawn point and drop the player onto the surface only once the chunks under them have actually finished loading. Otherwise the player falls through the world on every launch.

> ⚠️ **Watch:** this is where quarter-meter voxels first bite. See the risk register on `move_and_slide` jitter over trimesh seams.

> **Done when:** you can walk over hills, jump, and never fall through a chunk boundary.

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
    VoxelType.cs           // enum + color table
    Coords.cs              // world <-> chunk <-> local, floor-safe
    ChunkKey.cs            // (X, Y, Z, Lod) - Lod from day one
    Chunk.cs               // nullable array + uniform value
  World/
    ChunkManager.cs        // streaming, job queue, frame budget
    ChunkJob.cs            // generate / mesh work items
    LodClipmap.cs          // ring membership, level selection, fade ranges
    WorldEdit.cs           // brushes, dirty propagation
    ChunkStore.cs          // region files, edit deltas
  Meshing/
    GreedyMesher.cs        // 3 axis sweeps, AO merge key, unit-cube output
    PaddedSnapshot.cs      // 34^3 lock-free copy
    Skirts.cs              // border skirt quads to hide LOD seams
  Gen/
    Noise.cs               // pure C# fBm, no Godot types
    HeightCache.cs         // per-column heightmap + min/max, octaves by LOD
    TerrainGenerator.cs    // heightmap -> materials
  Player/
    PlayerController.cs    // CharacterBody3D, look, move
    VoxelRaycast.cs        // DDA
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

---

## 9. After the MVP

Deliberately out of scope, in the order they will pay off most. LOD is not on this list because it has been promoted to section 6.

1. **Propagated light** — flood-filled sky and block light in the voxel data, sampled into vertex colors. What makes caves feel like caves.
2. **Caves and overhangs** — the 3D noise pass deferred in phase 3, LOD0 only per 6.5.
3. **Water** — a second transparent surface per chunk, rendered after opaque geometry.
4. **Greedy meshing across chunk borders** — removes the faint quad seams visible at chunk edges.
5. **GPU meshing** — `RenderingDevice` compute shaders, confirmed available in this build. Only worth it once you have profiled and know meshing is actually your bottleneck.
