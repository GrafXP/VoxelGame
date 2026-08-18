using System;

namespace VoxelGame;

/// <summary>
/// Where the sun is and how hard it shines, as a pure function of the time of
/// day (PLAN.md phase 5.1).
///
/// Engine-free on purpose: the arc, the horizon fade and the ambient curve are
/// the parts that can be wrong in ways a screenshot will not show — a sun that
/// rises in the west, an ambient curve that crosses zero, energy that comes back
/// after sunset — and they are worth unit-testing without an engine.
/// <see cref="DayCycle"/> is the thin Godot layer that turns these numbers into a
/// light transform.
///
/// Phase runs 0..1 over one day: <b>0 is midnight, 0.25 sunrise, 0.5 noon,
/// 0.75 sunset.</b>
/// </summary>
public static class SunPath
{
    /// <summary>Wraps a phase into <c>[0, 1)</c>, for negative values too.</summary>
    public static float Wrap(float phase)
    {
        float wrapped = phase % 1f;
        return wrapped < 0f ? wrapped + 1f : wrapped;
    }

    /// <summary>
    /// Direction from the world to the sun, as (east, up, north). Unit length.
    ///
    /// The arc is tilted out of the vertical plane by
    /// <see cref="VoxelConstants.SunArcTilt"/>, which is what stops the sun
    /// passing exactly overhead at noon — see the constant for why that matters
    /// both visually and numerically.
    /// </summary>
    public static (float East, float Up, float North) Direction(float phase)
    {
        // Sunrise at 0.25 has to put the sun on the horizon and rising, so the
        // angle is measured from there.
        float angle = MathF.Tau * (Wrap(phase) - 0.25f);

        float east = MathF.Cos(angle);
        float up = MathF.Sin(angle);
        float north = VoxelConstants.SunArcTilt;

        float length = MathF.Sqrt(east * east + up * up + north * north);
        return (east / length, up / length, north / length);
    }

    /// <summary>
    /// Sine of the sun's angle above the horizon: 1 at the top of its arc,
    /// negative while it is down. This is the value everything else keys off.
    /// </summary>
    public static float Elevation(float phase) => Direction(phase).Up;

    /// <summary>
    /// How much of the sun's light reaches the ground, in <c>[0, 1]</c>.
    ///
    /// The band deliberately <b>straddles</b> the horizon: it opens at
    /// <c>-SunHorizonBelow</c> and saturates at <c>+SunHorizonFade</c>, so the sun
    /// still delivers a substantial fraction of its light at the exact moment it
    /// touches the horizon.
    ///
    /// The first version zeroed the energy at elevation 0 to avoid shadow acne, and
    /// it made sunrise the worst-looking minute of the day: with no warm direct
    /// light at all, the terrain was lit only by a blue-purple zenith while the fog
    /// took its color from a bright orange horizon, so the world came out
    /// <i>blue under an orange sky</i>. Acne is a property of the <i>shadow</i>, not
    /// of the light — so the shadow is what gets held back, in
    /// <see cref="SunCastsShadow"/>, and the light is free to warm the ground.
    /// </summary>
    public static float SunLight(float phase) => Straddle(Elevation(phase));

    /// <summary>
    /// Moonlight, in <c>[0, 1]</c>.
    ///
    /// <b>Not</b> the sun's curve mirrored. The moon sits at the sun's antipode, so
    /// a straddling band would put it on its own horizon at exactly the moment the
    /// sun is on ours — and light the world twice through both sunrise and sunset.
    /// It opens only once the sun is clear of the horizon on the way down, which
    /// keeps the two strictly disjoint, and fades in slowly over the twilight.
    /// </summary>
    public static float Moonlight(float phase) =>
        Ramp(-Elevation(phase) - VoxelConstants.SunHorizonFade, VoxelConstants.TwilightBand);

    /// <summary>
    /// True once the sun is clear of the grazing band and its shadow is worth
    /// casting.
    ///
    /// This is the acne guard, and it is now the <i>only</i> thing the grazing band
    /// holds back. A directional light near the horizon rakes shadows across the
    /// whole world at an angle the shadow map cannot resolve.
    /// </summary>
    public static bool SunCastsShadow(float phase) => Elevation(phase) > VoxelConstants.SunHorizonFade;

    /// <summary>Ramp across a band straddling the horizon — see <see cref="SunLight"/>.</summary>
    private static float Straddle(float elevation)
    {
        float below = VoxelConstants.SunHorizonBelow;
        return Ramp(elevation + below, below + VoxelConstants.SunHorizonFade);
    }

    /// <summary>
    /// How lit the <i>sky</i> is, over a much wider band than
    /// <see cref="SunLight"/> — 0 well before the sun comes up, 1 well after.
    ///
    /// The two cannot share a curve. Sunlight has to be gone the moment the sun
    /// is, or it shines through the planet; skylight has to survive that, or
    /// sunset is a light switch and the most interesting minute of the day is
    /// spent in the dark. This is the twilight.
    /// </summary>
    public static float SkyLight(float phase)
    {
        float band = VoxelConstants.TwilightBand;
        return Ramp(Elevation(phase) + band, 2f * band);
    }

    /// <summary>
    /// How strongly the horizon is burning, peaking at 1 exactly at sunrise and
    /// sunset and falling to 0 by the time the sun is clear of the twilight band in
    /// either direction.
    ///
    /// Squared, and that matters more than it sounds. A linear falloff over the
    /// whole twilight band still had the sky half sunset-pink with the sun 7 degrees
    /// up, which washed the entire world — sky, fog and the sky-derived ambient — to
    /// a flat pink for a quarter of the day. Squaring pulls the burn back to the few
    /// minutes either side of the horizon, where it belongs.
    /// </summary>
    public static float HorizonGlow(float phase)
    {
        float distance = MathF.Abs(Elevation(phase)) / VoxelConstants.TwilightBand;
        if (distance >= 1f) return 0f;

        float glow = 1f - Ramp(distance, 1f);
        return glow * glow;
    }

    /// <summary>
    /// How warm the sunlight is: 1 at the horizon, 0 overhead. Callers lerp their own
    /// colors with it; the color table itself is a Godot type and stays out of here.
    ///
    /// Shares <see cref="VoxelConstants.TwilightBand"/> with the sky on purpose. A
    /// wider band here left a gold sun raking across terrain under a sky that had
    /// already gone blue — the light and the sky disagreeing about what time it was.
    /// One band keeps every warm thing in the scene on the same schedule.
    /// </summary>
    public static float Warmth(float phase) =>
        1f - Ramp(Elevation(phase), VoxelConstants.TwilightBand);

    /// <summary>Smooth 0..1 ramp of <paramref name="value"/> over <c>[0, width]</c>.</summary>
    private static float Ramp(float value, float width)
    {
        if (value <= 0f) return 0f;
        if (value >= width) return 1f;

        float t = value / width;
        return t * t * (3f - 2f * t);
    }
}
