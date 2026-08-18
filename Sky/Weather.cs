using System;

namespace VoxelGame;

/// <summary>
/// The weather, as a single number (PLAN.md phase 5.1).
///
/// One slow noise over time produces a <i>wetness</i> in <c>[0, 1]</c>, and that
/// one value simultaneously thickens the cloud deck, dims the sun, closes the fog
/// in and starts the rain. Driving all four from one number is the whole
/// difference between "it is raining" and "three unrelated things switched on" —
/// and it is why this is a value rather than a state machine.
///
/// Noise rather than a random roll so weather drifts instead of flickering, and a
/// pure function of elapsed time so it is reproducible and testable without an
/// engine.
/// </summary>
public sealed class Weather
{
    private readonly Noise _noise;

    public Weather(int seed = VoxelConstants.WorldSeed) => _noise = new Noise(seed ^ 0x7A11E5D3);

    /// <summary>
    /// The underlying field at <paramref name="seconds"/>, in <c>[0, 1]</c> and
    /// centered on 0.5.
    ///
    /// Public because the two constants that shape the weather are thresholds on
    /// <i>this</i> distribution, and gradient noise does not reach its nominal
    /// extremes — a threshold of 0.9 would simply mean it never rains.
    /// <c>WeatherTests</c> reports the percentiles the constants were set from.
    /// </summary>
    public float RawAt(float seconds)
    {
        float t = seconds / VoxelConstants.WeatherPeriodSeconds;

        // Fbm2D with a fixed second coordinate is a 1D slice of the field. Three
        // octaves is enough for a front to have some structure without the
        // weather changing its mind every few seconds.
        return _noise.Fbm2D(t, 0.5f, 3, VoxelConstants.TerrainLacunarity, 0.5f) * 0.5f + 0.5f;
    }

    /// <summary>
    /// Wetness at <paramref name="seconds"/> since the world began.
    ///
    /// Dry below <see cref="VoxelConstants.WeatherWetThreshold"/>, fully wet at
    /// <see cref="VoxelConstants.WeatherWetFull"/>, smooth in between so a storm
    /// arrives rather than appearing. Both ends are measured off
    /// <see cref="RawAt"/>'s real distribution: rescaling against the nominal
    /// <c>[threshold, 1]</c> instead caps the world's worst weather at about half
    /// strength, because the field never gets anywhere near 1.
    /// </summary>
    public float WetnessAt(float seconds)
    {
        float raw = RawAt(seconds);

        float threshold = VoxelConstants.WeatherWetThreshold;
        if (raw <= threshold) return 0f;

        float span = MathF.Max(1e-4f, VoxelConstants.WeatherWetFull - threshold);
        float ramp = Math.Clamp((raw - threshold) / span, 0f, 1f);
        return ramp * ramp * (3f - 2f * ramp);
    }

    /// <summary>Cloud density threshold for a given wetness — lower means more sky covered.</summary>
    public static float CloudThreshold(float wetness) =>
        VoxelConstants.CloudThresholdClear
        + (VoxelConstants.CloudThresholdRain - VoxelConstants.CloudThresholdClear) * wetness;

    /// <summary>
    /// The cloud threshold quantized to <see cref="VoxelConstants.CloudThresholdSteps"/>.
    ///
    /// Changing the threshold rebuilds every tile in the deck, so it must not
    /// follow a continuously drifting wetness — that would re-mesh the whole sky
    /// on every frame it rained.
    /// </summary>
    public static float QuantizedCloudThreshold(float wetness)
    {
        int steps = VoxelConstants.CloudThresholdSteps;
        float quantized = MathF.Round(Math.Clamp(wetness, 0f, 1f) * steps) / steps;
        return CloudThreshold(quantized);
    }

    /// <summary>Where depth fog begins. Rain closes the world in from nearby.</summary>
    public static float FogDepthBegin(float wetness) =>
        FogDepthBegin(wetness, 1f);

    /// <summary>
    /// Runtime-view-distance version. Rain keeps its configured near distance,
    /// unless a short debug view already ends sooner than that.
    /// </summary>
    public static float FogDepthBegin(float wetness, float clearDistanceScale)
    {
        float clear = VoxelConstants.FogDepthBeginClear * MathF.Max(0.01f, clearDistanceScale);
        float rain = MathF.Min(VoxelConstants.FogDepthBeginRain, clear);
        return clear + (rain - clear) * wetness;
    }

    /// <summary>Where depth fog reaches full opacity.</summary>
    public static float FogDepthEnd(float wetness) =>
        FogDepthEnd(wetness, 1f);

    public static float FogDepthEnd(float wetness, float clearDistanceScale)
    {
        float clear = VoxelConstants.FogDepthEndClear * MathF.Max(0.01f, clearDistanceScale);
        float rain = MathF.Min(VoxelConstants.FogDepthEndRain, clear);
        return clear + (rain - clear) * wetness;
    }

    /// <summary>
    /// How much of the sun survives the overcast. Not linear in wetness: the
    /// first cloud cover costs the most light, and heavy rain is not black.
    /// </summary>
    public static float SunTransmission(float wetness) => 1f - 0.75f * MathF.Sqrt(Math.Clamp(wetness, 0f, 1f));
}
