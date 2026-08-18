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
///
/// From phase 5.1 the day cycle is pinned before the shutter opens — see
/// <see cref="CommandLine.TryGetFrozenPhase"/> for why a moving sun would break
/// the A/B diff technique the project relies on.
/// </summary>
public partial class Screenshot : Node
{
    private string _path = "";
    private ChunkManager? _world;
    private CloudLayer? _clouds;

    /// <summary>True when <c>--shot &lt;path&gt;</c> was passed after a bare <c>--</c>.</summary>
    public static bool Requested(out string path) =>
        CommandLine.TryGetValue(CommandLine.ShotFlag, out path);

    public static void InstallIfRequested(Node parent, ChunkManager? world = null, CloudLayer? clouds = null)
    {
        // --daycycle drives the shutter itself, and takes the same --shot path as
        // its output template.
        if (DayCycleShots.Requested(out _)) return;

        if (Requested(out string path))
        {
            parent.AddChild(new Screenshot { _path = path, _world = world, _clouds = clouds });
        }
    }

    public override async void _Ready()
    {
        int frames = await WorldSettle.Wait(this, _world);
        await WorldSettle.WaitForDrawnFrame(this);

        Image image = GetViewport().GetTexture().GetImage();
        Error result = image.SavePng(_path);

        GD.Print($"SHOT {(result == Error.Ok ? "ok" : result.ToString())} {_path} "
               + $"(settled after {frames} frames, {_world?.MeshNodes ?? 0} mesh nodes)");
        if (_clouds is not null) GD.Print($"  Clouds  : {_clouds.Summary()}");
        GetTree().Quit();
    }
}
