using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Godot;

namespace VoxelGame;

/// <summary>
/// Streams chunks around the camera: tracks the player's chunk position, keeps
/// the columns within the runtime generation distance loaded,
/// evicts what falls out of range, and runs the generate/mesh pipeline on a pool
/// of worker threads (PLAN.md phase 4).
///
/// <b>The thread contract, which everything here depends on:</b>
/// <list type="bullet">
/// <item>Worker threads touch no Godot API. They produce <see cref="MeshData"/> —
/// plain arrays — and nothing else. <see cref="Vector3"/> and <see cref="Color"/>
/// are pure managed structs, so filling those arrays off-thread is safe.</item>
/// <item>Every node and resource call happens on the main thread, inside
/// <see cref="_Process"/>, and is capped at
/// <see cref="VoxelConstants.MeshUploadsPerFrame"/> uploads per frame. Meshing
/// being fast does not save you: draining a 400-chunk result queue in one frame
/// is a half-second freeze.</item>
/// <item>Chunk generation is a <i>pure function</i> of (seed, key), which is what
/// makes the whole design lock-free. Any thread may generate any chunk at any
/// time and get a bit-identical answer, so the shared maps need
/// <see cref="ConcurrentDictionary{TKey, TValue}.GetOrAdd(TKey, Func{TKey, TValue})"/>
/// and no coordination beyond it — a duplicated generation wastes a millisecond
/// and is otherwise invisible. Phase 6 breaks this the moment edits land, and
/// will need real ownership rules.</item>
/// </list>
/// </summary>
public partial class ChunkManager : Node3D
{
    private int _viewRadius = VoxelConstants.ViewDistanceChunks;
    private int _generationRadius = VoxelConstants.GenerationDistanceChunks;

    private readonly TerrainGenerator _generator = new();
    private readonly JobQueue _jobs = new();
    private readonly MeshResultQueue _results = new();

    private readonly ConcurrentDictionary<long, HeightCache> _columns = new();
    private readonly ConcurrentDictionary<ChunkKey, Chunk> _chunks = new();
    private readonly ConcurrentQueue<Exception> _workerErrors = new();

    /// <summary>Main thread only.</summary>
    private readonly Dictionary<ChunkKey, ChunkRender> _rendered = [];

    /// <summary>
    /// Chunks inside the collision radius that do not have a body yet, main thread
    /// only. Kept as a set rather than rediscovered by scanning
    /// <see cref="_rendered"/> every frame: it holds a handful of entries where
    /// that holds hundreds.
    /// </summary>
    private readonly HashSet<ChunkKey> _missingColliders = [];

    /// <summary>Main thread only — columns already queued, so they are not queued twice.</summary>
    private readonly HashSet<long> _requestedColumns = [];

    /// <summary>Reused across evictions so a sweep allocates nothing.</summary>
    private readonly List<ChunkKey> _evictionScratch = [];
    private readonly List<long> _columnScratch = [];
    private readonly List<ChunkKey> _colliderScratch = [];

    private readonly List<Thread> _workers = [];
    private int _activeJobs;

    /// <summary>
    /// The player's chunk X and Z packed into one long, so a worker reads a
    /// coherent pair without a lock. Workers use it to decide whether a job is
    /// still worth doing.
    /// </summary>
    private long _focusXZ = long.MinValue;

    /// <summary>
    /// The player's chunk Y, read only to bias job priority. A worker that reads
    /// this torn against <see cref="_focusXZ"/> gets a slightly wrong sort order
    /// for one job, which is why it does not need to be packed with them.
    /// </summary>
    private int _focusY;

    private readonly Func<ChunkKey, Chunk?> _neighborLookup;
    private StandardMaterial3D _material = null!;
    private StandardMaterial3D _waterMaterial = null!;
    private StandardMaterial3D _foliageMaterial = null!;
    private int _meshInstances;
    private long _opaqueQuads;
    private long _fluidQuads;
    private long _foliageQuads;
    private int _meshStyle = (int)TerrainMeshStyle.Cubes;
    private int _meshRevision;
    private bool _focusValid;

    /// <summary>
    /// The chunk the collider ring was last centered on. Separate from
    /// <see cref="_focusXZ"/> because the ring is 3D: a player falling down a
    /// cliff changes no column but does need the bodies below them.
    /// </summary>
    private ChunkKey _colliderFocus;
    private bool _colliderFocusValid;

    /// <summary>
    /// Stand-ins for the chunks outside the world's vertical range. Below the
    /// floor reads as solid so the bottom of the world does not grow a face; above
    /// the ceiling reads as air. Never mutated, so sharing them across threads is
    /// safe.
    /// </summary>
    private static readonly Chunk BelowWorld = new(new ChunkKey(0, -1, 0), VoxelType.Stone);
    private static readonly Chunk AboveWorld = new(new ChunkKey(0, VoxelConstants.WorldHeightChunks, 0));

    public ChunkManager() => _neighborLookup = LookupNeighbor;

    // ---- Diagnostics, all read on the main thread ----

    public int LoadedColumns => _columns.Count;
    public int LoadedChunks => _chunks.Count;
    public int MeshNodes => _rendered.Count;
    public int MeshInstances => _meshInstances;
    public long OpaqueQuads => _opaqueQuads;
    public long FluidQuads => _fluidQuads;
    public long FoliageQuads => _foliageQuads;
    /// <summary>Queued plus currently executing worker jobs.</summary>
    public int PendingJobs => _jobs.Count + Volatile.Read(ref _activeJobs);
    public int PendingResults => _results.Count;
    public int ViewDistanceChunks => _viewRadius;
    public int GenerationDistanceChunks => Volatile.Read(ref _generationRadius);
    public int EvictionDistanceChunks => GenerationDistanceChunks + VoxelConstants.StreamingHysteresisChunks;
    public TerrainMeshStyle MeshStyle => (TerrainMeshStyle)Volatile.Read(ref _meshStyle);
    public long TotalUploads { get; private set; }
    public long TotalEvictions { get; private set; }

    public int Colliders { get; private set; }
    public int PendingColliders => _missingColliders.Count;
    public long TotalColliderBuilds { get; private set; }
    public long TotalColliderFrees { get; private set; }

    /// <summary>Worst single shape build, in milliseconds — the anti-hitch number.</summary>
    public double WorstColliderMs { get; private set; }
    public double TotalColliderMs { get; private set; }

    public override void _Ready()
    {
        _material = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            Roughness = 1.0f,
            Metallic = 0.0f,
        };

        _waterMaterial = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            AlbedoColor = new Color(1f, 1f, 1f, VoxelConstants.WaterAlpha),
            Roughness = 0.18f,
            Metallic = 0.0f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Always,
            RenderPriority = 1,
        };

        _foliageMaterial = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            AlbedoTexture = BuildFoliageMask(),
            Roughness = 1.0f,
            Metallic = 0.0f,
            Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
            AlphaScissorThreshold = 0.5f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest,
        };

        for (int i = 0; i < VoxelConstants.WorkerThreads; i++)
        {
            var thread = new Thread(RunWorker)
            {
                Name = $"ChunkWorker{i}",
                IsBackground = true,
                // Meshing is throughput work that must never compete with the
                // frame. Below normal keeps the main thread responsive on a
                // machine where the pool is nearly as wide as the CPU.
                Priority = ThreadPriority.BelowNormal,
            };
            thread.Start();
            _workers.Add(thread);
        }

        GD.Print($"  Workers : {VoxelConstants.WorkerThreads} threads, "
               + $"view/generate {_viewRadius}/{GenerationDistanceChunks} chunks "
               + $"({_viewRadius * VoxelConstants.ChunkWorldSize}/"
               + $"{GenerationDistanceChunks * VoxelConstants.ChunkWorldSize} m), "
               + $"evict at {EvictionDistanceChunks}");
    }

    public override void _Process(double delta)
    {
        Camera3D? camera = GetViewport().GetCamera3D();
        if (camera is null) return;

        Vector3 position = camera.GlobalPosition;
        int chunkX = Coords.WorldToChunkAxis(Coords.WorldPosToVoxelAxis(position.X));
        int chunkY = Coords.WorldToChunkAxis(Coords.WorldPosToVoxelAxis(position.Y));
        int chunkZ = Coords.WorldToChunkAxis(Coords.WorldPosToVoxelAxis(position.Z));

        Volatile.Write(ref _focusY, chunkY);
        long packed = Pack(chunkX, chunkZ);

        // Only diff the desired set when the player actually changes chunk. At
        // 60 fps this fires a handful of times a second even at sprint speed.
        if (Interlocked.Exchange(ref _focusXZ, packed) != packed || !_focusValid)
        {
            _focusValid = true;
            RequestColumns(chunkX, chunkZ);
            Evict(chunkX, chunkZ);
            RefreshRenderVisibility(chunkX, chunkZ);
        }

        var focus = new ChunkKey(chunkX, chunkY, chunkZ);
        if (focus != _colliderFocus || !_colliderFocusValid)
        {
            _colliderFocus = focus;
            _colliderFocusValid = true;
            RefreshColliderRing(focus);
        }

        DrainResults(chunkX, chunkZ);
        BuildColliders(focus);
        ReportWorkerErrors();
    }

    public override void _ExitTree()
    {
        _jobs.Close();
        foreach (Thread worker in _workers)
        {
            // Background threads would not block exit anyway; joining briefly just
            // keeps a worker from touching a half-torn-down manager.
            worker.Join(TimeSpan.FromSeconds(1));
        }
        _workers.Clear();
    }

    /// <summary>
    /// Height of the primary heightmap in meters at a world position — the top
    /// face of its surface voxel. Caves and overhangs can move the actual footing;
    /// use <see cref="TryGroundBelow"/> when generated voxel data is available.
    ///
    /// The +1 is not cosmetic. <see cref="TerrainGenerator.SurfaceY"/> returns the
    /// index of the topmost solid voxel, and that voxel occupies
    /// <c>[y, y+1)</c> — so its own coordinate is the height of the ground one
    /// voxel <i>below</i> where you stand. Phase 5 spends this number against
    /// measured feet positions, where a quarter meter of disagreement reads as the
    /// player sinking into the world.
    /// </summary>
    public float SurfaceHeightMeters(float x, float z) =>
        (_generator.SurfaceY(Coords.WorldPosToVoxelAxis(x), Coords.WorldPosToVoxelAxis(z), 0) + 1)
        * VoxelConstants.VoxelSize;

    /// <summary>
    /// Maximum distance the 3D density surface can move from the primary
    /// heightmap at a world position. Spawn parking uses it to remain above even
    /// the broad folds on a macro mountain face.
    /// </summary>
    public float SurfaceVariationMeters(float x, float z) =>
        _generator.OverhangBandAt(
            Coords.WorldPosToVoxelAxis(x),
            Coords.WorldPosToVoxelAxis(z)) * VoxelConstants.VoxelSize;

    /// <summary>
    /// Changes the live LOD0 radii. Generation may extend beyond view so terrain
    /// is ready before it becomes visible, but never the reverse. Invalid values
    /// are clamped to the deliberately conservative debug range.
    /// </summary>
    public void SetStreamingDistances(int viewChunks, int generationChunks)
    {
        int view = Math.Clamp(
            viewChunks,
            VoxelConstants.MinViewDistanceChunks,
            VoxelConstants.MaxStreamingDistanceChunks);
        int generation = Math.Clamp(
            generationChunks,
            VoxelConstants.MinGenerationDistanceChunks,
            VoxelConstants.MaxStreamingDistanceChunks);
        generation = Math.Max(generation, view);

        if (_viewRadius == view && GenerationDistanceChunks == generation) return;

        _viewRadius = view;
        Volatile.Write(ref _generationRadius, generation);

        // Force one desired-set diff even if the camera has not crossed a chunk
        // boundary. It requests an expanded ring, evicts a reduced one, and
        // updates visibility on the next process tick.
        _focusValid = false;
        GD.Print($"  Streaming: view {view} chunks ({view * VoxelConstants.ChunkWorldSize} m), "
               + $"generate {generation} ({generation * VoxelConstants.ChunkWorldSize} m), "
               + $"evict {EvictionDistanceChunks}");
    }

    /// <summary>
    /// Selects a different geometry extractor and remeshes every loaded mixed
    /// chunk. Old nodes stay visible until their replacements arrive through the
    /// ordinary capped upload queue, so switching never blanks the world or
    /// performs a large synchronous rebuild on the frame thread.
    /// </summary>
    public void SetMeshStyle(TerrainMeshStyle style)
    {
        if (!Enum.IsDefined(style)) style = TerrainMeshStyle.Cubes;
        if (MeshStyle == style) return;

        // Retain column jobs: the streaming request set already considers those
        // columns requested, so dropping them would make permanent holes.
        _jobs.RemoveMeshJobs();
        _results.Clear();

        Volatile.Write(ref _meshStyle, (int)style);
        int revision = Interlocked.Increment(ref _meshRevision);

        foreach ((ChunkKey key, Chunk chunk) in _chunks)
        {
            // Snapshot padding generates one ring of neighbor chunks on demand.
            // They are cache entries, not requested render columns, and must not
            // become visible work merely because the user changed meshers.
            if (!_requestedColumns.Contains(Pack(key.X, key.Z))) continue;
            if (chunk.IsUniform) continue;
            _jobs.Push(ChunkJob.ForMesh(key, style, revision), MeshPriority(key));
        }

        GD.Print($"  Mesher  : {style.DisplayName()} — remeshing {_rendered.Count} loaded chunks");
    }

    public void CycleMeshStyle() => SetMeshStyle(MeshStyle.Next());

    /// <summary>
    /// Reads the loaded LOD0 voxel containing a world-space position. Missing or
    /// above-world data reads as air; below the world reads as stone. Main-thread
    /// callers use this for submersion now, and phase 6's DDA raycast will walk
    /// the same lookup one voxel at a time.
    /// </summary>
    public VoxelType VoxelAt(Vector3 worldPosition)
    {
        int vx = Coords.WorldPosToVoxelAxis(worldPosition.X);
        int vy = Coords.WorldPosToVoxelAxis(worldPosition.Y);
        int vz = Coords.WorldPosToVoxelAxis(worldPosition.Z);

        if (vy < 0) return VoxelType.Stone;
        if (vy >= VoxelConstants.WorldHeightVoxels) return VoxelType.Air;

        ChunkKey key = Coords.WorldToChunk(vx, vy, vz);
        if (!_chunks.TryGetValue(key, out Chunk? chunk)) return VoxelType.Air;

        return chunk.Get(
            Coords.WorldToLocalAxis(vx),
            Coords.WorldToLocalAxis(vy),
            Coords.WorldToLocalAxis(vz));
    }

    /// <summary>
    /// Finds the first generated solid voxel at or below a world position and
    /// returns the Y of its top face. Unlike <see cref="SurfaceHeightMeters"/>,
    /// this follows actual caves and overhangs. It returns false as soon as the
    /// scan reaches data that is not loaded, so callers can fall back to the
    /// analytic heightmap without inventing a floor through a missing chunk.
    /// </summary>
    public bool TryGroundBelow(float x, float y, float z, out float top)
    {
        int vx = Coords.WorldPosToVoxelAxis(x);
        int vz = Coords.WorldPosToVoxelAxis(z);
        int startY = Math.Min(
            Coords.WorldPosToVoxelAxis(y),
            VoxelConstants.WorldHeightVoxels - 1);

        ChunkKey previousKey = new(int.MinValue, int.MinValue, int.MinValue);
        Chunk? chunk = null;
        for (int vy = startY; vy >= 0; vy--)
        {
            ChunkKey key = Coords.WorldToChunk(vx, vy, vz);
            if (key != previousKey)
            {
                if (!_chunks.TryGetValue(key, out chunk))
                {
                    top = 0f;
                    return false;
                }
                previousKey = key;
            }

            if (chunk!.Get(
                    Coords.WorldToLocalAxis(vx),
                    Coords.WorldToLocalAxis(vy),
                    Coords.WorldToLocalAxis(vz)).IsCollidable())
            {
                top = (vy + 1) * VoxelConstants.VoxelSize;
                return true;
            }
        }

        top = 0f;
        return false;
    }

    // ---- Main thread: the desired set ----

    /// <summary>
    /// Queues a column job for everything inside the generation radius that has
    /// not been asked for yet.
    ///
    /// The set is a disc, not a square. PLAN.md 6.7 says to load by radius, and a
    /// square's corners sit 1.41x the requested distance away, generating a third
    /// more columns than a disc.
    /// </summary>
    private void RequestColumns(int chunkX, int chunkZ)
    {
        int radius = GenerationDistanceChunks;
        int radiusSquared = radius * radius;

        for (int dz = -radius; dz <= radius; dz++)
        for (int dx = -radius; dx <= radius; dx++)
        {
            int distanceSquared = dx * dx + dz * dz;
            if (distanceSquared > radiusSquared) continue;

            int cx = chunkX + dx;
            int cz = chunkZ + dz;
            if (!_requestedColumns.Add(Pack(cx, cz))) continue;

            _jobs.Push(ChunkJob.ForColumn(cx, cz), distanceSquared);
        }
    }

    /// <summary>
    /// Frees the mesh, the node and the chunk data for everything out of range
    /// (PLAN.md phase 4). Without this the maps grow for as long as the player
    /// keeps walking, which is exactly what the "flat memory" bar is checking.
    /// </summary>
    private void Evict(int chunkX, int chunkZ)
    {
        int evictRadius = EvictionDistanceChunks;
        int limit = evictRadius * evictRadius;

        _evictionScratch.Clear();
        foreach ((ChunkKey key, ChunkRender render) in _rendered)
        {
            if (HorizontalDistanceSquared(key.X, key.Z, chunkX, chunkZ) <= limit) continue;
            FreeCollider(render);
            RemoveRenderStats(render);
            render.Node.QueueFree();
            _evictionScratch.Add(key);
        }
        foreach (ChunkKey key in _evictionScratch)
        {
            _rendered.Remove(key);
            _missingColliders.Remove(key);
        }
        TotalEvictions += _evictionScratch.Count;

        _evictionScratch.Clear();
        foreach (ChunkKey key in _chunks.Keys)
        {
            if (HorizontalDistanceSquared(key.X, key.Z, chunkX, chunkZ) > limit)
            {
                _evictionScratch.Add(key);
            }
        }
        foreach (ChunkKey key in _evictionScratch) _chunks.TryRemove(key, out _);

        _columnScratch.Clear();
        foreach (long packed in _columns.Keys)
        {
            if (HorizontalDistanceSquared(UnpackX(packed), UnpackZ(packed), chunkX, chunkZ) > limit)
            {
                _columnScratch.Add(packed);
            }
        }
        foreach (long packed in _columnScratch) _columns.TryRemove(packed, out _);

        // Dropping the request record last lets an evicted column be asked for
        // again if the player turns around.
        _requestedColumns.RemoveWhere(packed =>
            HorizontalDistanceSquared(UnpackX(packed), UnpackZ(packed), chunkX, chunkZ) > limit);
    }

    /// <summary>
    /// Keeps generated meshes warm outside the visible disc. Moving the camera or
    /// changing the view slider only flips Node3D visibility; it does not throw
    /// away work that is still inside generation distance.
    /// </summary>
    private void RefreshRenderVisibility(int chunkX, int chunkZ)
    {
        int limit = _viewRadius * _viewRadius;
        foreach ((ChunkKey key, ChunkRender render) in _rendered)
        {
            render.Node.Visible = HorizontalDistanceSquared(
                key.X, key.Z, chunkX, chunkZ) <= limit;
        }
    }

    private bool IsInsideView(int chunkX, int chunkZ)
    {
        long packed = Interlocked.Read(ref _focusXZ);
        if (packed == long.MinValue) return true;

        return HorizontalDistanceSquared(
            chunkX, chunkZ, UnpackX(packed), UnpackZ(packed))
            <= _viewRadius * _viewRadius;
    }

    // ---- Main thread: uploads ----

    /// <summary>
    /// Turns finished mesh data into <see cref="ArrayMesh"/> resources and attaches
    /// them, nearest first, up to the per-frame cap.
    ///
    /// PLAN.md calls this the most important line in the codebase, and the cap is
    /// the anti-stutter dial: results that do not fit simply wait for the next
    /// frame. Stale results are dropped without being uploaded and do not spend
    /// any of the budget — they cost nothing, so making the player wait for them
    /// would be backwards.
    /// </summary>
    private void DrainResults(int chunkX, int chunkZ)
    {
        int uploaded = 0;
        int evictRadius = EvictionDistanceChunks;
        int limit = evictRadius * evictRadius;

        while (uploaded < VoxelConstants.MeshUploadsPerFrame && _results.TryTake(out MeshResult result))
        {
            if (result.Revision != Volatile.Read(ref _meshRevision)) continue;
            if (HorizontalDistanceSquared(result.Key.X, result.Key.Z, chunkX, chunkZ) > limit) continue;

            Upload(result);
            uploaded++;
        }
    }

    private void Upload(MeshResult result)
    {
        ChunkKey key = result.Key;

        // A style remesh changes only render geometry. Collision always comes
        // from the greedy cube hull, so an existing body can transfer directly
        // to the replacement and the player never loses the ground mid-switch.
        StaticBody3D? retainedBody = null;
        if (_rendered.Remove(key, out ChunkRender? previous))
        {
            retainedBody = previous.Body;
            previous.Body = null;
            RemoveRenderStats(previous);
            previous.Node.QueueFree();
        }

        (float ox, float oy, float oz) = key.OriginMeters;
        var node = new Node3D
        {
            Name = $"C{key.X}_{key.Y}_{key.Z}",
            Visible = IsInsideView(key.X, key.Z),
            // The mesher emits unit-cube coordinates; world scale lands here and
            // nowhere else, so this same line serves every LOD level later.
            Transform = new Transform3D(
                Basis.Identity.Scaled(Vector3.One * key.VoxelScale),
                new Vector3(ox, oy, oz)),
        };

        if (result.Opaque is not null)
        {
            var opaque = new MeshInstance3D
            {
                Name = "Opaque",
                Mesh = result.Opaque.ToArrayMesh(),
                MaterialOverride = _material,
            };
            node.AddChild(opaque);
        }

        if (result.Fluid is not null)
        {
            node.AddChild(new MeshInstance3D
            {
                Name = "Water",
                Mesh = result.Fluid.ToArrayMesh(),
                MaterialOverride = _waterMaterial,
            });
        }

        if (result.Foliage is not null)
        {
            node.AddChild(new MeshInstance3D
            {
                Name = "Foliage",
                Mesh = result.Foliage.ToArrayMesh(),
                MaterialOverride = _foliageMaterial,
            });
        }

        AddChild(node);
        var render = new ChunkRender(
            node,
            result.Collision?.Vertices ?? [],
            result.Collision?.Indices ?? [],
            result.Opaque?.QuadCount ?? 0,
            result.Fluid?.QuadCount ?? 0,
            result.Foliage?.QuadCount ?? 0);
        render.Body = retainedBody;
        if (!render.HasCollisionGeometry && render.Body is not null)
        {
            FreeCollider(render);
        }
        _rendered[key] = render;
        AddRenderStats(render);
        TotalUploads++;

        if (render.HasCollisionGeometry
            && render.Body is null
            && _colliderFocusValid
            && CollisionRing.ShouldBuild(key, _colliderFocus.X, _colliderFocus.Y, _colliderFocus.Z))
        {
            _missingColliders.Add(key);
        }
    }

    private void ReportWorkerErrors()
    {
        // A worker that throws would otherwise die silently and take a slice of
        // the pool with it, leaving terrain that just stops appearing.
        while (_workerErrors.TryDequeue(out Exception? error))
        {
            GD.PushError($"Chunk worker failed: {error}");
        }
    }

    private static ImageTexture BuildFoliageMask()
    {
        Image image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
        {
            bool stem = x is 3 or 4 && y >= 2;
            bool crown = y <= 3 && Math.Abs(x - 3.5f) <= 2.5f - y * 0.45f;
            bool blade = y >= 4 && (x == 2 && y <= 6 || x == 5 && y <= 5);
            image.SetPixel(x, y, new Color(1f, 1f, 1f, stem || crown || blade ? 1f : 0f));
        }
        return ImageTexture.CreateFromImage(image);
    }

    private void AddRenderStats(ChunkRender render)
    {
        _meshInstances += render.MeshInstances;
        _opaqueQuads += render.OpaqueQuads;
        _fluidQuads += render.FluidQuads;
        _foliageQuads += render.FoliageQuads;
    }

    private void RemoveRenderStats(ChunkRender render)
    {
        _meshInstances -= render.MeshInstances;
        _opaqueQuads -= render.OpaqueQuads;
        _fluidQuads -= render.FluidQuads;
        _foliageQuads -= render.FoliageQuads;
    }

    // ---- Main thread: collision ----

    /// <summary>
    /// Recenters the collider ring: frees the bodies that fell out of the keep
    /// radius and marks the chunks that came into the build radius.
    ///
    /// Runs only when the player changes chunk, which at sprint speed is about
    /// once a second.
    /// </summary>
    private void RefreshColliderRing(ChunkKey focus)
    {
        _colliderScratch.Clear();
        foreach ((ChunkKey key, ChunkRender render) in _rendered)
        {
            if (render.Body is not null)
            {
                if (!CollisionRing.ShouldKeep(key, focus.X, focus.Y, focus.Z))
                {
                    FreeCollider(render);
                }
                continue;
            }

            if (render.HasCollisionGeometry
                && CollisionRing.ShouldBuild(key, focus.X, focus.Y, focus.Z))
            {
                _colliderScratch.Add(key);
            }
        }

        foreach (ChunkKey key in _colliderScratch) _missingColliders.Add(key);

        // Chunks that left the build radius before their turn came up are simply
        // no longer wanted; dropping them here keeps the set small enough that
        // picking the nearest is a trivial scan.
        _missingColliders.RemoveWhere(key => !CollisionRing.ShouldBuild(key, focus.X, focus.Y, focus.Z));
    }

    /// <summary>
    /// Builds up to <see cref="VoxelConstants.CollisionBuildsPerFrame"/> shapes,
    /// nearest first — the same budgeting argument as mesh uploads, for the same
    /// reason: a <c>ConcavePolygonShape3D</c> over a chunk's ~8,600 triangles is
    /// not free, and a ring's worth of them arriving on one frame is a hitch.
    /// </summary>
    private void BuildColliders(ChunkKey focus)
    {
        for (int built = 0; built < VoxelConstants.CollisionBuildsPerFrame && _missingColliders.Count > 0; built++)
        {
            ChunkKey nearest = default;
            long best = long.MaxValue;
            foreach (ChunkKey key in _missingColliders)
            {
                long distance = CollisionRing.DistanceSquared(key, focus.X, focus.Y, focus.Z);
                if (distance >= best) continue;
                best = distance;
                nearest = key;
            }

            _missingColliders.Remove(nearest);

            // The chunk may have been evicted or re-uploaded since it was marked.
            if (_rendered.TryGetValue(nearest, out ChunkRender? render) && render.Body is null)
            {
                BuildCollider(nearest, render);
            }
        }
    }

    /// <summary>
    /// Turns one chunk's mesh into a static trimesh body.
    ///
    /// Collision deliberately keeps the greedy cube hull in every visual mode.
    /// That makes a live remesh presentation-only from the player's perspective:
    /// the existing body transfers to the new render without a missing-physics
    /// frame, and movement behavior does not change between experiments.
    ///
    /// Scale is baked into the face positions rather than put on the body's
    /// transform. Scaled collision shapes are a well-known source of subtle
    /// physics misbehavior, and the shape is built once while the transform is
    /// consulted forever.
    /// </summary>
    private void BuildCollider(ChunkKey key, ChunkRender render)
    {
        long started = Stopwatch.GetTimestamp();

        Vector3[] vertices = render.Vertices;
        int[] indices = render.Indices;
        float scale = key.VoxelScale;

        var faces = new Vector3[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            faces[i] = vertices[indices[i]] * scale;
        }

        var shape = new ConcavePolygonShape3D();
        shape.SetFaces(faces);

        (float ox, float oy, float oz) = key.OriginMeters;
        var body = new StaticBody3D
        {
            Name = $"B{key.X}_{key.Y}_{key.Z}",
            Position = new Vector3(ox, oy, oz),
        };
        body.AddChild(new CollisionShape3D { Shape = shape });

        AddChild(body);
        render.Body = body;
        Colliders++;
        TotalColliderBuilds++;

        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        TotalColliderMs += elapsed;
        if (elapsed > WorstColliderMs) WorstColliderMs = elapsed;
    }

    private void FreeCollider(ChunkRender render)
    {
        if (render.Body is null) return;

        render.Body.QueueFree();
        render.Body = null;
        Colliders--;
        TotalColliderFrees++;
    }

    /// <summary>
    /// Whether the ground at a world position is actually there to stand on — the
    /// chunk holding the surface voxel is meshed <i>and</i> carries a body.
    ///
    /// This is the spawn-safety gate from PLAN.md phase 5. Terrain height is known
    /// analytically from the seed long before any of it exists as geometry, so
    /// dropping the player on the generator's answer alone drops them through a
    /// world that has not loaded yet — every launch, reliably.
    /// </summary>
    public bool CollisionReadyAt(float x, float z)
    {
        int vx = Coords.WorldPosToVoxelAxis(x);
        int vz = Coords.WorldPosToVoxelAxis(z);
        int surface = _generator.SurfaceY(vx, vz, 0);
        int band = _generator.OverhangBandAt(vx, vz);
        int minY = Math.Max(0, surface - band);
        int maxY = Math.Min(
            VoxelConstants.WorldHeightVoxels - 1,
            surface + band);
        int minChunkY = Coords.WorldToChunkAxis(minY);
        int maxChunkY = Coords.WorldToChunkAxis(maxY);
        bool foundBody = false;

        for (int cy = minChunkY; cy <= maxChunkY; cy++)
        {
            var key = new ChunkKey(
                Coords.WorldToChunkAxis(vx),
                cy,
                Coords.WorldToChunkAxis(vz));

            if (!_chunks.TryGetValue(key, out Chunk? chunk)) return false;
            if (chunk.IsUniform) continue;
            if (!_rendered.TryGetValue(key, out ChunkRender? render) || render.Body is null) return false;
            foundBody = true;
        }

        return foundBody;
    }

    // ---- Worker threads ----

    private void RunWorker()
    {
        while (_jobs.TryTake(out ChunkJob job))
        {
            Interlocked.Increment(ref _activeJobs);
            try
            {
                // The player may have walked away between queueing and now. This
                // is the cancellation the plan asks for: a sprinting player
                // generates a lot of instantly-stale work, and the cheapest way to
                // handle it is to notice before doing any of it.
                if (!IsWanted(job.Key)) continue;

                if (job.Kind == ChunkJobKind.Column)
                {
                    ProcessColumn(job.Key);
                }
                else
                {
                    if (job.Revision != Volatile.Read(ref _meshRevision)) continue;
                    ProcessMesh(job);
                }
            }
            catch (Exception error)
            {
                _workerErrors.Enqueue(error);
            }
            finally
            {
                Interlocked.Decrement(ref _activeJobs);
            }
        }
    }

    /// <summary>
    /// Generates a whole column and queues mesh jobs only for the chunks that
    /// have a surface in them.
    ///
    /// This is where the height cache pays off: of the 32 chunks stacked in a
    /// column, only the density surface, caves, and exposed cliff-wall chunks need
    /// meshes. Buried stone and open air still short-circuit without allocation.
    /// </summary>
    private void ProcessColumn(ChunkKey key)
    {
        HeightCache column = GetColumn(key.X, key.Z);

        for (int cy = 0; cy < VoxelConstants.WorldHeightChunks; cy++)
        {
            var chunkKey = new ChunkKey(key.X, cy, key.Z);
            Chunk chunk = GetChunk(chunkKey, column);
            if (!NeedsMesh(chunkKey, chunk, column)) continue;

            QueueCurrentMesh(chunkKey);
        }
    }

    private void ProcessMesh(ChunkJob job)
    {
        ChunkKey key = job.Key;
        Chunk chunk = GetChunk(key);
        HeightCache column = GetColumn(key.X, key.Z);
        if (!NeedsMesh(key, chunk, column)) return;

        // Reads the real neighbors, so faces on a shared border are suppressed on
        // both sides. Once built, meshing touches nothing else — no locks, no
        // neighbor lookups, nothing that can change underfoot.
        PaddedSnapshot snapshot = PaddedSnapshot.Build(
            chunk,
            _neighborLookup,
            (wx, wz) => _generator.BiomeTintAt(wx, wz, key.Lod));
        MeshData? cube = GreedyMesher.Build(snapshot, MeshPass.Opaque);
        MeshData? opaque = job.Style switch
        {
            TerrainMeshStyle.Heightfield => MeshData.Combine(
                HeightfieldMesher.Build(key, _generator),
                GreedyMesher.Build(snapshot, MeshPass.Trees)),
            TerrainMeshStyle.Faceted => MeshData.Combine(
                HeightfieldMesher.Build(key, _generator, faceted: true),
                GreedyMesher.Build(snapshot, MeshPass.Trees)),
            TerrainMeshStyle.Organic => SurfaceNetsMesher.Build(snapshot),
            _ => cube,
        };
        MeshData? fluid = GreedyMesher.Build(snapshot, MeshPass.Fluid);
        MeshData? foliage = FoliageMesher.Build(
            key,
            column.Plants,
            _generator.BuildCavePlants(chunk, column));

        // Empty replacements are still queued. During a live style change an old
        // node may exist for a chunk that the new extractor legitimately emits
        // nothing for, and only an explicit empty result can remove it.
        _results.Push(
            new MeshResult(key, job.Style, job.Revision, opaque, fluid, foliage, cube),
            MeshPriority(key));
    }

    private static bool NeedsMesh(ChunkKey key, Chunk chunk, HeightCache column) =>
        !chunk.IsUniform
        || chunk.IsOpaqueUniform && column.MayExposeUniformStone(key.Y);

    private (TerrainMeshStyle Style, int Revision) CurrentMeshBuild()
    {
        while (true)
        {
            int before = Volatile.Read(ref _meshRevision);
            TerrainMeshStyle style = MeshStyle;
            if (before == Volatile.Read(ref _meshRevision)) return (style, before);
        }
    }

    private void QueueCurrentMesh(ChunkKey key)
    {
        while (true)
        {
            (TerrainMeshStyle style, int revision) = CurrentMeshBuild();
            _jobs.Push(ChunkJob.ForMesh(key, style, revision), MeshPriority(key));
            if (revision == Volatile.Read(ref _meshRevision)) return;
        }
    }

    /// <summary>
    /// Neighbor access for the snapshot. Generates on demand: a chunk at the rim
    /// of the loaded set needs neighbors one step further out that no column job
    /// has asked for, and because generation is pure it is always safe to just
    /// make one.
    /// </summary>
    private Chunk? LookupNeighbor(ChunkKey key)
    {
        if (key.Y < 0) return BelowWorld;
        if (key.Y >= VoxelConstants.WorldHeightChunks) return AboveWorld;
        return GetChunk(key);
    }

    private HeightCache GetColumn(int chunkX, int chunkZ) => _columns.GetOrAdd(
        Pack(chunkX, chunkZ),
        static (_, state) => state.Generator.BuildColumn(state.X, state.Z),
        (Generator: _generator, X: chunkX, Z: chunkZ));

    private Chunk GetChunk(ChunkKey key) => _chunks.GetOrAdd(
        key,
        static (k, self) => self._generator.Generate(k, self.GetColumn(k.X, k.Z)),
        this);

    private Chunk GetChunk(ChunkKey key, HeightCache column) => _chunks.GetOrAdd(
        key,
        static (k, state) => state.Generator.Generate(k, state.Column),
        (Generator: _generator, Column: column));

    /// <summary>
    /// Whether a job is still worth doing. Read off the packed focus so a worker
    /// never blocks on the main thread.
    /// </summary>
    private bool IsWanted(ChunkKey key)
    {
        long packed = Interlocked.Read(ref _focusXZ);
        if (packed == long.MinValue) return true;

        int cancelRadius = GenerationDistanceChunks + VoxelConstants.StreamingHysteresisChunks;
        return HorizontalDistanceSquared(key.X, key.Z, UnpackX(packed), UnpackZ(packed))
            <= cancelRadius * cancelRadius;
    }

    /// <summary>
    /// Sort key for mesh work: horizontal distance first, then how far the chunk
    /// is from the player's own altitude. Without the vertical term a column's
    /// bedrock can be built before the surface the player is looking at.
    /// </summary>
    private long MeshPriority(ChunkKey key)
    {
        long packed = Interlocked.Read(ref _focusXZ);
        int px = packed == long.MinValue ? key.X : UnpackX(packed);
        int pz = packed == long.MinValue ? key.Z : UnpackZ(packed);

        long horizontal = HorizontalDistanceSquared(key.X, key.Z, px, pz);
        return horizontal * VoxelConstants.WorldHeightChunks
             + Math.Abs(key.Y - Volatile.Read(ref _focusY));
    }

    // ---- Packing ----

    private static long HorizontalDistanceSquared(int ax, int az, int bx, int bz)
    {
        long dx = ax - bx;
        long dz = az - bz;
        return dx * dx + dz * dz;
    }

    private static long Pack(int x, int z) => ((long)x << 32) | (uint)z;

    private static int UnpackX(long packed) => (int)(packed >> 32);

    private static int UnpackZ(long packed) => (int)packed;
}

/// <summary>A finished mesh waiting for its trip through the main thread.</summary>
public readonly record struct MeshResult(
    ChunkKey Key,
    TerrainMeshStyle Style,
    int Revision,
    MeshData? Opaque,
    MeshData? Fluid,
    MeshData? Foliage,
    MeshData? Collision);

/// <summary>
/// One chunk's presence in the scene: the mesh node, the geometry it was built
/// from, and its collision body once the player gets close enough to need one.
///
/// The retained vertices and indices are always the greedy cube collision hull,
/// independent of the selected visual mesher. Normals and colors are not kept;
/// the <see cref="ArrayMesh"/> owns those.
/// </summary>
internal sealed class ChunkRender(
    Node3D node,
    Vector3[] vertices,
    int[] indices,
    int opaqueQuads,
    int fluidQuads,
    int foliageQuads)
{
    public Node3D Node { get; } = node;

    /// <summary>Cube collision output in unit coordinates; scale is applied per level.</summary>
    public Vector3[] Vertices { get; } = vertices;

    public int[] Indices { get; } = indices;

    public int OpaqueQuads { get; } = opaqueQuads;
    public int FluidQuads { get; } = fluidQuads;
    public int FoliageQuads { get; } = foliageQuads;
    public int MeshInstances => (OpaqueQuads > 0 ? 1 : 0)
                              + (FluidQuads > 0 ? 1 : 0)
                              + (FoliageQuads > 0 ? 1 : 0);

    public bool HasCollisionGeometry => Indices.Length > 0;

    /// <summary>Null until this chunk enters the collision radius.</summary>
    public StaticBody3D? Body { get; set; }
}

/// <summary>
/// Finished meshes, ordered so the main thread uploads the nearest ones first.
///
/// Priority is stamped when the job finishes rather than re-evaluated per frame:
/// at <see cref="VoxelConstants.MeshUploadsPerFrame"/> uploads a frame the queue
/// drains fast enough that the player cannot move far while an entry waits, and
/// re-sorting every frame would cost more than the ordering error it removes.
/// </summary>
public sealed class MeshResultQueue
{
    private readonly PriorityQueue<MeshResult, long> _queue = new();
    private readonly object _gate = new();

    public int Count
    {
        get { lock (_gate) return _queue.Count; }
    }

    public void Push(MeshResult result, long priority)
    {
        lock (_gate) _queue.Enqueue(result, priority);
    }

    public bool TryTake(out MeshResult result)
    {
        lock (_gate)
        {
            if (_queue.Count == 0)
            {
                result = default;
                return false;
            }

            result = _queue.Dequeue();
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate) _queue.Clear();
    }
}
