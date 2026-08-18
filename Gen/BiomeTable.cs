using System;

namespace VoxelGame;

public enum BiomeKind : byte
{
    Plains,
    Forest,
    Desert,
    Tundra,
    Mountains,
    Savanna,
    Jungle,
    Taiga,
    Swamp,
    Badlands,
    Alpine,
    Meadow,
    Steppe,
    Woodland,
}

/// <summary>RGB multipliers kept free of Godot so climate sampling remains engine-free.</summary>
public readonly record struct BiomeTint(float R, float G, float B);

/// <summary>The full blended biome membership without per-column heap allocations.</summary>
public readonly record struct BiomeWeights(
    float Plains,
    float Forest,
    float Desert,
    float Tundra,
    float Mountains,
    float Savanna,
    float Jungle,
    float Taiga,
    float Swamp,
    float Badlands,
    float Alpine,
    float Meadow,
    float Steppe,
    float Woodland)
{
    public float Sum => Plains + Forest + Desert + Tundra + Mountains + Savanna + Jungle
                      + Taiga + Swamp + Badlands + Alpine + Meadow + Steppe + Woodland;

    public float Weight(BiomeKind kind) => kind switch
    {
        BiomeKind.Plains => Plains,
        BiomeKind.Forest => Forest,
        BiomeKind.Desert => Desert,
        BiomeKind.Tundra => Tundra,
        BiomeKind.Mountains => Mountains,
        BiomeKind.Savanna => Savanna,
        BiomeKind.Jungle => Jungle,
        BiomeKind.Taiga => Taiga,
        BiomeKind.Swamp => Swamp,
        BiomeKind.Badlands => Badlands,
        BiomeKind.Alpine => Alpine,
        BiomeKind.Meadow => Meadow,
        BiomeKind.Steppe => Steppe,
        BiomeKind.Woodland => Woodland,
        _ => 0f,
    };

    public static BiomeWeights Pure(BiomeKind kind) => new(
        kind == BiomeKind.Plains ? 1f : 0f,
        kind == BiomeKind.Forest ? 1f : 0f,
        kind == BiomeKind.Desert ? 1f : 0f,
        kind == BiomeKind.Tundra ? 1f : 0f,
        kind == BiomeKind.Mountains ? 1f : 0f,
        kind == BiomeKind.Savanna ? 1f : 0f,
        kind == BiomeKind.Jungle ? 1f : 0f,
        kind == BiomeKind.Taiga ? 1f : 0f,
        kind == BiomeKind.Swamp ? 1f : 0f,
        kind == BiomeKind.Badlands ? 1f : 0f,
        kind == BiomeKind.Alpine ? 1f : 0f,
        kind == BiomeKind.Meadow ? 1f : 0f,
        kind == BiomeKind.Steppe ? 1f : 0f,
        kind == BiomeKind.Woodland ? 1f : 0f);
}

/// <summary>All continuously blended terrain, vegetation and appearance data for one column.</summary>
public readonly record struct BiomeSample(
    float Temperature,
    float Moisture,
    float Relief,
    float Variation,
    float SurfacePatch,
    BiomeWeights Weights,
    float AmplitudeScale,
    float TerrainGain,
    float SoilDepthVoxels,
    float SnowLineVoxels,
    float HeightOffsetVoxels,
    float DomainWarpScale,
    float TreeDensity,
    float PlantDensity,
    float Rockiness,
    byte TintIndex)
{
    public static BiomeSample Default => new(
        0.5f, 0.5f, 0.3f, 0f, 0.5f,
        BiomeWeights.Pure(BiomeKind.Plains),
        1f, VoxelConstants.TerrainGain, VoxelConstants.SoilDepthVoxels,
        VoxelConstants.WorldHeightVoxels, 0f, 1f, 0.08f, 0.34f, 0.05f, 10);

    public float PlainsWeight => Weights.Plains;
    public float ForestWeight => Weights.Forest;
    public float DesertWeight => Weights.Desert;
    public float TundraWeight => Weights.Tundra;
    public float MountainWeight => Weights.Mountains;
    public float SavannaWeight => Weights.Savanna;
    public float JungleWeight => Weights.Jungle;
    public float TaigaWeight => Weights.Taiga;
    public float SwampWeight => Weights.Swamp;
    public float BadlandsWeight => Weights.Badlands;
    public float AlpineWeight => Weights.Alpine;
    public float MeadowWeight => Weights.Meadow;
    public float SteppeWeight => Weights.Steppe;
    public float WoodlandWeight => Weights.Woodland;

    public BiomeKind Dominant
    {
        get
        {
            BiomeKind bestKind = BiomeKind.Plains;
            float bestWeight = -1f;
            foreach (BiomeKind kind in Enum.GetValues<BiomeKind>())
            {
                float weight = Weight(kind);
                if (weight <= bestWeight) continue;
                bestWeight = weight;
                bestKind = kind;
            }
            return bestKind;
        }
    }

    public float Weight(BiomeKind kind) => Weights.Weight(kind);
}

/// <summary>
/// Temperature, moisture and broad relief blended through a fourteen-entry
/// Whittaker-style table. A separate 180 m field changes each profile from
/// within, so distant parts of one biome share an identity without being copies.
/// </summary>
public sealed class BiomeTable
{
    private readonly Noise _temperature;
    private readonly Noise _moisture;
    private readonly Noise _relief;
    private readonly Noise _variation;
    private readonly Noise _patch;

    private readonly record struct Profile(
        float Temperature,
        float Moisture,
        float Relief,
        float Amplitude,
        float Gain,
        float Soil,
        float SnowLine,
        float HeightOffset,
        float Warp,
        float Trees,
        float Plants,
        float Rockiness);

    // Array order is BiomeKind order. These are parameters blended into one
    // terrain function, never a switch between separate height functions.
    private static readonly Profile[] Profiles =
    [
        new(0.60f, 0.46f, 0.28f, 0.86f, 0.545f, 6.2f, 400f,   0f, 0.88f, 0.08f, 0.34f, 0.05f), // Plains
        new(0.50f, 0.72f, 0.38f, 0.94f, 0.575f, 6.5f, 372f,   2f, 1.00f, 0.72f, 0.28f, 0.10f), // Forest
        new(0.90f, 0.10f, 0.26f, 0.72f, 0.510f, 3.5f, 512f, -10f, 0.72f, 0.01f, 0.02f, 0.18f), // Desert
        new(0.12f, 0.28f, 0.30f, 0.82f, 0.530f, 4.2f, 262f,  -4f, 0.80f, 0.03f, 0.12f, 0.30f), // Tundra
        new(0.40f, 0.52f, 0.86f, 1.18f, 0.615f, 4.8f, 306f,  20f, 1.18f, 0.12f, 0.12f, 0.78f), // Mountains
        new(0.80f, 0.36f, 0.34f, 0.82f, 0.540f, 4.5f, 512f,  -2f, 0.86f, 0.16f, 0.24f, 0.12f), // Savanna
        new(0.80f, 0.88f, 0.44f, 1.02f, 0.600f, 7.2f, 512f,   4f, 1.10f, 0.86f, 0.46f, 0.08f), // Jungle
        new(0.24f, 0.66f, 0.42f, 0.98f, 0.580f, 5.8f, 286f,   4f, 1.02f, 0.70f, 0.22f, 0.22f), // Taiga
        new(0.58f, 0.92f, 0.12f, 0.64f, 0.505f, 7.5f, 430f, -16f, 0.62f, 0.38f, 0.52f, 0.02f), // Swamp
        new(0.78f, 0.16f, 0.76f, 1.06f, 0.585f, 3.0f, 512f,  12f, 1.14f, 0.01f, 0.03f, 0.82f), // Badlands
        new(0.14f, 0.46f, 0.92f, 1.24f, 0.625f, 3.5f, 244f,  30f, 1.20f, 0.01f, 0.05f, 0.94f), // Alpine
        new(0.46f, 0.62f, 0.14f, 0.74f, 0.525f, 7.0f, 390f,  -5f, 0.70f, 0.06f, 0.66f, 0.02f), // Meadow
        new(0.66f, 0.24f, 0.18f, 0.78f, 0.525f, 4.2f, 470f,  -5f, 0.76f, 0.03f, 0.18f, 0.14f), // Steppe
        new(0.58f, 0.58f, 0.52f, 1.00f, 0.585f, 5.8f, 360f,   7f, 1.06f, 0.42f, 0.32f, 0.18f), // Woodland
    ];

    public BiomeTable(int seed)
    {
        _temperature = new Noise(seed ^ unchecked((int)0xA24BAEDCu));
        _moisture = new Noise(seed ^ 0x4CF5AD43);
        _relief = new Noise(seed ^ unchecked((int)0x8CB92BA7u));
        _variation = new Noise(seed ^ 0x27D4EB2F);
        _patch = new Noise(seed ^ unchecked((int)0xD1B54A35u));
    }

    public BiomeSample Sample(float worldXMetres, float worldZMetres)
    {
        float u = worldXMetres / VoxelConstants.BiomeWavelengthMeters;
        float v = worldZMetres / VoxelConstants.BiomeWavelengthMeters;
        float ru = worldXMetres / VoxelConstants.BiomeReliefWavelengthMeters;
        float rv = worldZMetres / VoxelConstants.BiomeReliefWavelengthMeters;

        float temperature = Math.Clamp(
            0.5f + 0.78f * _temperature.Gradient2D(u + 17.31f, v - 9.17f), 0f, 1f);
        float moisture = Math.Clamp(
            0.5f + 0.78f * _moisture.Gradient2D(u - 5.73f, v + 21.41f), 0f, 1f);
        float relief = Math.Clamp(
            0.5f + 0.84f * _relief.Gradient2D(ru + 31.17f, rv - 13.61f), 0f, 1f);
        float variation = Math.Clamp(
            1.55f * _variation.Gradient2D(
                worldXMetres / VoxelConstants.BiomeVariationWavelengthMeters + 7.13f,
                worldZMetres / VoxelConstants.BiomeVariationWavelengthMeters - 18.47f),
            -1f,
            1f);
        float patch = Math.Clamp(
            0.5f + 1.35f * _patch.Gradient2D(
                worldXMetres / VoxelConstants.BiomePatchWavelengthMeters - 11.29f,
                worldZMetres / VoxelConstants.BiomePatchWavelengthMeters + 4.83f),
            0f,
            1f);

        Span<float> weights = stackalloc float[Profiles.Length];
        float total = 0f;
        for (int i = 0; i < Profiles.Length; i++)
        {
            float dt = temperature - Profiles[i].Temperature;
            float dm = moisture - Profiles[i].Moisture;
            float dr = relief - Profiles[i].Relief;
            float weight = MathF.Exp(-(dt * dt + dm * dm) * 17f - dr * dr * 9f);
            weights[i] = weight;
            total += weight;
        }

        float amplitude = 0f;
        float gain = 0f;
        float soil = 0f;
        float snow = 0f;
        float heightOffset = 0f;
        float warp = 0f;
        float trees = 0f;
        float plants = 0f;
        float rockiness = 0f;
        for (int i = 0; i < weights.Length; i++)
        {
            weights[i] /= total;
            amplitude += weights[i] * Profiles[i].Amplitude;
            gain += weights[i] * Profiles[i].Gain;
            soil += weights[i] * Profiles[i].Soil;
            snow += weights[i] * Profiles[i].SnowLine;
            heightOffset += weights[i] * Profiles[i].HeightOffset;
            warp += weights[i] * Profiles[i].Warp;
            trees += weights[i] * Profiles[i].Trees;
            plants += weights[i] * Profiles[i].Plants;
            rockiness += weights[i] * Profiles[i].Rockiness;
        }

        amplitude *= 1f + variation * (0.045f + rockiness * 0.045f);
        gain = Math.Clamp(gain + variation * 0.012f, 0.49f, 0.64f);
        soil = Math.Clamp(soil + variation * 0.70f, 2.5f, 8f);
        snow += variation * 10f;
        heightOffset += variation * (3f + rockiness * 4f);
        warp *= 1f + variation * 0.10f;
        trees = Math.Clamp(trees * (1f + variation * 0.28f), 0f, 0.92f);
        plants = Math.Clamp(plants * (1f + variation * 0.35f), 0f, 0.78f);
        rockiness = Math.Clamp(rockiness + variation * 0.10f, 0f, 1f);

        var blendedWeights = new BiomeWeights(
            weights[0], weights[1], weights[2], weights[3], weights[4], weights[5], weights[6],
            weights[7], weights[8], weights[9], weights[10], weights[11], weights[12], weights[13]);

        return new BiomeSample(
            temperature, moisture, relief, variation, patch, blendedWeights,
            amplitude, gain, soil, snow, heightOffset, warp, trees, plants,
            rockiness, QuantizedTint(temperature, moisture));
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
        float brightness = 1.08f - moisture * 0.14f;

        return new BiomeTint(
            (0.78f + temperature * 0.35f) * brightness,
            (0.84f + moisture * 0.22f + temperature * 0.04f) * brightness,
            (1.10f - temperature * 0.34f - moisture * 0.06f) * brightness);
    }
}
