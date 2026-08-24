using System.Collections.Generic;
using System.Threading;

namespace VoxelGame;

/// <summary>Which stage of the pipeline (PLAN.md section 4) a work item represents.</summary>
public enum ChunkJobKind : byte
{
    /// <summary>
    /// Sample one column's heightmap, generate all
    /// <see cref="VoxelConstants.WorldHeightChunks"/> chunks stacked in it, and
    /// queue mesh jobs for the few that are not uniform.
    /// </summary>
    Column,

    /// <summary>Snapshot one chunk's 26-neighborhood and run its selected mesher.</summary>
    Mesh,
}

/// <summary>
/// One queued work item. For <see cref="ChunkJobKind.Column"/> only X and Z of
/// the key is meaningful. Mesh jobs also carry the selected extractor and its
/// revision so a late result from a previous live mode cannot replace new work.
/// </summary>
public readonly record struct ChunkJob(
    ChunkJobKind Kind,
    ChunkKey Key,
    TerrainMeshStyle Style = TerrainMeshStyle.Cubes,
    int Revision = 0)
{
    public static ChunkJob ForColumn(int chunkX, int chunkZ) =>
        new(ChunkJobKind.Column, new ChunkKey(chunkX, 0, chunkZ));

    public static ChunkJob ForMesh(
        ChunkKey key,
        TerrainMeshStyle style = TerrainMeshStyle.Cubes,
        int revision = 0) =>
        new(ChunkJobKind.Mesh, key, style, revision);
}

/// <summary>
/// The worker queue: blocking, and ordered by distance to the player so the
/// nearby chunks finish before the outer ring (PLAN.md phase 4). Priority is
/// radial and deliberately has no facing-direction input.
///
/// A plain <see cref="System.Collections.Concurrent.BlockingCollection{T}"/>
/// would give the blocking half but not the ordering, and ordering is the half
/// that decides whether terrain appears in front of you or fills in at random.
/// So this is a <see cref="PriorityQueue{TElement, TPriority}"/> behind a monitor:
/// workers <see cref="Monitor.Wait"/> on the same gate that guards the queue, and
/// a push pulses one of them awake.
///
/// Engine-free, so the concurrency is unit-testable without standing up Godot.
/// </summary>
public sealed class JobQueue
{
    private readonly PriorityQueue<ChunkJob, long> _queue = new();
    private readonly object _gate = new();
    private bool _closed;

    public int Count
    {
        get { lock (_gate) return _queue.Count; }
    }

    public bool IsClosed
    {
        get { lock (_gate) return _closed; }
    }

    /// <summary>Queues work. Lower <paramref name="priority"/> is taken first.</summary>
    public void Push(ChunkJob job, long priority)
    {
        lock (_gate)
        {
            if (_closed) return;
            _queue.Enqueue(job, priority);
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>
    /// Blocks until work is available, then returns the highest-priority item.
    /// Returns false only once the queue has been closed, which is how worker
    /// threads learn to exit.
    /// </summary>
    public bool TryTake(out ChunkJob job)
    {
        lock (_gate)
        {
            while (_queue.Count == 0 && !_closed)
            {
                Monitor.Wait(_gate);
            }

            // Closing abandons whatever is still queued on purpose: on shutdown
            // the remaining work is by definition work nobody will ever see.
            if (_closed)
            {
                job = default;
                return false;
            }

            job = _queue.Dequeue();
            return true;
        }
    }

    /// <summary>Drops everything queued without waking anyone. In-flight jobs finish.</summary>
    public void Clear()
    {
        lock (_gate) _queue.Clear();
    }

    /// <summary>
    /// Drops queued mesh work while retaining column generation. Used when the
    /// live mesher changes: old meshes are stale, but losing column requests
    /// would leave permanent holes because those columns are already marked as
    /// requested by the streaming manager.
    /// </summary>
    public void RemoveMeshJobs()
    {
        lock (_gate)
        {
            var retained = new List<(ChunkJob Job, long Priority)>();
            while (_queue.TryDequeue(out ChunkJob job, out long priority))
            {
                if (job.Kind == ChunkJobKind.Column) retained.Add((job, priority));
            }

            foreach ((ChunkJob job, long priority) in retained)
            {
                _queue.Enqueue(job, priority);
            }
        }
    }

    /// <summary>Releases every blocked worker so they can exit. Not reversible.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            Monitor.PulseAll(_gate);
        }
    }
}
