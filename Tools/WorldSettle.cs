using System.Threading.Tasks;
using Godot;

namespace VoxelGame;

/// <summary>
/// Waits for the streaming pipeline to go quiet.
///
/// From phase 4 the world is built by worker threads over many frames, so any
/// tool that renders after a fixed frame count photographs an empty sky — which
/// is exactly what <see cref="Screenshot"/> did the first time it ran against
/// <see cref="ChunkManager"/>. Shared out of it so
/// <see cref="DayCycleShots"/> cannot rediscover the same bug.
/// </summary>
public static class WorldSettle
{
    /// <summary>Frames the world gets to settle before a caller gives up and shoots anyway.</summary>
    public const int TimeoutFrames = 3600;

    /// <summary>
    /// Consecutive quiet frames required before the world counts as settled. One
    /// is not enough: the queues read empty on the very first frame, before the
    /// manager has asked for anything.
    /// </summary>
    private const int QuietFramesRequired = 10;

    /// <summary>Blocks until the world is quiet, returning how many frames it took.</summary>
    public static async Task<int> Wait(Node node, ChunkManager? world)
    {
        if (world is null) return 0;

        int frames = 0;
        int quiet = 0;

        while (frames < TimeoutFrames && quiet < QuietFramesRequired)
        {
            await node.ToSignal(node.GetTree(), SceneTree.SignalName.ProcessFrame);
            frames++;

            bool idle = world.PendingJobs == 0 && world.PendingResults == 0 && world.MeshNodes > 0;
            quiet = idle ? quiet + 1 : 0;
        }

        if (quiet < QuietFramesRequired)
        {
            GD.PushWarning($"World never settled in {TimeoutFrames} frames; continuing anyway.");
        }

        return frames;
    }

    /// <summary>
    /// Waits for a frame that has actually been drawn. Grabbing the viewport
    /// before that yields an empty image, whatever the world is doing.
    /// </summary>
    public static async Task WaitForDrawnFrame(Node node)
    {
        for (int i = 0; i < 5; i++)
        {
            await node.ToSignal(node.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await node.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }
}
