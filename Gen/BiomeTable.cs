using System;

namespace VoxelGame;

public enum BiomeKind : byte
{
    Plains,
    Forest,
    Desert,
    Tundra,
    Mountains,
}

/// <summary>RGB multipliers kept free of Godot so climate sampling remains engine-free.</summary>
public readonly record struct BiomeTint(float R, float G, float B);

/// <summary>All continuously blended terrain and appearance data for one column.</summary>
public readonly record struct BiomeSample(
    float Temperature,
    float Moisture,
    float PlainsWeight,
    float ForestWeight,
    float DesertWeight,
    float TundraWeight,
    float MountainWeight,
    float AmplitudeScale,
    float TerrainGain,
    float SoilDepthVoxels,
    float SnowLineVoxels,
    byte TintIndex)
{
    public static BiomeSample Default => new(
        0.5f, 0.5f,
        1f, 0f, 0f, 0f, 0f,
        1f, VoxelConstants.TerrainGain, VoxelConstants.SoilDepthVoxels,
        VoxelConstants.WorldHeightVoxels,
        10);

    public BiomeKind Dominant
    {
        get
        {
            float best = PlainsWeight;
            BiomeKind kind = BiomeKind.Plains;
            if (ForestWeight > best) { best = ForestWeight; kind = BiomeKind.Forest; }
            if (DesertWeight > best) { best = DesertWeight; kind = BiomeKind.Desert; }
            if (TundraWeight > best) { best = TundraWeight; kind = BiomeKind.Tundra; }
            if (MountainWeight > best) kind = BiomeKind.Mountains;
            return kind;
        }
    }

    public float Weight(BiomeKind kind) => kind switch
    {
        BiomeKind.Plains => PlainsWeight,
        BiomeKind.Forest => ForestWeight,
        BiomeKind.Desert => DesertWeight,
        BiomeKind.Tundra => TundraWeight,
        BiomeKind.Mountains => MountainWeight,
        _ => 0f,
    };
}

/// <summary>
/// Two very-low-frequency climate fields blended through a five-entry
/// Whittaker-style table. Every output is a weighted sum; no terrain parameter
/// switches at a biome border.
/// </summary>
public sealed class BiomeTable
{
    private readonly Noise _temperature;
    private readonly Noise _moisture;

    private readonly record struct Profile(
        float Temperature,
        float Moisture,
        float Amplitude,
        float Gain,
        float Soil,
        float SnowLine);

    private static readonly Profile[] Profiles =
    [
        new(0.62f, 0.48f, 0.88f, 0.55f, 6.0f, 392f), // Plains
        new(0.52f, 0.82f, 0.96f, 0.58f, 6.0f, 372f), // Forest
        new(0.88f, 0.16f, 0.76f, 0.52f, 4.0f, 512f), // Desert
        new(0.14f, 0.30f, 0.86f, 0.54f, 4.5f, 276f), // Tundra
        new(0.30f, 0.72f, 1.14f, 0.61f, 5.0f, 308f), // Mountains
    ];

    public BiomeTable(int seed)
    {
        _temperature = new Noise(seed ^ unchecked((int)0xA24BAEDCu));
        _moisture = new Noise(seed ^ 0x4CF5AD43);
    }

    public BiomeSample Sample(float worldXMetres, float worldZMetres)
    {
        float u = worldXMetres / VoxelConstants.BiomeWavelengthMeters;
        float v = worldZMetres / VoxelConstants.BiomeWavelengthMeters;

        // Offsets avoid the shared integer lattice where every gradient field is
        // exactly zero, and the 0.72 expansion lets the five table regions occupy
        // meaningful area despite gradient noise rarely reaching ±1.
        float temperature = Math.Clamp(
            0.5f + 0.72f * _temperature.Gradient2D(u + 17.31f, v - 9.17f), 0f, 1f);
        float moisture = Math.Clamp(
            0.5f + 0.72f * _moisture.Gradient2D(u - 5.73f, v + 21.41f), 0f, 1f);

        Span<float> weights = stackalloc float[Profiles.Length];
        float total = 0f;
        for (int i = 0; i < Profiles.Length; i++)
        {
            float dt = temperature - Profiles[i].Temperature;
            float dm = moisture - Profiles[i].Moisture;
            float weight = MathF.Exp(-(dt * dt + dm * dm) * 11f);
            weights[i] = weight;
            total += weight;
        }

        float amplitude = 0f;
        float gain = 0f;
        float soil = 0f;
        float snow = 0f;
        for (int i = 0; i < weights.Length; i++)
        {
            weights[i] /= total;
            amplitude += weights[i] * Profiles[i].Amplitude;
            gain += weights[i] * Profiles[i].Gain;
            soil += weights[i] * Profiles[i].Soil;
            snow += weights[i] * Profiles[i].SnowLine;
        }

        return new BiomeSample(
            temperature,
            moisture,
            weights[(int)BiomeKind.Plains],
            weights[(int)BiomeKind.Forest],
            weights[(int)BiomeKind.Desert],
            weights[(int)BiomeKind.Tundra],
            weights[(int)BiomeKind.Mountains],
            amplitude,
            gain,
            soil,
            snow,
            QuantizedTint(temperature, moisture));
    }

    /// <summary>One of exactly 16 climate tints: four temperature × four moisture bands.</summary>
    public static byte QuantizedTint(float temperature, float moisture)
    {
        int side = (int)MathF.Sqrt(VoxelConstants.BiomeTintSteps);
        int t = Math.Min(side - 1, (int)(Math.Clamp(temperature, 0f, 1f) * side));
        int m = Math.Min(side - 1, (int)(Math.Clamp(moisture, 0f, 1f) * side));
        return (byte)(m * side + t);
    }

    public static BiomeTint Tint(byte index)
    {
        int side = (int)MathF.Sqrt(VoxelConstants.BiomeTintSteps);
        float temperature = ((index % side) + 0.5f) / side;
        float moisture = ((index / side) + 0.5f) / side;
        float brightness = 1.06f - moisture * 0.10f;

        return new BiomeTint(
            (0.84f + temperature * 0.28f) * brightness,
            (0.88f + moisture * 0.17f + temperature * 0.03f) * brightness,
            (1.10f - temperature * 0.30f - moisture * 0.04f) * brightness);
    }
}
