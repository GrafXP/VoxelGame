using System;

namespace VoxelGame;

/// <summary>The compact landform selected for one placement cell.</summary>
public enum TerrainFeatureKind : byte
{
    None,
    Plateau,
    Basin,
    Ridge,
    Terraces,
}

/// <summary>
/// Deterministic localized landforms layered over the broad terrain field.
///
/// One hash-jittered candidate lives in each 96 m placement cell. Its support is
/// an oriented ellipse no larger than 32 m, leaving a gap before the next cell's
/// feature can begin. That makes the sum bounded without normalizing it, avoids a
/// visible grid, and means a sample evaluates only its own and eight neighboring
/// cells. Cubic step bands produce broad flat shoulders and steep localized faces
/// rather than adding high-frequency noise everywhere.
/// </summary>
public sealed class TerrainFeatures
{
    private readonly int _seed;

    public TerrainFeatures(int seed) => _seed = seed;

    /// <summary>Height contribution in LOD0 voxels at a world-space meter position.</summary>
    public float SampleHeightDelta(float mx, float mz)
    {
        return TrySample(mx, mz, out TerrainFeature feature, out float shape, out float support)
            ? ApplyHeight(feature, shape, support, 0f, 0f)
            : 0f;
    }

    /// <summary>
    /// Finds the compact feature covering a position and returns its vertical shape
    /// and outer blend separately. Placement guarantees supports do not overlap;
    /// keeping the scan defensive makes future radius tuning safe.
    /// </summary>
    public bool TrySample(
        float mx,
        float mz,
        out TerrainFeature selected,
        out float selectedShape,
        out float selectedSupport)
    {
        float spacing = VoxelConstants.TerrainFeatureCellMeters;
        int cellX = (int)MathF.Floor(mx / spacing);
        int cellZ = (int)MathF.Floor(mz / spacing);
        selected = TerrainFeature.None;
        selectedShape = 0f;
        selectedSupport = 0f;
        float strongest = 0f;

        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            TerrainFeature feature = FeatureAt(cellX + dx, cellZ + dz);
            if (feature.Kind == TerrainFeatureKind.None) continue;

            Profiles(feature, mx, mz, out float shape, out float support);
            float strength = MathF.Abs(feature.AmplitudeVoxels) * support;
            if (strength <= strongest) continue;
            strongest = strength;
            selected = feature;
            selectedShape = shape;
            selectedSupport = support;
        }

        return selected.Kind != TerrainFeatureKind.None;
    }

    /// <summary>
    /// Applies one sampled feature. Shelf-forming kinds blend toward a fixed center
    /// anchor; ridges add to the local base so their long crest follows the range.
    /// </summary>
    public static float ApplyHeight(
        TerrainFeature feature,
        float shape,
        float support,
        float baseHeightVoxels,
        float anchorHeightVoxels)
    {
        if (feature.Kind == TerrainFeatureKind.Ridge)
        {
            return baseHeightVoxels + feature.AmplitudeVoxels * shape;
        }

        float target = anchorHeightVoxels + feature.AmplitudeVoxels * shape;
        return Lerp(baseHeightVoxels, target, support);
    }

    /// <summary>Descriptor exposed for structural tests and debug tooling.</summary>
    public TerrainFeature FeatureAt(int cellX, int cellZ)
    {
        uint root = Hash(_seed, cellX, cellZ, 0xA511E9B3u);
        float selector = Unit(root);
        if (selector < 0.18f) return TerrainFeature.None;

        TerrainFeatureKind kind = selector switch
        {
            < 0.40f => TerrainFeatureKind.Plateau,
            < 0.58f => TerrainFeatureKind.Basin,
            < 0.78f => TerrainFeatureKind.Ridge,
            _ => TerrainFeatureKind.Terraces,
        };

        float spacing = VoxelConstants.TerrainFeatureCellMeters;
        float jitter = VoxelConstants.TerrainFeatureJitterMeters;
        float cx = (cellX + 0.5f) * spacing
            + Signed(Hash(_seed, cellX, cellZ, 0x63D83595u)) * jitter;
        float cz = (cellZ + 0.5f) * spacing
            + Signed(Hash(_seed, cellX, cellZ, 0xC2B2AE35u)) * jitter;
        float longRadius = Lerp(
            VoxelConstants.TerrainFeatureRadiusMinMeters,
            VoxelConstants.TerrainFeatureRadiusMaxMeters,
            Unit(Hash(_seed, cellX, cellZ, 0x27D4EB2Fu)));
        float aspect = kind == TerrainFeatureKind.Ridge
            ? Lerp(0.42f, 0.62f, Unit(Hash(_seed, cellX, cellZ, 0x165667B1u)))
            : Lerp(0.70f, 0.95f, Unit(Hash(_seed, cellX, cellZ, 0xD3A2646Cu)));
        float amplitude = Lerp(
            VoxelConstants.TerrainFeatureAmplitudeMinVoxels,
            VoxelConstants.TerrainFeatureAmplitudeMaxVoxels,
            Unit(Hash(_seed, cellX, cellZ, 0xFD7046C5u)));
        if (kind == TerrainFeatureKind.Basin) amplitude = -amplitude * 0.85f;

        return new TerrainFeature(
            kind,
            cx,
            cz,
            longRadius,
            longRadius * aspect,
            Unit(Hash(_seed, cellX, cellZ, 0xB55A4F09u)) * MathF.Tau,
            amplitude);
    }

    private static void Profiles(
        TerrainFeature feature,
        float mx,
        float mz,
        out float shape,
        out float support)
    {
        float dx = mx - feature.CenterX;
        float dz = mz - feature.CenterZ;
        float cos = MathF.Cos(feature.Angle);
        float sin = MathF.Sin(feature.Angle);
        float u = (dx * cos + dz * sin) / feature.RadiusX;
        float v = (-dx * sin + dz * cos) / feature.RadiusZ;
        float distance = MathF.Sqrt(u * u + v * v);
        if (distance >= 1f)
        {
            shape = 0f;
            support = 0f;
            return;
        }

        support = 1f - SmoothStep(0.18f, 1f, distance);
        shape = feature.Kind switch
        {
            // The anchor supplies the flat core; support supplies the escarpment.
            TerrainFeatureKind.Plateau or TerrainFeatureKind.Basin =>
                1f,

            // A narrower crest with long, steep flanks.
            TerrainFeatureKind.Ridge =>
                Square(1f - SmoothStep(0f, 1f, distance)),

            // Two localized shelves: full-height core, half-height bench, ground.
            TerrainFeatureKind.Terraces =>
                0.55f * (1f - SmoothStep(0.18f, 0.52f, distance))
                + 0.45f * (1f - SmoothStep(0.52f, 1f, distance)),

            _ => 0f,
        };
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

/// <summary>One immutable localized landform descriptor.</summary>
public readonly record struct TerrainFeature(
    TerrainFeatureKind Kind,
    float CenterX,
    float CenterZ,
    float RadiusX,
    float RadiusZ,
    float Angle,
    float AmplitudeVoxels)
{
    public static TerrainFeature None => new(TerrainFeatureKind.None, 0f, 0f, 0f, 0f, 0f, 0f);
}
