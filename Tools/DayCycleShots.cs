using Godot;

namespace VoxelGame;

/// <summary>
/// Renders one day as a contact sheet: <c>-- --daycycle &lt;n&gt; --shot &lt;path&gt;</c>
/// writes <c>n</c> PNGs at even phases across 24 hours and quits.
///
/// <b>A 20-minute day cannot be verified by watching it.</b> That is the whole
/// reason this exists — a sunrise is checked by putting eight frames side by side,
/// the same way phase 2's ambient occlusion was checked by diffing two renders
/// rather than by staring harder at one. The world is streamed once and then held
/// still; only the clock moves between frames, so the sheet isolates the lighting
/// from everything else.
///
/// <c>--wetness</c> forces the weather alongside it, because rain that arrives on
/// its own schedule cannot be photographed on demand.
/// </summary>
public partial class DayCycleShots : Node
{
    private int _count;
    private string _template = "";
    private ChunkManager? _world;
    private DayCycle? _cycle;
    private CloudLayer? _clouds;

    /// <summary>True when <c>--daycycle &lt;n&gt;</c> was passed with a shot path.</summary>
    public static bool Requested(out int count)
    {
        count = 0;
        if (!CommandLine.TryGetFloat(CommandLine.DayCycleFlag, out float value)) return false;
        if (!Screenshot.Requested(out _)) return false;

        count = Mathf.Max(1, Mathf.RoundToInt(value));
        return true;
    }

    public static void InstallIfRequested(Node parent, ChunkManager? world, DayCycle? cycle, CloudLayer? clouds)
    {
        if (!Requested(out int count)) return;

        CommandLine.TryGetValue(CommandLine.ShotFlag, out string path);
        parent.AddChild(new DayCycleShots
        {
            _count = count,
            _template = path,
            _world = world,
            _cycle = cycle,
            _clouds = clouds,
        });
    }

    public override async void _Ready()
    {
        int frames = await WorldSettle.Wait(this, _world);

        if (CommandLine.TryGetFloat(CommandLine.WetnessFlag, out float wetness))
        {
            _cycle?.ForceWetness(wetness);
        }

        GD.Print($"DAYCYCLE {_count} shots (world settled after {frames} frames, "
               + $"{_world?.MeshNodes ?? 0} mesh nodes)");
        if (_clouds is not null) GD.Print($"  Clouds  : {_clouds.Summary()}");

        for (int i = 0; i < _count; i++)
        {
            float phase = i / (float)_count;
            _cycle?.Freeze(phase);

            await WorldSettle.WaitForDrawnFrame(this);

            string path = PathFor(i);
            Error result = GetViewport().GetTexture().GetImage().SavePng(path);

            GD.Print($"  {i:D2}  phase {phase:F3}  {Clock(phase)}  "
                   + $"elev {SunPath.Elevation(phase),6:F3}  "
                   + $"sun {SunPath.SunLight(phase):F2}  sky {SunPath.SkyLight(phase):F2}  "
                   + $"shadow {(SunPath.SunCastsShadow(phase) ? "on " : "off")}  "
                   + $"{(result == Error.Ok ? "ok" : result.ToString())} {path}");
        }

        GetTree().Quit();
    }

    /// <summary>Turns the shot path into a numbered series beside it.</summary>
    private string PathFor(int index)
    {
        string directory = System.IO.Path.GetDirectoryName(_template) ?? ".";
        string stem = System.IO.Path.GetFileNameWithoutExtension(_template);
        return System.IO.Path.Combine(directory, $"{stem}_{index:D2}.png");
    }

    /// <summary>Phase as a wall clock, because "0.708" is not a time of day to anyone.</summary>
    private static string Clock(float phase)
    {
        int minutes = Mathf.RoundToInt(SunPath.Wrap(phase) * 24f * 60f) % (24 * 60);
        return $"{minutes / 60:D2}:{minutes % 60:D2}";
    }
}
