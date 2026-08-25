using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Godot;

namespace VoxelGame;

/// <summary>
/// The cloud deck: blocky, greedy-meshed, and deliberately outside the voxel grid
/// (PLAN.md phase 5.1).
///
/// Clouds move. In the chunk data that would mean every cloud column stops being
/// uniform air, gets streamed, gets re-meshed on every drift step, and eventually
/// lands in phase 7's edit deltas as terrain nobody placed. So the deck owns its
/// own grid, and the only thing it borrows from the world is the mesher —
/// <see cref="PaddedSnapshot"/> and <see cref="GreedyMesher"/> run unchanged over
/// a <see cref="Chunk"/> of <see cref="VoxelType.Cloud"/>, which is why the clouds
/// get the same blocky silhouette and the same baked AO for no new code.
///
/// <b>This is the project's first geometry at a coarser voxel scale, and it is a
/// deliberate rehearsal for PLAN.md section 6.</b> A cloud voxel is
/// <see cref="VoxelConstants.CloudVoxelMeters"/> — 16x the world's — and the only
/// thing that knows is the scale on the tile's transform, exactly as 6.2 promises
/// for LOD. The mesher needed no flag, no parameter and no branch.
///
/// Drift is a <b>transform, not a re-mesh</b>: the whole layer translates, and
/// tiles are only rebuilt when the player crosses a tile boundary or the weather
/// moves the coverage threshold.
///
/// Meshing runs <b>off the main thread</b>, split exactly where PLAN.md section 4
/// splits the world pipeline, and for the same measured reason: the greedy sweep
/// costs about 7 ms on a shallow cloud slab, the same as on a full terrain
/// chunk, because it is 3 axes × 33 planes × 1024 cells whatever the content.
/// Twenty-five of those on the main thread is 25 hitching frames every time the
/// deck rebuilds. Generation and the snapshot stay on the main thread — together
/// about 0.3 ms — and the snapshot is a private immutable copy the instant it is
/// built, which is the whole reason it exists, so the worker shares nothing.
/// </summary>
public partial class CloudLayer : AnimatableBody3D
{
    /// <summary>
    /// Enough queued to keep a tile always ready. One dedicated worker at ~7 ms a
    /// tile is 140 a second against a demand of 25 per rebuild, so the queue only
    /// needs to stay non-empty.
    /// </summary>
    private const int MaxInFlight = 2;

    private readonly CloudField _field = new();

    /// <summary>
    /// Snapshots waiting to be meshed. A dedicated thread rather than the task
    /// pool, and at below-normal priority, for the reason <see cref="ChunkManager"/>
    /// gives for its own pool: <b>meshing is throughput work that must never compete
    /// with the frame.</b> Thread-pool tasks run at normal priority, so they preempt
    /// the ten chunk workers — which are what the player's collision shapes are
    /// waiting on.
    /// </summary>
    private readonly BlockingCollection<(
        int Generation,
        (int X, int Z) Key,
        PaddedSnapshot Snapshot,
        TerrainMeshStyle Style)> _jobs = new();

    private Thread _worker = null!;

    /// <summary>Tile data, keyed by tile index. One ring wider than the meshes, so meshing has neighbors.</summary>
    private readonly Dictionary<(int X, int Z), Chunk> _data = [];

    private readonly Dictionary<
        (int X, int Z),
        (MeshInstance3D Mesh, CollisionShape3D Collider)> _tiles = [];

    /// <summary>Quads per built tile, so <see cref="Quads"/> stays live across evictions.</summary>
    private readonly Dictionary<(int X, int Z), int> _tileQuads = [];

    /// <summary>Tiles wanted but not yet started, nearest first. Drained under the per-frame cap.</summary>
    private readonly List<(int X, int Z)> _pending = [];

    /// <summary>Meshes finished on a worker and waiting for a main-thread upload.</summary>
    private readonly ConcurrentQueue<(
        int Generation,
        (int X, int Z) Key,
        MeshData? Visual,
        MeshData? Collision)> _results = new();

    private StandardMaterial3D _material = null!;
    private TerrainMeshStyle _meshStyle = TerrainMeshStyle.Cubes;
    private float _drift;
    private float _threshold = VoxelConstants.CloudThresholdClear;
    private int _centerX;
    private int _centerZ;
    private bool _centered;
    private int _inFlight;

    /// <summary>
    /// Bumped whenever the deck is dropped. Results carrying an older generation
    /// are discarded: a weather change while tiles are in flight would otherwise
    /// upload meshes built against the previous coverage threshold.
    /// </summary>
    private int _generation;

    public int Tiles => _tiles.Count;

    public int PendingTiles => _pending.Count + _inFlight;

    public long TotalTileBuilds { get; private set; }

    /// <summary>Worst and total <b>main-thread</b> cost per tile: generation, snapshot and upload.</summary>
    public double WorstTileMs { get; private set; }

    public double TotalTileMs { get; private set; }

    /// <summary>Quads currently in the deck. The number worth comparing against a meshed chunk's 1,437.</summary>
    public int Quads { get; private set; }

    /// <summary>
    /// Fraction of the sky directly above <paramref name="world"/> that carries
    /// cloud thick enough to rain, in <c>[0, 1]</c>.
    ///
    /// This is what makes rain fall <i>under clouds</i> rather than everywhere at
    /// once — see <see cref="Rain"/>. Sampled over a grid the width of the rain
    /// emitter rather than at a single point, so a shower fades in and out at its
    /// edges instead of switching; and sampled in the layer's own drifting frame, so
    /// the shower travels with the cloud that is causing it.
    ///
    /// The test is <see cref="VoxelConstants.RainCloudThicknessVoxels"/>, not "any
    /// cloud at all": during a storm the deck covers 81% of the sky, so the weaker
    /// gate would leave rain falling essentially everywhere.
    ///
    /// Cheap on purpose: nine noise samples a frame, against the alternative of
    /// asking the question per particle.
    /// </summary>
    public float RainCoverAt(Vector3 world)
    {
        Vector3 local = world - Position;
        float step = VoxelConstants.RainBoxMeters * 0.5f;

        int covered = 0;
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int thickness = _field.Thickness(local.X + i * step, local.Z + j * step, _threshold);
            if (thickness >= VoxelConstants.RainCloudThicknessVoxels) covered++;
        }

        return covered / 9f;
    }

    /// <summary>One line of deck state, for the debug tools.</summary>
    public string Summary() =>
        $"{Tiles} tiles ({VoxelConstants.CloudVoxelMeters:F0} m voxels, "
        + $"{(2 * VoxelConstants.CloudTileRadius + 1) * VoxelConstants.CloudTileWorldSize:F0} m across), "
        + $"{_meshStyle.DisplayName()}, {Quads} quads, {TotalTileBuilds} builds, "
        + $"{(TotalTileBuilds > 0 ? TotalTileMs / TotalTileBuilds : 0):F2} ms mean / "
        + $"{WorstTileMs:F2} ms worst on the main thread";

    public static CloudLayer Install(Node3D root, TerrainMeshStyle style)
    {
        var layer = new CloudLayer { Name = "Clouds", _meshStyle = style };
        root.AddChild(layer);
        return layer;
    }

    public override void _Ready()
    {
        // Unlike a static body, an animatable body reports the deck's drift as
        // platform velocity, so a player standing on a cloud travels with it.
        SyncToPhysics = true;

        _material = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            Roughness = 1.0f,
            Metallic = 0.0f,
            // Ground mist hides the finite LOD0 terrain ring. Clouds live far
            // above that ring and must remain part of the sky instead of being
            // depth-fogged away with distant ground geometry.
            DisableFog = true,
        };

        Position = new Vector3(0f, VoxelConstants.CloudAltitudeMeters, 0f);

        _worker = new Thread(RunWorker)
        {
            Name = "CloudMesher",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        _worker.Start();
    }

    public override void _ExitTree()
    {
        _jobs.CompleteAdding();
        _worker.Join(TimeSpan.FromSeconds(1));
    }

    /// <summary>The whole worker: take a snapshot, mesh it, hand the result back.</summary>
    private void RunWorker()
    {
        foreach ((
            int Generation,
            (int X, int Z) Key,
            PaddedSnapshot Snapshot,
            TerrainMeshStyle Style) job in _jobs.GetConsumingEnumerable())
        {
            // Collision remains the stable cube hull in every visual style, just
            // like terrain. Floating clouds cannot use the terrain-only open
            // heightfield sheet, so both continuous styles use a closed smooth
            // surface; faceted still splits that surface per triangle.
            MeshData? collision = GreedyMesher.Build(job.Snapshot);
            MeshData? visual = job.Style switch
            {
                TerrainMeshStyle.Heightfield => SurfaceNetsMesher.Build(job.Snapshot),
                TerrainMeshStyle.Faceted => SurfaceNetsMesher.Build(job.Snapshot, faceted: true),
                TerrainMeshStyle.Organic => SurfaceNetsMesher.Build(job.Snapshot),
                _ => collision,
            };
            _results.Enqueue((job.Generation, job.Key, visual, collision));
        }
    }

    /// <summary>
    /// Called each frame with the current wetness, because the deck thickens in
    /// bad weather.
    ///
    /// The threshold is <b>quantized</b> before it is compared: a continuously
    /// drifting wetness would otherwise rebuild the whole deck on every frame it
    /// rained.
    /// </summary>
    public void SetWetness(float wetness)
    {
        float threshold = Weather.QuantizedCloudThreshold(wetness);
        if (Mathf.IsEqualApprox(threshold, _threshold)) return;

        _threshold = threshold;
        DropDeck();
    }

    /// <summary>Rebuilds the deck with the same visual style as the terrain.</summary>
    public void SetMeshStyle(TerrainMeshStyle style)
    {
        if (!Enum.IsDefined(style)) style = TerrainMeshStyle.Cubes;
        if (style == _meshStyle) return;

        _meshStyle = style;
        DropDeck();
    }

    public override void _Process(double delta)
    {
        _drift += VoxelConstants.CloudDriftMetersPerSecond * (float)delta;
        Position = new Vector3(_drift, VoxelConstants.CloudAltitudeMeters, 0f);

        Camera3D? camera = GetViewport().GetCamera3D();
        if (camera is null) return;

        // The camera's position in the layer's own frame — which is what decides
        // which tiles are wanted, and is why the deck does not re-tile merely
        // because it drifted.
        Vector3 local = camera.GlobalPosition - Position;
        int centerX = Mathf.FloorToInt(local.X / VoxelConstants.CloudTileWorldSize);
        int centerZ = Mathf.FloorToInt(local.Z / VoxelConstants.CloudTileWorldSize);

        if (!_centered || centerX != _centerX || centerZ != _centerZ)
        {
            _centerX = centerX;
            _centerZ = centerZ;
            _centered = true;
            RefreshWindow();
        }

        UploadFinished();
        StartPending();
    }

    /// <summary>
    /// Frees tiles that fell out of the window and queues the ones that came into
    /// it, nearest first.
    /// </summary>
    private void RefreshWindow()
    {
        int radius = VoxelConstants.CloudTileRadius;

        List<(int X, int Z)> stale = [];
        foreach ((int X, int Z) key in _tiles.Keys)
        {
            if (Math.Abs(key.X - _centerX) > radius || Math.Abs(key.Z - _centerZ) > radius) stale.Add(key);
        }

        foreach ((int X, int Z) key in stale)
        {
            (MeshInstance3D mesh, CollisionShape3D collider) = _tiles[key];
            mesh.QueueFree();
            collider.QueueFree();
            _tiles.Remove(key);
            if (_tileQuads.Remove(key, out int quads)) Quads -= quads;
        }

        // Data is kept one ring wider than the meshes, because meshing a tile
        // reads its eight neighbors — without them every tile grows a wall of side
        // faces at its border and the deck reads as a grid of boxes.
        List<(int X, int Z)> staleData = [];
        foreach ((int X, int Z) key in _data.Keys)
        {
            if (Math.Abs(key.X - _centerX) > radius + 1 || Math.Abs(key.Z - _centerZ) > radius + 1)
            {
                staleData.Add(key);
            }
        }

        foreach ((int X, int Z) key in staleData) _data.Remove(key);

        _pending.Clear();
        for (int z = _centerZ - radius; z <= _centerZ + radius; z++)
        for (int x = _centerX - radius; x <= _centerX + radius; x++)
        {
            if (!_tiles.ContainsKey((x, z))) _pending.Add((x, z));
        }

        _pending.Sort((a, b) => Distance(a).CompareTo(Distance(b)));
    }

    private int Distance((int X, int Z) tile)
    {
        int dx = tile.X - _centerX;
        int dz = tile.Z - _centerZ;
        return dx * dx + dz * dz;
    }

    /// <summary>
    /// Starts at most <see cref="VoxelConstants.CloudTileBuildsPerFrame"/> tiles.
    ///
    /// The cap exists for the same reason <see cref="VoxelConstants.MeshUploadsPerFrame"/>
    /// does: the first frame wants the whole deck at once, and that is a visible
    /// hitch on a screen that has nothing else to do yet.
    /// </summary>
    private void StartPending()
    {
        int budget = VoxelConstants.CloudTileBuildsPerFrame;

        while (budget-- > 0 && _pending.Count > 0 && _inFlight < MaxInFlight)
        {
            (int X, int Z) key = _pending[0];
            _pending.RemoveAt(0);
            StartTile(key);
        }
    }

    /// <summary>
    /// Main thread generates the tile and snapshots it; a worker meshes it.
    ///
    /// The split is PLAN.md section 4's, and the snapshot is what makes it safe:
    /// it is a private, immutable copy the instant it is built, so the worker
    /// shares no state with the deck at all.
    /// </summary>
    private void StartTile((int X, int Z) key)
    {
        long start = Stopwatch.GetTimestamp();

        Chunk chunk = TileData(key);
        PaddedSnapshot snapshot = PaddedSnapshot.Build(chunk, LookupNeighbor);

        RecordMainThreadCost(start);

        _inFlight++;
        _jobs.Add((_generation, key, snapshot, _meshStyle));
    }

    /// <summary>Main thread: turns finished meshes into nodes.</summary>
    private void UploadFinished()
    {
        while (_results.TryDequeue(out (
            int Generation,
            (int X, int Z) Key,
            MeshData? Visual,
            MeshData? Collision) result))
        {
            _inFlight--;
            TotalTileBuilds++;

            // The deck was dropped while this was in flight, so it was meshed
            // against a coverage threshold that no longer applies.
            if (result.Generation != _generation) continue;

            long start = Stopwatch.GetTimestamp();
            Upload(result.Key, result.Visual, result.Collision);
            RecordMainThreadCost(start);
        }
    }

    private void RecordMainThreadCost(long start)
    {
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        TotalTileMs += ms;
        if (ms > WorstTileMs) WorstTileMs = ms;
    }

    private void Upload((int X, int Z) key, MeshData? visual, MeshData? collision)
    {
        // Clear sky. No node, exactly as a uniform-air chunk produces none.
        if (visual is null || collision is null) return;

        Quads += visual.QuadCount;
        _tileQuads[key] = visual.QuadCount;

        Vector3 tilePosition = new(
            key.X * VoxelConstants.CloudTileWorldSize,
            0f,
            key.Z * VoxelConstants.CloudTileWorldSize);

        var node = new MeshInstance3D
        {
            Name = $"Cloud{key.X}_{key.Z}",
            Mesh = visual.ToArrayMesh(),
            MaterialOverride = _material,

            // No cloud shadows this phase (PLAN.md 5.1): casting one would mean
            // extending the shadow frustum to CloudAltitudeMeters, roughly twice
            // the view distance, which spends the shadow map on sky.
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,

            // The mesher emits unit cubes, so the cloud voxel size lands here and
            // nowhere else. Exactly the contract PLAN.md 6.2 needs for LOD.
            Position = tilePosition,
            Scale = Vector3.One * VoxelConstants.CloudVoxelMeters,
        };

        // Collision deliberately stays on the greedy cube hull while visuals can
        // change style. Bake scale into the faces so physics never sees a scaled
        // concave shape.
        var faces = new Vector3[collision.Indices.Length];
        for (int i = 0; i < collision.Indices.Length; i++)
        {
            faces[i] = collision.Vertices[collision.Indices[i]] * VoxelConstants.CloudVoxelMeters;
        }

        var shape = new ConcavePolygonShape3D();
        shape.SetFaces(faces);
        var collider = new CollisionShape3D
        {
            Name = $"CloudCollision{key.X}_{key.Z}",
            Position = tilePosition,
            Shape = shape,
        };

        AddChild(node);
        AddChild(collider);
        _tiles[key] = (node, collider);
    }

    private Chunk? LookupNeighbor(ChunkKey key)
    {
        // The deck is one tile tall; anything above or below it is open sky.
        if (key.Y != 0) return null;
        return _data.GetValueOrDefault((key.X, key.Z));
    }

    private Chunk TileData((int X, int Z) key)
    {
        if (_data.TryGetValue(key, out Chunk? cached)) return cached;

        var chunk = new Chunk(new ChunkKey(key.X, 0, key.Z));

        float originX = key.X * VoxelConstants.CloudTileWorldSize;
        float originZ = key.Z * VoxelConstants.CloudTileWorldSize;

        for (int lz = 0; lz < VoxelConstants.CloudTileVoxels; lz++)
        for (int lx = 0; lx < VoxelConstants.CloudTileVoxels; lx++)
        {
            int thickness = _field.Thickness(
                originX + lx * VoxelConstants.CloudVoxelMeters,
                originZ + lz * VoxelConstants.CloudVoxelMeters,
                _threshold);

            for (int ly = 0; ly < thickness; ly++)
            {
                chunk.Set(lx, ly, lz, VoxelType.Cloud);
            }
        }

        chunk.TryCollapse();
        _data[key] = chunk;
        return chunk;
    }

    /// <summary>
    /// Drops the whole deck and queues it again. Only the coverage threshold does
    /// this, and only when the quantized value actually moves.
    /// </summary>
    private void DropDeck()
    {
        _generation++;

        foreach ((MeshInstance3D mesh, CollisionShape3D collider) in _tiles.Values)
        {
            mesh.QueueFree();
            collider.QueueFree();
        }
        _tiles.Clear();
        _tileQuads.Clear();
        _data.Clear();
        _pending.Clear();
        _centered = false;
        Quads = 0;
    }
}
