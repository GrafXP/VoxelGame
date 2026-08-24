using Godot;

namespace VoxelGame;

/// <summary>
/// The game's own command line — everything after a bare <c>--</c>, which is what
/// <see cref="OS.GetCmdlineUserArgs"/> hands back. One place so the whole debug
/// surface is visible at once:
///
/// <list type="bullet">
/// <item><c>--shot &lt;path&gt;</c> — render one settled frame to a PNG and quit.</item>
/// <item><c>--fly &lt;seconds&gt;</c> — fly the camera in a straight line and report frame times.</item>
/// <item><c>--walk &lt;seconds&gt;</c> — walk the player over terrain and report what happened to them.</item>
/// <item><c>--freecam</c> — no player; the free-fly camera drives, as in phases 0–4.</item>
/// <item><c>--time &lt;0..1&gt;</c> — freeze the day cycle at a phase (0 midnight, 0.5 noon).</item>
/// <item><c>--daycycle &lt;n&gt;</c> — render n shots across one day into <c>--shot</c>'s directory.</item>
/// <item><c>--wetness &lt;0..1&gt;</c> — force the weather, so rain can be photographed on demand.</item>
/// <item><c>--yaw &lt;degrees&gt;</c> / <c>--pitch &lt;degrees&gt;</c> — aim the view, so the sky can be photographed.</item>
/// <item><c>--x &lt;meters&gt;</c> / <c>--z &lt;meters&gt;</c> — start a debug run at a chosen world column.</item>
/// <item><c>--hud</c> — keep the debug HUD visible in an unattended screenshot.</item>
/// <item><c>--mesh &lt;cubes|heightfield|faceted|organic&gt;</c> — choose the initial terrain mesher.</item>
/// </list>
/// </summary>
public static class CommandLine
{
    public const string ShotFlag = "--shot";
    public const string FlyFlag = "--fly";
    public const string WalkFlag = "--walk";
    public const string FreecamFlag = "--freecam";
    public const string TimeFlag = "--time";
    public const string DayCycleFlag = "--daycycle";
    public const string WetnessFlag = "--wetness";
    public const string YawFlag = "--yaw";
    public const string PitchFlag = "--pitch";
    public const string PositionXFlag = "--x";
    public const string PositionZFlag = "--z";
    public const string DebugHudFlag = "--hud";
    public const string MeshStyleFlag = "--mesh";

    /// <summary>
    /// True when a debug tool is driving. Nothing may grab the real mouse cursor
    /// in that case — an unattended run that captures the pointer is a run that
    /// has taken the machine hostage.
    /// </summary>
    public static bool Unattended =>
        HasFlag(ShotFlag) || HasFlag(FlyFlag) || HasFlag(WalkFlag) || HasFlag(DayCycleFlag);

    /// <summary>
    /// Time of day an unattended run should be pinned to.
    ///
    /// Not cosmetic. The A/B diff workflow in CLAUDE.md compares two renders pixel
    /// by pixel to check anything low-contrast, and a sun that moved between them
    /// makes every pixel differ. A moving sun would also leave <c>--fly</c> and
    /// <c>--walk</c> measuring a slightly different scene on every run.
    /// </summary>
    public static bool TryGetFrozenPhase(out float phase)
    {
        if (TryGetFloat(TimeFlag, out phase)) return true;

        phase = VoxelConstants.UnattendedPhase;
        return Unattended;
    }

    public static bool HasFlag(string flag)
    {
        foreach (string arg in OS.GetCmdlineUserArgs())
        {
            if (arg == flag) return true;
        }
        return false;
    }

    /// <summary>Reads the argument following <paramref name="flag"/>.</summary>
    public static bool TryGetValue(string flag, out string value)
    {
        string[] args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] != flag) continue;
            value = args[i + 1];
            return true;
        }

        value = "";
        return false;
    }

    public static bool TryGetFloat(string flag, out float value)
    {
        if (TryGetValue(flag, out string text) && float.TryParse(text, out value)) return true;

        value = 0f;
        return false;
    }
}
