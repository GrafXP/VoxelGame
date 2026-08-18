using System;

namespace VoxelGame;

/// <summary>
/// Pure C# gradient (Perlin) noise and fBm on top of it. No Godot types anywhere
/// — PLAN.md section 2 wants terrain sampling deterministic from
/// <c>(seed, worldPos)</c>, free of per-voxel marshalling, threadable, and
/// unit-testable without an engine.
///
/// An instance is immutable after construction and allocates nothing while
/// sampling, so one <see cref="Noise"/> can be shared across every worker thread
/// in phase 4.
/// </summary>
public sealed class Noise
{
    private const int GradientCount = 256;
    private const int GradientMask = GradientCount - 1;

    /// <summary>
    /// Unit gradient vectors spread evenly round the circle, picked per lattice
    /// point by hashing its integer coordinates. Unit length matters: it is what
    /// bounds the raw noise at <c>sqrt(2)/2</c> and lets <see cref="Normalize"/>
    /// be an exact constant rather than a fudge factor.
    /// </summary>
    private static readonly float[] GradientX = new float[GradientCount];
    private static readonly float[] GradientY = new float[GradientCount];
    private static readonly float[] Gradient3X = new float[GradientCount];
    private static readonly float[] Gradient3Y = new float[GradientCount];
    private static readonly float[] Gradient3Z = new float[GradientCount];

    /// <summary>Rescales the <c>±sqrt(2)/2</c> raw range onto <c>±1</c>.</summary>
    private const float Normalize = 1.41421356f;

    /// <summary>Rescales the <c>±sqrt(3)/2</c> 3D raw range onto <c>±1</c>.</summary>
    private const float Normalize3D = 1.15470054f;

    /// <summary>
    /// Gradient noise is exactly zero at every integer lattice point, and with a
    /// lacunarity of 2 all octaves share the integer lattice — so without an
    /// offset every octave zeroes at the same places and the sum shows a visible
    /// grid. An irrational-ish stride per octave decorrelates them.
    /// </summary>
    private const float OctaveOffset = 0.7139f;

    private readonly int _seed;

    static Noise()
    {
        for (int i = 0; i < GradientCount; i++)
        {
            float angle = i * (MathF.Tau / GradientCount);
            GradientX[i] = MathF.Cos(angle);
            GradientY[i] = MathF.Sin(angle);

            // Fibonacci sphere: deterministic, nearly even coverage without a
            // pole or axis bias. Every vector is unit length, which keeps the
            // 3D range bound as exact as the circular table's 2D bound.
            float up = 1f - 2f * ((i + 0.5f) / GradientCount);
            float radius = MathF.Sqrt(1f - up * up);
            float azimuth = i * 2.39996323f;
            Gradient3X[i] = MathF.Cos(azimuth) * radius;
            Gradient3Y[i] = up;
            Gradient3Z[i] = MathF.Sin(azimuth) * radius;
        }
    }

    public Noise(int seed) => _seed = seed;

    /// <summary>
    /// 2D gradient noise in <c>[-1, 1]</c>, continuous everywhere and exactly
    /// zero at integer lattice points. Coordinates are in lattice units — divide
    /// world meters by the wavelength you want before calling.
    /// </summary>
    public float Gradient2D(float x, float y)
    {
        // MathF.Floor, not a cast: casting truncates toward zero and would fold
        // the cells either side of the origin into one, mirroring the terrain
        // across x = 0 and z = 0.
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        float fx = x - x0;
        float fy = y - y0;

        float n00 = Dot(x0, y0, fx, fy);
        float n10 = Dot(x0 + 1, y0, fx - 1f, fy);
        float n01 = Dot(x0, y0 + 1, fx, fy - 1f);
        float n11 = Dot(x0 + 1, y0 + 1, fx - 1f, fy - 1f);

        float u = Fade(fx);
        float v = Fade(fy);

        return Lerp(Lerp(n00, n10, u), Lerp(n01, n11, u), v) * Normalize;
    }

    /// <summary>
    /// Fractional Brownian motion: <paramref name="octaves"/> of
    /// <see cref="Gradient2D"/>, each at <paramref name="lacunarity"/> times the
    /// frequency and <paramref name="gain"/> times the amplitude of the last.
    /// Normalized by the total amplitude, so the result stays in <c>[-1, 1]</c>
    /// no matter how many octaves are used — which is what lets the octave count
    /// vary by LOD without the terrain changing height.
    /// </summary>
    public float Fbm2D(float x, float y, int octaves, float lacunarity, float gain)
    {
        float sum = 0f;
        float total = 0f;
        float amplitude = 1f;
        float frequency = 1f;

        for (int i = 0; i < octaves; i++)
        {
            float offset = i * OctaveOffset;
            sum += amplitude * Gradient2D(x * frequency + offset, y * frequency - offset);
            total += amplitude;

            amplitude *= gain;
            frequency *= lacunarity;
        }

        return total > 0f ? sum / total : 0f;
    }

    /// <summary>
    /// 3D gradient noise in <c>[-1, 1]</c>. Coordinates are lattice units, just
    /// like <see cref="Gradient2D"/>. The eight corner contributions are
    /// reconstructed trilinearly; phase 5.2 relies on that convex interpolation
    /// to make lattice min/max a sound bound for cave classification.
    /// </summary>
    public float Gradient3D(float x, float y, float z)
    {
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        int z0 = (int)MathF.Floor(z);
        float fx = x - x0;
        float fy = y - y0;
        float fz = z - z0;

        float n000 = Dot(x0, y0, z0, fx, fy, fz);
        float n100 = Dot(x0 + 1, y0, z0, fx - 1f, fy, fz);
        float n010 = Dot(x0, y0 + 1, z0, fx, fy - 1f, fz);
        float n110 = Dot(x0 + 1, y0 + 1, z0, fx - 1f, fy - 1f, fz);
        float n001 = Dot(x0, y0, z0 + 1, fx, fy, fz - 1f);
        float n101 = Dot(x0 + 1, y0, z0 + 1, fx - 1f, fy, fz - 1f);
        float n011 = Dot(x0, y0 + 1, z0 + 1, fx, fy - 1f, fz - 1f);
        float n111 = Dot(x0 + 1, y0 + 1, z0 + 1, fx - 1f, fy - 1f, fz - 1f);

        float u = Fade(fx);
        float v = Fade(fy);
        float w = Fade(fz);

        float z0Blend = Lerp(Lerp(n000, n100, u), Lerp(n010, n110, u), v);
        float z1Blend = Lerp(Lerp(n001, n101, u), Lerp(n011, n111, u), v);
        return Lerp(z0Blend, z1Blend, w) * Normalize3D;
    }

    /// <summary>3D fractional Brownian motion; see <see cref="Fbm2D"/>.</summary>
    public float Fbm3D(float x, float y, float z, int octaves, float lacunarity, float gain)
    {
        float sum = 0f;
        float total = 0f;
        float amplitude = 1f;
        float frequency = 1f;

        for (int i = 0; i < octaves; i++)
        {
            float offset = i * OctaveOffset;
            sum += amplitude * Gradient3D(
                x * frequency + offset,
                y * frequency - offset,
                z * frequency + offset * 0.5f);
            total += amplitude;

            amplitude *= gain;
            frequency *= lacunarity;
        }

        return total > 0f ? sum / total : 0f;
    }

    /// <summary>
    /// How many octaves may be sampled on a grid of <paramref name="cellSize"/>
    /// meters without aliasing — the fix PLAN.md 6.6 calls the single
    /// highest-value detail in the LOD section.
    ///
    /// An octave whose wavelength is finer than the Nyquist limit
    /// (<c>2 * cellSize</c>) cannot be represented on that grid; sampling it
    /// anyway folds it down into low-frequency garbage, which is what makes
    /// distant terrain shimmer as the player walks and makes level transitions
    /// pop. Dropping it is both correct and cheaper.
    ///
    /// With a lacunarity of 2 this works out to roughly one octave lost per LOD
    /// level, which is where PLAN.md's <c>octaves = BaseOctaves - lod</c> comes
    /// from — but the Nyquist limit is the real rule, and it is the one that
    /// stays right if the wavelengths or the voxel size ever change.
    /// </summary>
    public static int OctavesForCell(int maxOctaves, float baseWavelength, float lacunarity, float cellSize)
    {
        float limit = 2f * cellSize;
        float wavelength = baseWavelength;
        int octaves = 0;

        while (octaves < maxOctaves && wavelength >= limit)
        {
            octaves++;
            wavelength /= lacunarity;
        }

        // Even a grid coarser than the whole base wavelength gets one octave;
        // returning zero would flatten the world instead of blurring it.
        return Math.Max(1, octaves);
    }

    private float Dot(int cellX, int cellY, float dx, float dy)
    {
        int g = (int)(Hash(cellX, cellY) & GradientMask);
        return GradientX[g] * dx + GradientY[g] * dy;
    }

    private float Dot(int cellX, int cellY, int cellZ, float dx, float dy, float dz)
    {
        int g = (int)(Hash(cellX, cellY, cellZ) & GradientMask);
        return Gradient3X[g] * dx + Gradient3Y[g] * dy + Gradient3Z[g] * dz;
    }

    /// <summary>
    /// Mixes a lattice point and the seed into a well-spread hash. The two
    /// multipliers differ so that <c>(x, y)</c> and <c>(y, x)</c> cannot collide,
    /// and the avalanche afterwards is what keeps neighboring cells from drawing
    /// neighboring gradients (which reads as diagonal banding).
    /// </summary>
    private uint Hash(int x, int y)
    {
        uint h = (uint)(x * 0x27D4EB2D) + (uint)(y * 0x165667B1) + (uint)_seed * 0x9E3779B1u;
        h ^= h >> 15;
        h *= 0x2545F491u;
        h ^= h >> 13;
        h *= 0x9E3779B1u;
        h ^= h >> 16;
        return h;
    }

    private uint Hash(int x, int y, int z)
    {
        uint h = (uint)(x * 0x27D4EB2D) + (uint)(y * 0x165667B1)
               + (uint)(z * 0x1B873593) + (uint)_seed * 0x9E3779B1u;
        h ^= h >> 15;
        h *= 0x2545F491u;
        h ^= h >> 13;
        h *= 0x9E3779B1u;
        h ^= h >> 16;
        return h;
    }

    /// <summary>
    /// Quintic ease, <c>6t^5 - 15t^4 + 10t^3</c>. Its first *and* second
    /// derivatives vanish at 0 and 1, so cell boundaries leave no crease — the
    /// cubic ease Perlin originally used does show them on lit terrain.
    /// </summary>
    private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
