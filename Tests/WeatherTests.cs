using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

/// <summary>
/// Weather is one number driving four effects, so the number itself is what has
/// to be right. The thing worth measuring is how much of the time it rains: a
/// threshold on a noise field is not a probability, and guessing at it gives
/// either permanent drizzle or a world where the rain never runs.
/// </summary>
public class WeatherTests(ITestOutputHelper output)
{
    private const float Day = VoxelConstants.SecondsPerDay;

    [Fact]
    public void WetnessStaysInUnitRange()
    {
        var weather = new Weather();
        for (int i = 0; i < 20000; i++)
        {
            float wetness = weather.WetnessAt(i * 2f);
            Assert.InRange(wetness, 0f, 1f);
        }
    }

    [Fact]
    public void WetnessIsDeterministic()
    {
        var a = new Weather(1234);
        var b = new Weather(1234);
        for (int i = 0; i < 200; i++)
        {
            Assert.Equal(a.WetnessAt(i * 7f), b.WetnessAt(i * 7f), 6);
        }
    }

    /// <summary>
    /// Where <see cref="VoxelConstants.WeatherWetThreshold"/> and
    /// <see cref="VoxelConstants.WeatherWetFull"/> come from. Gradient noise does
    /// not reach its nominal extremes, so the wet band has to be placed against
    /// the field's real distribution — the first attempt used a nominal ceiling
    /// of 1 and capped the heaviest storm in the world at half strength.
    /// </summary>
    [Fact]
    public void RawFieldPercentilesBracketTheWetBand()
    {
        var weather = new Weather();
        const int Samples = 40000;

        float[] raw = new float[Samples];
        for (int i = 0; i < Samples; i++)
        {
            raw[i] = weather.RawAt(i * (Day * 40f / Samples));
        }

        System.Array.Sort(raw);
        float P(float q) => raw[(int)((Samples - 1) * q)];

        output.WriteLine($"raw field over 40 days — min {raw[0]:F3}, p50 {P(0.5f):F3}, "
                       + $"p90 {P(0.9f):F3}, p99 {P(0.99f):F3}, max {raw[Samples - 1]:F3}");

        Assert.InRange(VoxelConstants.WeatherWetThreshold, P(0.5f), P(0.99f));
        Assert.True(VoxelConstants.WeatherWetFull <= raw[Samples - 1],
            $"the field never reaches WeatherWetFull ({VoxelConstants.WeatherWetFull}), "
            + $"so it can never rain properly; max is {raw[Samples - 1]:F3}");
    }

    /// <summary>
    /// The measurement the threshold constant is set from. Rain should be an event
    /// you notice, not the ambient state of the world.
    ///
    /// The band was originally placed to leave it raining ~11% of the time, which
    /// played as too frequent, so the threshold moved from 0.62 to 0.70 and this
    /// range moved with it. Note that this is the fraction of time it is raining
    /// <i>somewhere</i>: <see cref="Rain"/> then gates on cloud cover overhead, so
    /// the fraction of time it rains on the player is lower again.
    /// </summary>
    [Fact]
    public void ItRainsSomeOfTheTime()
    {
        var weather = new Weather();
        const int Samples = 20000;
        int wet = 0;
        float peak = 0f;

        for (int i = 0; i < Samples; i++)
        {
            float wetness = weather.WetnessAt(i * (Day * 20f / Samples));
            if (wetness > 0.05f) wet++;
            if (wetness > peak) peak = wetness;
        }

        float fraction = wet / (float)Samples;
        output.WriteLine($"wet fraction over 20 days: {fraction:P1}, peak wetness {peak:F2}");

        Assert.InRange(fraction, 0.01f, 0.12f);
        Assert.True(peak > 0.9f, $"weather never got properly wet (peak {peak:F2})");
    }

    /// <summary>
    /// Weather has to drift, not flicker. A storm arriving inside a second is a bug
    /// in the field's wavelength, and it is invisible in any single sample.
    ///
    /// The bound is 0.08 rather than 0.05 because narrowing the wet band to make rain
    /// rarer necessarily steepens the ramp across it — the same swing in the
    /// underlying field now covers more of the 0..1 output. Measured worst is 0.055
    /// per two seconds, i.e. a full dry-to-soaked transition takes about 35 s, which
    /// is still a front arriving rather than a switch being thrown.
    /// </summary>
    [Fact]
    public void WeatherChangesSlowly()
    {
        var weather = new Weather();
        float worst = 0f;

        for (int i = 0; i < 20000; i++)
        {
            float t = i * 2f;
            float delta = System.MathF.Abs(weather.WetnessAt(t + 2f) - weather.WetnessAt(t));
            if (delta > worst) worst = delta;
        }

        output.WriteLine($"worst wetness change over 2 s: {worst:F4}");
        Assert.True(worst < 0.08f, $"weather changed by {worst:F3} in two seconds");
    }

    [Fact]
    public void EveryEffectMovesInTheRightDirectionWithWetness()
    {
        Assert.True(Weather.CloudThreshold(1f) < Weather.CloudThreshold(0f), "rain did not thicken the deck");
        Assert.True(Weather.FogDepthBegin(1f) < Weather.FogDepthBegin(0f), "rain did not bring the fog nearer");
        Assert.True(Weather.FogDepthEnd(1f) < Weather.FogDepthEnd(0f), "rain did not shorten visibility");
        Assert.True(Weather.SunTransmission(1f) < Weather.SunTransmission(0f), "rain did not dim the sun");
    }

    [Fact]
    public void ClearWeatherUsesTheConfiguredOuterRingFade()
    {
        Assert.Equal(VoxelConstants.FogDepthBeginClear, Weather.FogDepthBegin(0f), 6);
        Assert.Equal(VoxelConstants.FogDepthEndClear, Weather.FogDepthEnd(0f), 6);
        Assert.Equal(1f, Weather.SunTransmission(0f), 6);
        Assert.Equal(VoxelConstants.CloudThresholdClear, Weather.CloudThreshold(0f), 6);
    }

    /// <summary>
    /// Quantization is what stops a drifting wetness from re-meshing the entire
    /// sky every frame it rains. It must therefore actually take a small number
    /// of distinct values.
    /// </summary>
    [Fact]
    public void QuantizedThresholdTakesFewDistinctValues()
    {
        var seen = new System.Collections.Generic.HashSet<float>();
        for (int i = 0; i <= 1000; i++)
        {
            seen.Add(Weather.QuantizedCloudThreshold(i / 1000f));
        }

        output.WriteLine($"distinct cloud thresholds: {seen.Count}");
        Assert.True(seen.Count <= VoxelConstants.CloudThresholdSteps + 1,
            $"{seen.Count} distinct thresholds from {VoxelConstants.CloudThresholdSteps} steps");
    }
}
