using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// The queue is the one piece of phase 4 that is genuinely concurrent, and the
/// two things it must never do are lose a job and fail to wake a worker. Both
/// failures look the same from the outside — terrain that just stops appearing —
/// so they are worth pinning down here rather than debugging through the renderer.
/// </summary>
public class JobQueueTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public void JobsComeBackInPriorityOrderNotInsertionOrder()
    {
        var queue = new JobQueue();

        // Deliberately scrambled: nearest last.
        queue.Push(ChunkJob.ForColumn(9, 0), 90);
        queue.Push(ChunkJob.ForColumn(3, 0), 30);
        queue.Push(ChunkJob.ForColumn(7, 0), 70);
        queue.Push(ChunkJob.ForColumn(1, 0), 10);

        Assert.Equal(1, Take(queue).Key.X);
        Assert.Equal(3, Take(queue).Key.X);
        Assert.Equal(7, Take(queue).Key.X);
        Assert.Equal(9, Take(queue).Key.X);
    }

    [Fact]
    public async Task AJobPushedWhileAWorkerWaitsWakesIt()
    {
        // The failure this catches is a push that does not pulse: the queue fills
        // up and every worker sleeps through it forever.
        var queue = new JobQueue();
        var taken = new TaskCompletionSource<ChunkJob>();

        var worker = new Thread(() =>
        {
            if (queue.TryTake(out ChunkJob job)) taken.SetResult(job);
        });
        worker.Start();

        // Give the worker a moment to actually reach the wait.
        Thread.Sleep(50);
        queue.Push(ChunkJob.ForMesh(new ChunkKey(4, 5, 6)), 0);

        ChunkJob delivered = await taken.Task.WaitAsync(Patience);

        Assert.Equal(new ChunkKey(4, 5, 6), delivered.Key);
        worker.Join(Patience);
    }

    [Fact]
    public void ClosingReleasesEveryBlockedWorker()
    {
        // This is shutdown: without it _ExitTree hangs on Join.
        var queue = new JobQueue();
        var released = new CountdownEvent(4);
        var threads = new List<Thread>();

        for (int i = 0; i < 4; i++)
        {
            var thread = new Thread(() =>
            {
                Assert.False(queue.TryTake(out _));
                released.Signal();
            });
            thread.Start();
            threads.Add(thread);
        }

        Thread.Sleep(50);
        queue.Close();

        Assert.True(released.Wait(Patience), "a worker stayed blocked after Close");
        foreach (Thread thread in threads) thread.Join(Patience);
    }

    [Fact]
    public void ClosingAbandonsQueuedWork()
    {
        var queue = new JobQueue();
        queue.Push(ChunkJob.ForColumn(0, 0), 0);
        queue.Close();

        Assert.True(queue.IsClosed);
        Assert.False(queue.TryTake(out _));
    }

    [Fact]
    public void PushingAfterCloseIsIgnored()
    {
        // A worker queueing a mesh job as the tree tears down must not resurrect
        // the queue behind the shutdown.
        var queue = new JobQueue();
        queue.Close();
        queue.Push(ChunkJob.ForColumn(0, 0), 0);

        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void EveryJobIsDeliveredExactlyOnceUnderContention()
    {
        // Many producers, many consumers, no losses and no duplicates. A dropped
        // job is a chunk that never appears; a duplicate is wasted meshing.
        const int producers = 4;
        const int perProducer = 500;
        const int consumers = 6;

        var queue = new JobQueue();
        var seen = new ConcurrentBag<ChunkKey>();
        var consumerThreads = new List<Thread>();

        for (int i = 0; i < consumers; i++)
        {
            var thread = new Thread(() =>
            {
                while (queue.TryTake(out ChunkJob job)) seen.Add(job.Key);
            });
            thread.Start();
            consumerThreads.Add(thread);
        }

        Parallel.For(0, producers, p =>
        {
            for (int i = 0; i < perProducer; i++)
            {
                queue.Push(ChunkJob.ForMesh(new ChunkKey(p, i, 0)), i);
            }
        });

        // Drain, then close so the consumers can exit.
        SpinWait.SpinUntil(() => queue.Count == 0, Patience);
        queue.Close();
        foreach (Thread thread in consumerThreads) thread.Join(Patience);

        Assert.Equal(producers * perProducer, seen.Count);
        Assert.Equal(producers * perProducer, new HashSet<ChunkKey>(seen).Count);
    }

    [Fact]
    public void ClearDropsQueuedWorkWithoutClosing()
    {
        var queue = new JobQueue();
        queue.Push(ChunkJob.ForColumn(1, 1), 0);
        queue.Push(ChunkJob.ForColumn(2, 2), 1);

        queue.Clear();

        Assert.Equal(0, queue.Count);
        Assert.False(queue.IsClosed);

        queue.Push(ChunkJob.ForColumn(3, 3), 0);
        Assert.Equal(3, Take(queue).Key.X);
    }

    [Fact]
    public void ColumnAndMeshJobsAreDistinguishable()
    {
        Assert.Equal(ChunkJobKind.Column, ChunkJob.ForColumn(2, 3).Kind);
        Assert.Equal(ChunkJobKind.Mesh, ChunkJob.ForMesh(new ChunkKey(1, 2, 3)).Kind);

        // A column job addresses a column, so only X and Z carry meaning.
        ChunkJob column = ChunkJob.ForColumn(2, 3);
        Assert.Equal(2, column.Key.X);
        Assert.Equal(3, column.Key.Z);
    }

    [Fact]
    public void RemovingMeshJobsKeepsColumnRequestsAndMeshMetadata()
    {
        var queue = new JobQueue();
        var key = new ChunkKey(4, 5, 6);
        queue.Push(ChunkJob.ForMesh(key, TerrainMeshStyle.Faceted, 12), 0);
        queue.Push(ChunkJob.ForColumn(2, 3), 1);

        queue.RemoveMeshJobs();

        Assert.Equal(1, queue.Count);
        ChunkJob column = Take(queue);
        Assert.Equal(ChunkJobKind.Column, column.Kind);

        ChunkJob mesh = ChunkJob.ForMesh(key, TerrainMeshStyle.Faceted, 12);
        Assert.Equal(TerrainMeshStyle.Faceted, mesh.Style);
        Assert.Equal(12, mesh.Revision);
    }

    private static ChunkJob Take(JobQueue queue)
    {
        Assert.True(queue.TryTake(out ChunkJob job));
        return job;
    }
}
