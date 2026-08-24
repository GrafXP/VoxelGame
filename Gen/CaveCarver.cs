using System;

namespace VoxelGame;

/// <summary>
/// One scalar field sampled on the 4-voxel control lattice of a chunk and
/// reconstructed trilinearly. Trilinear interpolation is a correctness property:
/// it never leaves the control points' min/max range, so the interval tests in
/// <see cref="CaveField"/> can safely classify a chunk as having no tunnel.
/// </summary>
public sealed class TrilinearField
{
    private static readonly int Spacing = VoxelConstants.CaveLatticeVoxels;
    private static readonly int Cells = VoxelConstants.ChunkSize / Spacing;
    private static readonly int Points = Cells + 1;

    private readonly float[] _values;

    public TrilinearField(float[] values)
    {
        int expected = Points * Points * Points;
        if (values.Length != expected)
        {
            throw new ArgumentException($"Expected {expected} lattice values, got {values.Length}.", nameof(values));
        }

        _values = values;

        float min = float.PositiveInfinity;
        float max = float.NegativeInfinity;
        foreach (float value in values)
        {
            if (value < min) min = value;
            if (value > max) max = value;
        }

        Min = min;
        Max = max;
    }

    public float Min { get; }

    public float Max { get; }

    public static int PointCount => Points;

    public static int CellCount => Cells;

    /// <summary>Reads a control point, including the positive chunk boundary.</summary>
    public float ControlPoint(int px, int py, int pz)
    {
        if ((uint)px >= Points || (uint)py >= Points || (uint)pz >= Points)
        {
            throw new ArgumentOutOfRangeException(nameof(px));
        }
        return At(px, py, pz);
    }

    /// <summary>Min/max of the eight controls that reconstruct one lattice cell.</summary>
    public void CellRange(int cx, int cy, int cz, out float min, out float max)
    {
        if ((uint)cx >= Cells || (uint)cy >= Cells || (uint)cz >= Cells)
        {
            throw new ArgumentOutOfRangeException(nameof(cx));
        }

        min = float.PositiveInfinity;
        max = float.NegativeInfinity;
        for (int dy = 0; dy <= 1; dy++)
        for (int dz = 0; dz <= 1; dz++)
        for (int dx = 0; dx <= 1; dx++)
        {
            float value = At(cx + dx, cy + dy, cz + dz);
            if (value < min) min = value;
            if (value > max) max = value;
        }
    }

    /// <summary>Samples a voxel coordinate local to the chunk, in <c>[0, 31]</c>.</summary>
    public float Sample(int lx, int ly, int lz)
    {
        if (!Coords.InChunk(lx, ly, lz))
        {
            throw new ArgumentOutOfRangeException(nameof(lx), $"({lx}, {ly}, {lz}) is outside a chunk.");
        }

        int x0 = lx / Spacing;
        int y0 = ly / Spacing;
        int z0 = lz / Spacing;
        float tx = (lx - x0 * Spacing) / (float)Spacing;
        float ty = (ly - y0 * Spacing) / (float)Spacing;
        float tz = (lz - z0 * Spacing) / (float)Spacing;

        float n000 = At(x0, y0, z0);
        float n100 = At(x0 + 1, y0, z0);
        float n010 = At(x0, y0 + 1, z0);
        float n110 = At(x0 + 1, y0 + 1, z0);
        float n001 = At(x0, y0, z0 + 1);
        float n101 = At(x0 + 1, y0, z0 + 1);
        float n011 = At(x0, y0 + 1, z0 + 1);
        float n111 = At(x0 + 1, y0 + 1, z0 + 1);

        float z0Blend = Lerp(Lerp(n000, n100, tx), Lerp(n010, n110, tx), ty);
        float z1Blend = Lerp(Lerp(n001, n101, tx), Lerp(n011, n111, tx), ty);
        return Lerp(z0Blend, z1Blend, tz);
    }

    private float At(int x, int y, int z) => _values[(y * Points + z) * Points + x];

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

/// <summary>
/// Two decorrelated scalar fields. Their near-zero surfaces intersect in curves,
/// producing tunnels instead of the disconnected blobs made by one thresholded
/// field.
/// </summary>
public sealed class CaveField
{
    public CaveField(TrilinearField first, TrilinearField second)
    {
        First = first;
        Second = second;
        MayContainTunnel = MayContain(VoxelConstants.CaveThreshold);
    }

    public TrilinearField First { get; }

    public TrilinearField Second { get; }

    /// <summary>
    /// Sound interval lower bound. When false, no trilinearly reconstructed point
    /// in the chunk can enter the circular carve threshold.
    /// </summary>
    public bool MayContainTunnel { get; }

    public bool IsTunnel(int lx, int ly, int lz) =>
        IsTunnel(lx, ly, lz, VoxelConstants.CaveThreshold);

    /// <summary>
    /// Tests the same two-field tunnel at a caller-selected radius. Surface mouths
    /// use a wider radius than the deep network to provide usable clearance.
    /// </summary>
    public bool IsTunnel(int lx, int ly, int lz, float radius)
    {
        float a = First.Sample(lx, ly, lz);
        float b = Second.Sample(lx, ly, lz);
        return a * a + b * b < radius * radius;
    }

    /// <summary>
    /// Sound interval lower bound for an arbitrary tunnel radius. This keeps the
    /// uniform-chunk skip valid when the surface uses its wider mouth radius.
    /// </summary>
    public bool MayContain(float radius)
    {
        // Reducing the whole 9³ lattice to one interval is sound but extremely
        // loose: field A can approach zero in one corner and field B in another.
        // Test corresponding 4³-voxel cells instead. Trilinear reconstruction
        // stays inside each cell's eight controls, so rejecting every cell still
        // proves that the entire chunk contains no tunnel.
        int cells = TrilinearField.CellCount;
        for (int cy = 0; cy < cells; cy++)
        for (int cz = 0; cz < cells; cz++)
        for (int cx = 0; cx < cells; cx++)
        {
            First.CellRange(cx, cy, cz, out float minA, out float maxA);
            Second.CellRange(cx, cy, cz, out float minB, out float maxB);
            float lower = DistanceToZeroSquared(minA, maxA) + DistanceToZeroSquared(minB, maxB);
            if (lower < radius * radius) return true;
        }

        return false;
    }

    private static float DistanceToZeroSquared(float min, float max)
    {
        if (min <= 0f && max >= 0f) return 0f;
        float nearest = MathF.Min(MathF.Abs(min), MathF.Abs(max));
        return nearest * nearest;
    }
}

/// <summary>
/// Samples the cave and overhang fields on a coarse lattice. Immutable and free
/// of engine types, so one instance is shared by all chunk workers.
/// </summary>
public sealed class CaveCarver
{
    private readonly Noise _first;
    private readonly Noise _second;
    private readonly Noise _overhang;
    private readonly Noise _mountainOverhang;
    private readonly int _caveOctaves;
    private readonly int _overhangOctaves;
    private readonly int _mountainOverhangOctaves;

    public CaveCarver(int seed = VoxelConstants.WorldSeed)
    {
        _first = new Noise(seed ^ unchecked((int)0xA511E9B3u));
        _second = new Noise(seed ^ unchecked((int)0x63D83595u));
        _overhang = new Noise(seed ^ unchecked((int)0xC2B2AE35u));
        _mountainOverhang = new Noise(seed ^ unchecked((int)0x27D4EB2Fu));

        _caveOctaves = Noise.OctavesForCell(
            VoxelConstants.CaveOctaves,
            VoxelConstants.CaveWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            VoxelConstants.CaveLatticeVoxels * VoxelConstants.VoxelSize);
        _overhangOctaves = Noise.OctavesForCell(
            VoxelConstants.OverhangOctaves,
            VoxelConstants.OverhangVerticalWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            VoxelConstants.CaveLatticeVoxels * VoxelConstants.VoxelSize);
        _mountainOverhangOctaves = Noise.OctavesForCell(
            VoxelConstants.MountainOverhangOctaves,
            VoxelConstants.MountainOverhangVerticalWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            VoxelConstants.CaveLatticeVoxels * VoxelConstants.VoxelSize);
    }

    public CaveField SampleCaves(ChunkKey key)
    {
        RequireLod0(key);
        return new CaveField(
            Sample(
                _first,
                key,
                _caveOctaves,
                VoxelConstants.CaveWavelengthMeters,
                VoxelConstants.CaveWavelengthMeters),
            Sample(
                _second,
                key,
                _caveOctaves,
                VoxelConstants.CaveWavelengthMeters,
                VoxelConstants.CaveWavelengthMeters));
    }

    public TrilinearField SampleOverhangs(ChunkKey key)
    {
        RequireLod0(key);
        return Sample(
            _overhang,
            key,
            _overhangOctaves,
            VoxelConstants.OverhangWavelengthMeters,
            VoxelConstants.OverhangVerticalWavelengthMeters);
    }

    /// <summary>
    /// Broad density folds used only inside macro mountain envelopes. Keeping a
    /// separate field lets ordinary terrain retain its small, inexpensive
    /// undercuts while mountain faces form shelves tens of metres across.
    /// </summary>
    public TrilinearField SampleMountainOverhangs(ChunkKey key)
    {
        RequireLod0(key);
        return Sample(
            _mountainOverhang,
            key,
            _mountainOverhangOctaves,
            VoxelConstants.MountainOverhangWavelengthMeters,
            VoxelConstants.MountainOverhangVerticalWavelengthMeters);
    }

    /// <summary>
    /// Samples the same globally aligned lattice as <see cref="SampleOverhangs"/>
    /// without allocating an entire chunk field. Plant placement needs only a
    /// few accepted X/Z candidates, so eight control points are cheaper there.
    /// </summary>
    public float SampleOverhangAt(int wx, int wy, int wz) => SampleGlobal(
        _overhang,
        wx,
        wy,
        wz,
        _overhangOctaves,
        VoxelConstants.OverhangWavelengthMeters,
        VoxelConstants.OverhangVerticalWavelengthMeters);

    /// <summary>Allocation-free global sample of the broad mountain fold field.</summary>
    public float SampleMountainOverhangAt(int wx, int wy, int wz) => SampleGlobal(
        _mountainOverhang,
        wx,
        wy,
        wz,
        _mountainOverhangOctaves,
        VoxelConstants.MountainOverhangWavelengthMeters,
        VoxelConstants.MountainOverhangVerticalWavelengthMeters);

    /// <summary>Tests the ordinary cave pair at one global voxel.</summary>
    public bool IsTunnelAt(int wx, int wy, int wz, float radius)
    {
        float first = SampleGlobal(
            _first, wx, wy, wz, _caveOctaves,
            VoxelConstants.CaveWavelengthMeters,
            VoxelConstants.CaveWavelengthMeters);
        float second = SampleGlobal(
            _second, wx, wy, wz, _caveOctaves,
            VoxelConstants.CaveWavelengthMeters,
            VoxelConstants.CaveWavelengthMeters);
        return first * first + second * second < radius * radius;
    }

    private TrilinearField Sample(
        Noise noise,
        ChunkKey key,
        int octaves,
        float horizontalWavelength,
        float verticalWavelength)
    {
        int points = TrilinearField.PointCount;
        float[] values = new float[points * points * points];
        int originX = Coords.ChunkToWorldAxis(key.X);
        int originY = Coords.ChunkToWorldAxis(key.Y);
        int originZ = Coords.ChunkToWorldAxis(key.Z);
        int spacing = VoxelConstants.CaveLatticeVoxels;
        float meters = VoxelConstants.VoxelSize;

        for (int py = 0; py < points; py++)
        for (int pz = 0; pz < points; pz++)
        for (int px = 0; px < points; px++)
        {
            float x = (originX + px * spacing) * meters / horizontalWavelength;
            float y = (originY + py * spacing) * meters / verticalWavelength;
            float z = (originZ + pz * spacing) * meters / horizontalWavelength;
            values[(py * points + pz) * points + px] = noise.Fbm3D(
                x, y, z, octaves, VoxelConstants.TerrainLacunarity, VoxelConstants.TerrainGain);
        }

        return new TrilinearField(values);
    }

    private static float SampleGlobal(
        Noise noise,
        int wx,
        int wy,
        int wz,
        int octaves,
        float horizontalWavelength,
        float verticalWavelength)
    {
        int spacing = VoxelConstants.CaveLatticeVoxels;
        int x0 = Coords.FloorDiv(wx, spacing) * spacing;
        int y0 = Coords.FloorDiv(wy, spacing) * spacing;
        int z0 = Coords.FloorDiv(wz, spacing) * spacing;
        float tx = (wx - x0) / (float)spacing;
        float ty = (wy - y0) / (float)spacing;
        float tz = (wz - z0) / (float)spacing;
        float metres = VoxelConstants.VoxelSize;

        float At(int dx, int dy, int dz) => noise.Fbm3D(
            (x0 + dx * spacing) * metres / horizontalWavelength,
            (y0 + dy * spacing) * metres / verticalWavelength,
            (z0 + dz * spacing) * metres / horizontalWavelength,
            octaves,
            VoxelConstants.TerrainLacunarity,
            VoxelConstants.TerrainGain);

        float n000 = At(0, 0, 0);
        float n100 = At(1, 0, 0);
        float n010 = At(0, 1, 0);
        float n110 = At(1, 1, 0);
        float n001 = At(0, 0, 1);
        float n101 = At(1, 0, 1);
        float n011 = At(0, 1, 1);
        float n111 = At(1, 1, 1);
        float z0Blend = Lerp(Lerp(n000, n100, tx), Lerp(n010, n110, tx), ty);
        float z1Blend = Lerp(Lerp(n001, n101, tx), Lerp(n011, n111, tx), ty);
        return Lerp(z0Blend, z1Blend, tz);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static void RequireLod0(ChunkKey key)
    {
        if (key.Lod != 0)
        {
            throw new ArgumentException("Caves and overhangs generate at LOD0 only.", nameof(key));
        }
    }
}
