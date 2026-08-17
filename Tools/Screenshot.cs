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

    private string _path = "";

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

    public static void InstallIfRequested(Node parent)
    {
        if (Requested(out string path))
        {
            parent.AddChild(new Screenshot { _path = path });
        }
    }

    public override async void _Ready()
    {
        // Let the scene settle, then wait for a frame that has actually been
        // drawn — grabbing the viewport before that yields an empty image.
        for (int i = 0; i < 5; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);

        Image image = GetViewport().GetTexture().GetImage();
        Error result = image.SavePng(_path);

        GD.Print($"SHOT {(result == Error.Ok ? "ok" : result.ToString())} {_path}");
        GetTree().Quit();
    }
}
