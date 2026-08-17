# VoxelGame

Minecraft-like voxel world at 0.25 m voxel resolution, C# on stock Godot.
**The design and phase plan live in [PLAN.md](PLAN.md) — read it before making
architectural decisions.** This file covers only the local environment and how
to build/run, so no one has to go looking for it again.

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
| CPU count | 12 → `WorkerThreads` = 10 for phase 4 |

## Commands

Paths are absolute because the Godot binary is outside the repo.

```powershell
$godot = "I:\Tools\Godot_v4.7.1-stable_mono_win64\Godot_v4.7.1-stable_mono_win64_console.exe"
$proj  = "I:\Data\Programming\Godot\VoxelGame"

dotnet build VoxelGame.csproj          # fast C# compile check, no engine needed
& $godot --headless --path $proj --build-solutions --quit   # build the way the editor does
& $godot --headless --path $proj --import                   # reimport assets / rebuild .godot cache
& $godot --headless --path $proj --quit-after 30            # run 30 frames, capture GD.Print output
& $godot --path $proj                                       # run windowed (mouse gets captured)
& $godot --path $proj -e                                    # open the editor
```

Notes that cost time to rediscover:

- `dotnet build` and Godot both write the assembly to `.godot\mono\temp\bin\Debug\`.
  Deleting that directory is the reliable way to force a genuinely clean rebuild.
- `--headless` runs fine with `Camera3D` / lights / `WorldEnvironment` (dummy
  renderer), so headless is a valid smoke test for anything non-visual.
- `--quit-after N` counts **frames**, not seconds.

## Layout

Target structure is in PLAN.md §7. Currently present:

```
project.godot          VoxelGame.csproj / .sln
Main.cs                root Node3D script — logs the toolchain banner
Player/DebugFlyCamera.cs
Scenes/Main.tscn       main scene
```

## Conventions

- Namespace `VoxelGame` throughout; `RootNamespace` is set in the csproj.
- Nullable reference types are **enabled**. Keep the build at 0 warnings.
- Godot requires a C# class name to match its file name for scripts attached to nodes.
- Worker-thread code touches **no Godot API** (PLAN.md §4). Plain `float[]` / `int[]` only.
- Never hardcode voxel/chunk numbers — they belong in `Core/VoxelConstants.cs` (PLAN.md §3).

## Phase status

- **Phase 0 — Toolchain proof: done.** Builds from `dotnet` and from Godot's own
  MSBuild integration; scene loads, `_Ready` fires, free-fly camera works.
- Next: phase 1 — voxel data model, `ChunkKey` with the LOD field, naive mesher.
