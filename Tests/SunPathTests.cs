using System;
using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

/// <summary>
/// The day cycle's arithmetic. None of this is visible in a screenshot until it
/// is badly wrong — a sun rising in the west looks like a sunset, and an ambient
/// curve that overshoots looks like a slightly flat afternoon right up until the
/// baked AO has stopped reading entirely.
/// </summary>
public class SunPathTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(-0.25f, 0.75f)]
    [InlineData(0f, 0f)]
    [InlineData(0.5f, 0.5f)]
    [InlineData(1f, 0f)]
    [InlineData(2.25f, 0.25f)]
    [InlineData(-1.1f, 0.9f)]
    public void WrapKeepsPhaseInUnitRange(float input, float expected)
    {
        Assert.Equal(expected, SunPath.Wrap(input), 4);
    }

    [Fact]
    public void SunIsDownAtMidnightAndUpAtNoon()
    {
        Assert.True(SunPath.Elevation(0f) < 0f, "midnight sun is above the horizon");
        Assert.True(SunPath.Elevation(0.5f) > 0f, "noon sun is below the horizon");
    }

    [Fact]
    public void SunSitsOnTheHorizonAtSunriseAndSunset()
    {
        Assert.Equal(0f, SunPath.Elevation(0.25f), 4);
        Assert.Equal(0f, SunPath.Elevation(0.75f), 4);
    }

    /// <summary>
    /// The one that catches a sign error in the arc. East is +X, so the sun has
    /// to be in the east at sunrise and the west at sunset — a swapped sign gives
    /// a perfectly plausible-looking day that runs backwards.
    /// </summary>
    [Fact]
    public void SunRisesInTheEastAndSetsInTheWest()
    {
        Assert.True(SunPath.Direction(0.25f).East > 0.9f, "sunrise is not in the east");
        Assert.True(SunPath.Direction(0.75f).East < -0.9f, "sunset is not in the west");
    }

    [Fact]
    public void DirectionIsUnitLength()
    {
        for (int i = 0; i < 64; i++)
        {
            (float east, float up, float north) = SunPath.Direction(i / 64f);
            float length = MathF.Sqrt(east * east + up * up + north * north);
            Assert.Equal(1f, length, 4);
        }
    }

    /// <summary>
    /// The tilt exists so noon is not straight overhead — both because a zenith
    /// sun flattens every vertical face and because it is the one direction
    /// <c>LookAt</c> cannot resolve against an up vector of +Y.
    /// </summary>
    [Fact]
    public void SunNeverPassesThroughTheZenith()
    {
        for (int i = 0; i < 512; i++)
        {
            float up = SunPath.Direction(i / 512f).Up;
            Assert.True(up < 0.99f, $"sun reached the zenith at phase {i / 512f}");
        }
    }

    [Fact]
    public void SunlightIsZeroAtNightAndOneAtNoon()
    {
        Assert.Equal(0f, SunPath.SunLight(0f), 4);
        Assert.Equal(0f, SunPath.SunLight(0.9f), 4);
        Assert.Equal(1f, SunPath.SunLight(0.5f), 4);
    }

    /// <summary>
    /// The fix for the ugliest bug in this phase. Zeroing the sun at elevation 0 is
    /// the obvious reading of "fade in at the horizon", and it made sunrise a blue
    /// landscape under an orange sky, because nothing warm was lighting the ground.
    /// The energy band straddles the horizon instead, and the shadow — the only
    /// thing that actually suffers from a grazing angle — is what gets held back.
    /// </summary>
    [Fact]
    public void SunStillLightsTheGroundAtTheHorizonButCastsNoShadow()
    {
        Assert.InRange(SunPath.SunLight(0.25f), 0.25f, 0.65f);
        Assert.InRange(SunPath.SunLight(0.75f), 0.25f, 0.65f);
        Assert.False(SunPath.SunCastsShadow(0.25f), "a sun on the horizon is casting shadows");
    }

    /// <summary>
    /// The other side of that trade: light must be gone well before midnight, or the
    /// sun is shining through the planet. The straddling band makes that a real risk
    /// rather than a theoretical one.
    /// </summary>
    [Fact]
    public void SunIsFullyDarkThroughTheMiddleOfTheNight()
    {
        for (int i = 0; i <= 32; i++)
        {
            float phase = SunPath.Wrap(0.85f + 0.3f * (i / 32f));
            Assert.Equal(0f, SunPath.SunLight(phase), 4);
        }
    }

    /// <summary>The sun and the moon must never light the world at the same time.</summary>
    [Fact]
    public void SunAndMoonAreNeverBothUp()
    {
        for (int i = 0; i < 512; i++)
        {
            float phase = i / 512f;
            Assert.True(SunPath.SunLight(phase) * SunPath.Moonlight(phase) < 0.001f,
                $"sun and moon both lit at phase {phase}");
        }
    }

    [Fact]
    public void SunlightRisesMonotonicallyFromSunriseToNoon()
    {
        float previous = -1f;
        for (int i = 0; i <= 64; i++)
        {
            float phase = 0.25f + 0.25f * (i / 64f);
            float sunLight = SunPath.SunLight(phase);
            Assert.True(sunLight >= previous, $"sunlight fell back at phase {phase}");
            previous = sunLight;
        }
    }

    [Fact]
    public void MoonlightIsTheSunsAntipode()
    {
        Assert.Equal(1f, SunPath.Moonlight(0f), 4);
        Assert.Equal(0f, SunPath.Moonlight(0.5f), 4);
    }

    [Fact]
    public void ShadowsAreOffWhileTheSunIsGrazingTheHorizon()
    {
        Assert.False(SunPath.SunCastsShadow(0.25f), "shadow cast by a sun exactly on the horizon");
        Assert.False(SunPath.SunCastsShadow(0.75f));
        Assert.True(SunPath.SunCastsShadow(0.5f));
    }

    /// <summary>
    /// Skylight is the project's only ambient-brightness control, and that is a
    /// measured fact: with a Sky ambient source and sky contribution at 1,
    /// <c>ambient_light_energy</c> is inert (an 11x change moved a render by 0.026
    /// of 765 per pixel — see CLAUDE.md). The ambient level is the sky's own
    /// brightness, so this curve is what makes night dark.
    /// </summary>
    [Fact]
    public void SkyLightSpansItsFullRangeAndOutlastsTheSun()
    {
        Assert.Equal(0f, SunPath.SkyLight(0f), 4);
        Assert.Equal(1f, SunPath.SkyLight(0.5f), 4);

        // Half-lit exactly at the horizon, which is what makes twilight symmetric.
        Assert.Equal(0.5f, SunPath.SkyLight(0.25f), 2);

        // And it must outlast the sun, or sunset is a light switch.
        Assert.True(SunPath.SkyLight(0.22f) > SunPath.SunLight(0.22f));
    }

    [Fact]
    public void HorizonGlowPeaksAtSunriseAndSunsetOnly()
    {
        Assert.Equal(1f, SunPath.HorizonGlow(0.25f), 3);
        Assert.Equal(1f, SunPath.HorizonGlow(0.75f), 3);
        Assert.Equal(0f, SunPath.HorizonGlow(0.5f), 4);
        Assert.Equal(0f, SunPath.HorizonGlow(0f), 4);
    }

    [Fact]
    public void SunlightIsWarmestAtTheHorizon()
    {
        Assert.Equal(1f, SunPath.Warmth(0.25f), 3);
        Assert.True(SunPath.Warmth(0.5f) < 0.1f, "noon sunlight is still warm-tinted");
    }

    [Fact]
    public void DayIsRoughlyHalfTheCycle()
    {
        int lit = 0;
        const int Samples = 1024;
        for (int i = 0; i < Samples; i++)
        {
            if (SunPath.Elevation(i / (float)Samples) > 0f) lit++;
        }

        float fraction = lit / (float)Samples;
        output.WriteLine($"daylight fraction: {fraction:P1}");
        Assert.InRange(fraction, 0.45f, 0.55f);
    }
}
