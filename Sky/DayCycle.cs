using System;
using Godot;

namespace VoxelGame;

/// <summary>
/// The clock, and the thin Godot layer over <see cref="SunPath"/> that turns it
/// into light (PLAN.md phase 5.1).
///
/// One phase value drives everything: the sun's transform, energy and color, the
/// moon, the three sky colors, the fog and the ambient level. Nothing else in the
/// project decides any of those, which is what keeps a sunset from being four
/// unrelated animations that drift apart.
///
/// It also owns the weather, because weather is a modifier on exactly the same
/// four things — see <see cref="Weather"/> for why that is one number rather than
/// a state machine.
/// </summary>
public partial class DayCycle : Node
{
    /// <summary>
    /// Sky palette at noon, held close to what phases 3 and 4 actually shipped.
    ///
    /// Two constraints meet here and both are measured, not aesthetic. The
    /// environment takes its ambient <i>from the sky</i>, so sky brightness and
    /// <c>ambient_light_energy</c> multiply — and CLAUDE.md phase 3 fixed the
    /// latter at 0.35 as the point where the palette keeps its color and the baked
    /// AO still reads. A prettier, brighter blue quietly undoes that measurement.
    ///
    /// The horizon is <c>Main.tscn</c>'s original <c>fog_light_color</c>, and that
    /// is not a coincidence: through phase 4 the sky material was left at Godot's
    /// defaults, which are grey, and every bit of blue in those screenshots came
    /// from fog tinting the sky. Driving the fog from the horizon color — which is
    /// what makes distance fade into the sky, and what gives a sunset reach — means
    /// this value inherits that job.
    /// </summary>
    private static readonly Color DayTop = new(0.38f, 0.50f, 0.72f);
    private static readonly Color DayHorizon = new(0.65f, 0.72f, 0.82f);

    /// <summary>Sky palette at the moment the sun touches the horizon.</summary>
    private static readonly Color DuskTop = new(0.24f, 0.24f, 0.44f);
    private static readonly Color DuskHorizon = new(0.94f, 0.50f, 0.26f);

    /// <summary>Sky palette at midnight.</summary>
    private static readonly Color NightTop = new(0.015f, 0.025f, 0.06f);
    private static readonly Color NightHorizon = new(0.05f, 0.07f, 0.13f);

    private static readonly Color SunNoonColor = new(1.00f, 0.97f, 0.90f);
    private static readonly Color SunHorizonColor = new(1.00f, 0.60f, 0.32f);
    private static readonly Color MoonColor = new(0.62f, 0.72f, 1.00f);
    private static readonly Color UnderwaterFogColor = new(0.035f, 0.16f, 0.22f);

    private readonly Weather _weather = new();

    private DirectionalLight3D _sun = null!;
    private DirectionalLight3D _moon = null!;
    private SkyCube _sunCube = null!;
    private SkyCube _moonCube = null!;
    private Godot.Environment _environment = null!;
    private Sky _skyResource = null!;
    private ProceduralSkyMaterial _sky = null!;

    private double _elapsed;
    private float? _forcedWetness;
    private bool _underwater;
    private float _viewDistanceScale = 1f;

    /// <summary>Time of day: 0 midnight, 0.25 sunrise, 0.5 noon, 0.75 sunset.</summary>
    public float Phase { get; set; } = VoxelConstants.DayStartPhase;

    /// <summary>
    /// Freezes the clock. Every unattended run pins it — a sun that moved between
    /// two renders makes every pixel of an A/B diff differ, which is the technique
    /// CLAUDE.md uses to verify anything low-contrast.
    /// </summary>
    public bool Paused { get; set; }

    /// <summary>Current wetness in <c>[0, 1]</c>. Read by <see cref="Rain"/> and <see cref="CloudLayer"/>.</summary>
    public float Wetness { get; private set; }

    public int ViewDistanceChunks { get; private set; } = VoxelConstants.ViewDistanceChunks;

    /// <summary>
    /// Adopts the sun and the environment already in <c>Main.tscn</c> and adds a
    /// moon beside them. Returns null if the scene has neither, which is the
    /// headless smoke-test case.
    /// </summary>
    public static DayCycle? Install(Node3D root)
    {
        var sun = root.GetNodeOrNull<DirectionalLight3D>("Sun");
        var worldEnvironment = root.GetNodeOrNull<WorldEnvironment>("WorldEnvironment");

        if (sun is null || worldEnvironment?.Environment is null)
        {
            GD.PushWarning("DayCycle: no Sun or WorldEnvironment in the scene; sky left static.");
            return null;
        }

        var moon = new DirectionalLight3D
        {
            Name = "Moon",
            LightColor = MoonColor,

            // The moon never casts one. Two shadow-casting directional lights
            // means two shadow maps for a light that is a tenth of the sun's
            // strength, and at night the terrain silhouette carries the scene.
            ShadowEnabled = false,
        };
        root.AddChild(moon);

        var cycle = new DayCycle
        {
            Name = "DayCycle",
            _sun = sun,
            _moon = moon,
            _environment = worldEnvironment.Environment,
        };

        Sky sky = worldEnvironment.Environment.Sky;
        cycle._skyResource = sky;
        cycle._sky = (ProceduralSkyMaterial)sky.SkyMaterial;

        sun.DirectionalShadowMaxDistance = VoxelConstants.ShadowMaxDistanceMeters;

        cycle._sunCube = SkyCube.Install(root, "SunCube", VoxelConstants.SunCubeMeters, VoxelConstants.SunOverdrive);
        cycle._moonCube = SkyCube.Install(root, "MoonCube", VoxelConstants.MoonCubeMeters, VoxelConstants.MoonOverdrive);

        cycle.Configure();
        root.AddChild(cycle);
        return cycle;
    }

    public override void _Process(double delta)
    {
        if (!Paused)
        {
            _elapsed += delta;
            Phase = SunPath.Wrap(Phase + (float)delta / VoxelConstants.SecondsPerDay);
            if (_forcedWetness is null) Wetness = _weather.WetnessAt((float)_elapsed);
        }

        Apply();
    }

    /// <summary>
    /// Pins the clock to <paramref name="phase"/> and stops it. What
    /// <c>--time</c>, <c>--shot</c>, <c>--fly</c> and <c>--walk</c> all use.
    /// </summary>
    public void Freeze(float phase)
    {
        Phase = SunPath.Wrap(phase);
        Paused = true;
        Apply();
    }

    /// <summary>Keeps clear-weather fog and directional shadows aligned to the live view ring.</summary>
    public void SetViewDistanceChunks(int chunks)
    {
        ViewDistanceChunks = Math.Clamp(
            chunks,
            VoxelConstants.MinViewDistanceChunks,
            VoxelConstants.MaxStreamingDistanceChunks);
        _viewDistanceScale = ViewDistanceChunks / (float)VoxelConstants.ViewDistanceChunks;
        _sun.DirectionalShadowMaxDistance = ViewDistanceChunks * VoxelConstants.ChunkWorldSize;
        Apply();
    }

    /// <summary>
    /// Pins the weather and stops the field driving it.
    ///
    /// Every unattended run pins it to clear, for the same reason the clock is
    /// pinned: <c>--fly</c> and <c>--walk</c> are compared against phase 4's
    /// numbers, and 5,000 transparent particles and a closed-over cloud deck are
    /// not the same scene. <c>--wetness</c> is how rain gets measured on purpose.
    /// </summary>
    public void ForceWetness(float wetness)
    {
        _forcedWetness = Mathf.Clamp(wetness, 0f, 1f);
        Wetness = _forcedWetness.Value;
        Apply();
    }

    /// <summary>Switches the shared environment between atmospheric and underwater fog.</summary>
    public void SetUnderwater(bool underwater)
    {
        if (_underwater == underwater) return;
        _underwater = underwater;
        Apply();
    }

    private void Configure()
    {
        // The mesher bakes AO into vertex colors and the palette is deliberately
        // dim (CLAUDE.md phase 3); a specular highlight on top of that reads as
        // wet plastic.
        _sun.ShadowEnabled = true;
        _environment.FogEnabled = true;
        _environment.FogMode = Godot.Environment.FogModeEnum.Depth;
        _environment.FogDensity = VoxelConstants.FogMaxDensity;
        _environment.AmbientLightSource = Godot.Environment.AmbientSource.Sky;

        // THE bug of this phase, and it was invisible in every still frame taken
        // at one time of day. With a Sky ambient source the world is lit by the
        // sky's radiance cubemap, and that map is baked once unless the sky is
        // told otherwise — so recoloring the sky recolored the *background* and
        // left the terrain lit by whatever the sky looked like on the first frame.
        // Midnight rendered as a black sky over a brightly sunlit landscape.
        //
        // RealTime regenerates it every frame, and it caps radiance_size at 256 —
        // 128 is plenty for a gradient sky with no detail to resolve.
        _skyResource.RadianceSize = Sky.RadianceSizeEnum.Size128;
        _skyResource.ProcessMode = Sky.ProcessModeEnum.Realtime;

        // The sky material's own sun disc is kept as a tight glow only — the visible
        // body is a cube (see SkyCube), and two suns of different shapes in the same
        // sky is worse than either alone. Godot's default half-angle is 30 degrees,
        // a haze over a sixth of the sky; 2 degrees sits just inside the cube's own
        // 2.9 and reads as the light bleeding around it.
        _sky.SunAngleMax = 2.0f;
        _sky.SunCurve = 0.02f;
    }

    private void Apply()
    {
        float sunLight = SunPath.SunLight(Phase);
        float skyLight = SunPath.SkyLight(Phase);
        float glow = SunPath.HorizonGlow(Phase);
        float warmth = SunPath.Warmth(Phase);
        float transmission = Weather.SunTransmission(Wetness);

        PointAt(_sun, SunPath.Direction(Phase));
        _sun.LightEnergy = VoxelConstants.SunPeakEnergy * sunLight * transmission;
        _sun.LightColor = SunNoonColor.Lerp(SunHorizonColor, warmth);

        // Below the grazing band the shadow is both ugly and pointless: a
        // directional light near the horizon rakes shadows across the whole world
        // at an angle the shadow map cannot resolve.
        _sun.ShadowEnabled = SunPath.SunCastsShadow(Phase);

        (float east, float up, float north) = SunPath.Direction(Phase);
        var moonDirection = (-east, -up, -north);
        PointAt(_moon, moonDirection);

        float moonLight = SunPath.Moonlight(Phase);
        _moon.LightEnergy = VoxelConstants.MoonPeakEnergy * moonLight * transmission;

        // The bodies follow the camera so they read as being at infinity. Overcast
        // hides them, which is the same `transmission` the light already uses.
        Camera3D? camera = GetViewport().GetCamera3D();
        if (camera is not null)
        {
            Vector3 eye = camera.GlobalPosition;
            _sunCube.PointAt(eye, SunPath.Direction(Phase), _sun.LightColor, SunPath.SkyLight(Phase) * transmission);
            _moonCube.PointAt(eye, moonDirection, MoonColor, moonLight * transmission);
        }

        // The horizon burns; the zenith only warms. Pushing both all the way to
        // the dusk palette gives a flat orange dome — a real sunset is a bright
        // band under a sky that is still deep blue overhead, and the gradient is
        // most of what sells it.
        Color top = NightTop.Lerp(DayTop, skyLight).Lerp(DuskTop, glow * 0.35f);
        Color horizon = NightHorizon.Lerp(DayHorizon, skyLight).Lerp(DuskHorizon, glow * 0.85f);

        // Overcast desaturates the sky toward the horizon's own grey rather than
        // simply darkening it — a dim blue sky reads as dusk, not as weather.
        Color overcast = horizon.Lerp(new Color(0.42f, 0.44f, 0.47f) * Mathf.Max(skyLight, 0.08f), Wetness);
        horizon = horizon.Lerp(overcast, Wetness);
        top = top.Lerp(overcast, Wetness * 0.8f);

        _sky.SkyTopColor = top;
        _sky.SkyHorizonColor = horizon;
        _sky.GroundHorizonColor = horizon;
        _sky.GroundBottomColor = top * 0.4f;

        // Fog takes the horizon's color, so distance fades into the sky instead of
        // into a fixed grey — which is what makes a sunset reach the far terrain.
        //
        // But dimmed by the light level, and that is not cosmetic. At sunrise the
        // horizon is a bright orange while the ground is barely lit, so undimmed
        // fog is three times brighter than the terrain it covers and the landscape
        // dissolves into haze at 40 m instead of silhouetting against the sky. The
        // factor reaches 1 in daylight. Distance is handled separately below by
        // depth fog, which must hide LOD0's finite outer edge.
        if (_underwater)
        {
            _environment.FogMode = Godot.Environment.FogModeEnum.Exponential;
            _environment.FogDensity = VoxelConstants.UnderwaterFogDensity;
            _environment.FogLightColor = UnderwaterFogColor * (0.35f + 0.65f * skyLight);
        }
        else
        {
            _environment.FogMode = Godot.Environment.FogModeEnum.Depth;
            _environment.FogDensity = VoxelConstants.FogMaxDensity;
            _environment.FogLightColor = horizon * (0.4f + 0.6f * skyLight);
            _environment.FogDepthBegin = Weather.FogDepthBegin(Wetness, _viewDistanceScale);
            _environment.FogDepthEnd = Weather.FogDepthEnd(Wetness, _viewDistanceScale);
        }
    }

    /// <summary>
    /// Aims a directional light down the given direction.
    ///
    /// A <see cref="DirectionalLight3D"/> shines along its own -Z, so the node is
    /// parked out along the direction and made to look back at the origin. The arc
    /// tilt in <see cref="SunPath"/> is what keeps that direction away from
    /// straight up, which is the one case <c>LookAt</c> cannot resolve against an
    /// up vector of +Y.
    /// </summary>
    private static void PointAt(DirectionalLight3D light, (float East, float Up, float North) direction)
    {
        var offset = new Vector3(direction.East, direction.Up, direction.North) * 100f;
        light.LookAtFromPosition(offset, Vector3.Zero, Vector3.Up);
    }
}
