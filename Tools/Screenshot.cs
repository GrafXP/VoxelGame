using Godot;

namespace VoxelGame;

/// <summary>
/// Debug capture. Run the game with <c>-- --shot &lt;path&gt;</c> and it renders a
/// few frames, writes a PNG and quits.
///
/// This exists because <c>--headless</c> cannot do it: the headless renderer is a
/// stub, so the viewport has nothing to hand back. Several phases of PLAN.md end
/// at "it looks right on screen", and this is how that gets checked without a
/// human sitting in front of the window.
/// </summary>
public partial class Screenshot : Node
{
    private const string Flag = "--shot";

    /// <summary>Frames the world gets to settle before giving up and shooting anyway.</summary>
    private const int SettleTimeoutFrames = 3600;

    /// <summary>
    /// Consecutive quiet frames required before the world counts as settled. One
    /// is not enough: the queues read empty on the very first frame, before the
    /// manager has asked for anything.
    /// </summary>
    private const int QuietFramesRequired = 10;

    private string _path = "";
    private ChunkManager? _world;

    /// <summary>True when <c>--shot &lt;path&gt;</c> was passed after a bare <c>--</c>.</summary>
    public static bool Requested(out string path)
    {
        string[] args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == Flag)
            {
                path = args[i + 1];
                return true;
            }
        }

        path = "";
        return false;
    }

    public static void InstallIfRequested(Node parent, ChunkManager? world = null)
    {
        if (Requested(out string path))
        {
            parent.AddChild(new Screenshot { _path = path, _world = world });
        }
    }

    public override async void _Ready()
    {
        int frames = await WaitForWorld();

        // Then wait for a frame that has actually been drawn — grabbing the
        // viewport before that yields an empty image.
        for (int i = 0; i < 5; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

        Image image = GetViewport().GetTexture().GetImage();
        Error result = image.SavePng(_path);

        GD.Print($"SHOT {(result == Error.Ok ? "ok" : result.ToString())} {_path} "
               + $"(settled after {frames} frames, {_world?.MeshNodes ?? 0} mesh nodes)");
        GetTree().Quit();
    }

    /// <summary>
    /// Blocks until the streaming pipeline goes quiet.
    ///
    /// From phase 4 the world is built by worker threads over many frames, so a
    /// fixed frame count photographs an empty sky — which is exactly what it did
    /// the first time this ran against <see cref="ChunkManager"/>. Quiet means no
    /// jobs queued, no results waiting, and at least one chunk actually uploaded.
    /// </summary>
    private async System.Threading.Tasks.Task<int> WaitForWorld()
    {
        if (_world is null) return 0;

        int frames = 0;
        int quiet = 0;

        while (frames < SettleTimeoutFrames && quiet < QuietFramesRequired)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            frames++;

            bool idle = _world.PendingJobs == 0 && _world.PendingResults == 0 && _world.MeshNodes > 0;
            quiet = idle ? quiet + 1 : 0;
        }

        if (quiet < QuietFramesRequired)
        {
            GD.PushWarning($"World never settled in {SettleTimeoutFrames} frames; shooting anyway.");
        }

        return frames;
    }
}
