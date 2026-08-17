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
& $godot --path $proj --resolution 1280x720 -- --shot C:\path\to\out.png

# Fly in a straight line for N seconds and print frame-time percentiles, stall
# count and memory drift. This is how "no stalls" gets checked — a 200 ms hitch
# every few seconds is glaring in motion and invisible in an average frame rate.
& $godot --path $proj --resolution 1280x720 -- --fly 60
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

## Layout

Target structure is in PLAN.md §7. Currently present:

```
Core/
  VoxelConstants.cs    every tunable number — nothing hardcoded elsewhere
  VoxelType.cs         enum + IsSolid  (engine-free)
  VoxelPalette.cs      material colors  (needs Godot; split out to keep Core testable)
  Coords.cs            floor-safe world <-> chunk <-> local  (engine-free)
  ChunkKey.cs          (X, Y, Z, Lod)  (engine-free)
  Chunk.cs             nullable array + uniform value  (engine-free)
Meshing/
  PaddedSnapshot.cs    34³ copy + 26-neighbor border  (engine-free)
  GreedyMesher.cs      3 axis sweeps, AO in the merge key, unit-cube output
  MeshData.cs          plain arrays from the worker; ToArrayMesh() is main-thread
  NaiveMesher.cs       phase 1 mesher, kept only as the quad-count baseline
                       (nothing calls it any more; the number is in Phase status)
Gen/
  Noise.cs             Perlin + fBm + Nyquist octave clamp  (engine-free)
  HeightCache.cs       per-column heightmap + min/max + ChunkFill  (engine-free)
  TerrainGenerator.cs  GetHeight(wx,wz,lod), BuildColumn, Generate  (engine-free)
World/
  ChunkJob.cs          job kinds + blocking priority JobQueue  (engine-free)
  ChunkManager.cs      streaming, worker pool, eviction, frame budget
Player/DebugFlyCamera.cs
Tools/Screenshot.cs    `-- --shot <path>`; waits for the world to settle first
Tools/Flythrough.cs    `-- --fly <seconds>`; frame-time and memory measurement
Tests/                 xunit; NOT in the .sln and excluded from the game csproj
Scenes/Main.tscn
Main.cs                bootstrap — stands up ChunkManager, places the camera
```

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
  `ambient_light_energy` is now **0.35** in `Main.tscn` — at the default the sky
  washed the palette out to pastel and the baked AO stopped reading entirely.
  Lower this before touching `AoShade`.
  Terrain shaping was swept numerically, not eyeballed. The metrics that matter
  at 0.25 m: **mean terrace tread** (flat run along a row — the default gain of
  0.5 gave 4.9 voxels, i.e. contour-step terrain), **spike fraction** (columns
  above all four neighbors — stays ~0.00%, so what looks like single-voxel litter
  in an oblique render is terrace risers, not noise), and **worst one-voxel step**
  (2, against a `SoilDepthVoxels` margin of 4). That last one is load-bearing:
  skipping uniform-stone chunks is only sound while it stays under the margin, and
  `TerrainGeneratorTests` asserts it.
- **Phase 4 — Streaming and threading: done.** 99 unit tests green. 10 worker
  threads, load radius 8 chunks as a **disc** (a square's corners sit 1.41x the
  view distance out, a third more columns for terrain you cannot see), jobs
  cancelled past radius 9, data evicted past radius 10.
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
- Next: phase 5 — the player (`CharacterBody3D`, collision on near chunks only,
  spawn only once the chunks underneath have loaded).
