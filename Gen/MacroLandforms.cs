using System;

namespace VoxelGame;

public enum MacroLandformKind : byte
{
    None,
    MountainRange,
    GrandCanyon,
}

/// <summary>One immutable horizon-scale landform descriptor.</summary>
public readonly record struct MacroLandform(
    MacroLandformKind Kind,
    float CenterX,
    float CenterZ,
    float LongRadius,
    float ShortRadius,
    float Angle,
    float AmplitudeVoxels,
    float BendPhase)
{
    public static MacroLandform None => new(
        MacroLandformKind.None, 0f, 0f, 0f, 0f, 0f, 0f, 0f);
}

public readonly record struct MacroLandformSample(
    MacroLandformKind Kind,
    float Shape,
    float Envelope,
    float Channel,
    float AmplitudeVoxels);

/// <summary>
/// Kilometer-spaced mountain chains and winding terraced canyon corridors.
/// Supports remain compact and non-overlapping, so a point evaluates only nine
/// hash descriptors and at most one profile. This is deliberately a macro layer,
/// separate from the 20–32 m local features in <see cref="TerrainFeatures"/>.
/// </summary>
public sealed class MacroLandforms
{
    private readonly int _seed;

    public MacroLandforms(int seed) => _seed = seed;

    public bool TrySample(float mx, float mz, out MacroLandformSample sample)
    {
        float spacing = VoxelConstants.MacroLandformCellMeters;
        int cellX = (int)MathF.Floor(mx / spacing);
        int cellZ = (int)MathF.Floor(mz / spacing);

        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            MacroLandform feature = FeatureAt(cellX + dx, cellZ + dz);
            if (feature.Kind == MacroLandformKind.None) continue;
            if (TryProfile(feature, mx, mz, out sample)) return true;
        }

        sample = default;
        return false;
    }

    public MacroLandform FeatureAt(int cellX, int cellZ)
    {
        float selector = Unit(Hash(_seed, cellX, cellZ, 0x8DA6B343u));
        MacroLandformKind kind = selector switch
        {
            < 0.42f => MacroLandformKind.None,
            < 0.72f => MacroLandformKind.MountainRange,
            _ => MacroLandformKind.GrandCanyon,
        };
        if (kind == MacroLandformKind.None) return MacroLandform.None;

        float spacing = VoxelConstants.MacroLandformCellMeters;
        float jitter = VoxelConstants.MacroLandformJitterMeters;
        float centerX = (cellX + 0.5f) * spacing
            + Signed(Hash(_seed, cellX, cellZ, 0xD8163841u)) * jitter;
        float centerZ = (cellZ + 0.5f) * spacing
            + Signed(Hash(_seed, cellX, cellZ, 0xCB1AB31Fu)) * jitter;
        float longRadius = Lerp(
            VoxelConstants.MacroLandformLongRadiusMinMeters,
            VoxelConstants.MacroLandformLongRadiusMaxMeters,
            Unit(Hash(_seed, cellX, cellZ, 0x165667B1u)));
        float shortRadius = kind == MacroLandformKind.MountainRange
            ? Lerp(
                VoxelConstants.MountainRangeShortRadiusMinMeters,
                VoxelConstants.MountainRangeShortRadiusMaxMeters,
                Unit(Hash(_seed, cellX, cellZ, 0xD3A2646Cu)))
            : Lerp(
                VoxelConstants.GrandCanyonShortRadiusMinMeters,
                VoxelConstants.GrandCanyonShortRadiusMaxMeters,
                Unit(Hash(_seed, cellX, cellZ, 0xD3A2646Cu)));
        float amplitude = kind == MacroLandformKind.MountainRange
            ? Lerp(
                VoxelConstants.MountainRangeAmplitudeMinVoxels,
                VoxelConstants.MountainRangeAmplitudeMaxVoxels,
                Unit(Hash(_seed, cellX, cellZ, 0xFD7046C5u)))
            : Lerp(
                VoxelConstants.GrandCanyonDepthMinVoxels,
                VoxelConstants.GrandCanyonDepthMaxVoxels,
                Unit(Hash(_seed, cellX, cellZ, 0xFD7046C5u)));

        return new MacroLandform(
            kind,
            centerX,
            centerZ,
            longRadius,
            shortRadius,
            Unit(Hash(_seed, cellX, cellZ, 0xB55A4F09u)) * MathF.Tau,
            amplitude,
            Unit(Hash(_seed, cellX, cellZ, 0xA24BAED5u)) * MathF.Tau);
    }

    /// <summary>Applies a sampled range/canyon while preserving world headroom and a dry canyon floor.</summary>
    public static float ApplyHeight(
        MacroLandformSample sample,
        float baseHeightVoxels,
        BiomeSample biome)
    {
        if (sample.Kind == MacroLandformKind.MountainRange)
        {
            float affinity = 0.68f + 0.34f * Math.Clamp(
                biome.Relief * 0.55f
                + biome.MountainWeight
                + biome.AlpineWeight
                + biome.BadlandsWeight * 0.35f,
                0f,
                1f);
            float ceiling = VoxelConstants.WorldHeightVoxels - 20f;
            float headroom = MathF.Max(0f, ceiling - baseHeightVoxels);
            float lift = MathF.Min(sample.AmplitudeVoxels * affinity, headroom * 0.86f);
            return baseHeightVoxels + lift * sample.Shape;
        }

        if (sample.Kind == MacroLandformKind.GrandCanyon)
        {
            float arid = biome.DesertWeight + biome.BadlandsWeight
                       + biome.SteppeWeight * 0.55f + biome.SavannaWeight * 0.35f;
            float affinity = 0.68f + 0.34f * Math.Clamp(arid, 0f, 1f);
            float ceiling = VoxelConstants.WorldHeightVoxels - 24f;
            float headroom = MathF.Max(0f, ceiling - baseHeightVoxels);
            float uplift = MathF.Min(
                sample.AmplitudeVoxels * affinity * 0.48f,
                headroom * 0.75f);
            float plateau = baseHeightVoxels + uplift * sample.Envelope;
            float dryFloor = VoxelConstants.SeaLevelVoxels + 8f;
            float available = MathF.Max(0f, plateau - dryFloor);
            float depth = MathF.Min(sample.AmplitudeVoxels * affinity, available);
            float carved = plateau - depth * sample.Shape;

            // Only the narrow winding center reaches below sea level. Water then
            // uses the ordinary voxel-water rule and becomes a river naturally.
            float riverBed = VoxelConstants.SeaLevelVoxels - 3f;
            return Lerp(carved, MathF.Min(carved, riverBed), sample.Channel);
        }

        return baseHeightVoxels;
    }

    private static bool TryProfile(
        MacroLandform feature,
        float mx,
        float mz,
        out MacroLandformSample sample)
    {
        float dx = mx - feature.CenterX;
        float dz = mz - feature.CenterZ;
        float cos = MathF.Cos(feature.Angle);
        float sin = MathF.Sin(feature.Angle);
        float alongMeters = dx * cos + dz * sin;
        float acrossMeters = -dx * sin + dz * cos;
        float u = alongMeters / feature.LongRadius;
        if (MathF.Abs(u) >= 1f)
        {
            sample = default;
            return false;
        }

        float endFade = 1f - SmoothStep(0.72f, 1f, MathF.Abs(u));
        float bend = MathF.Sin(u * MathF.PI * 1.65f + feature.BendPhase)
                   * feature.ShortRadius * 0.28f * (1f - u * u);
        float v = (acrossMeters - bend) / feature.ShortRadius;
        float q = MathF.Abs(v);
        if (q >= 1f)
        {
            sample = default;
            return false;
        }

        if (feature.Kind == MacroLandformKind.MountainRange)
        {
            float cross = MathF.Pow(1f - SmoothStep(0.02f, 1f, q), 1.35f);
            float peakWave = 0.5f + 0.5f
                * MathF.Sin(u * MathF.Tau * 2.5f + feature.BendPhase);
            float crest = 0.72f + 0.28f * Square(peakWave);
            sample = new MacroLandformSample(
                feature.Kind,
                cross * endFade * crest,
                0f,
                0f,
                feature.AmplitudeVoxels);
            return true;
        }

        // A raised plateau gives the cut real vertical room in an average-height
        // world. Four short smooth transitions then make distinct canyon walls
        // and broad benches instead of one shallow bowl.
        float envelope = (1f - SmoothStep(0.94f, 1.00f, q)) * endFade;
        float terraces = 0.22f * (1f - SmoothStep(0.76f, 0.82f, q))
                       + 0.24f * (1f - SmoothStep(0.54f, 0.60f, q))
                       + 0.26f * (1f - SmoothStep(0.32f, 0.38f, q))
                       + 0.28f * (1f - SmoothStep(0.10f, 0.16f, q));
        float channel = (1f - SmoothStep(0.025f, 0.075f, q)) * endFade;
        sample = new MacroLandformSample(
            feature.Kind,
            terraces * endFade,
            envelope,
            channel,
            feature.AmplitudeVoxels);
        return true;
    }

    private static float SmoothStep(float edge0, float edge1, float value)
    {
        float t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Square(float value) => value * value;
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static float Unit(uint value) => (value >> 8) * (1f / 16_777_216f);
    private static float Signed(uint value) => Unit(value) * 2f - 1f;

    private static uint Hash(int seed, int x, int z, uint salt)
    {
        unchecked
        {
            uint h = (uint)seed ^ salt;
            h ^= (uint)x * 0x9E3779B9u;
            h = (h << 17) | (h >> 15);
            h ^= (uint)z * 0x85EBCA6Bu;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            return h ^ (h >> 16);
        }
    }
}
