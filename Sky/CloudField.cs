using System;

namespace VoxelGame;

/// <summary>
/// The shape of the cloud deck: a 2D noise field sampled in meters, thresholded
/// into a thickness in cloud voxels (PLAN.md phase 5.1).
///
/// Engine-free, like the terrain generator and for the same reason — the numbers
/// that decide how much sky is covered are worth measuring in a test rather than
/// squinting at from the ground.
///
/// Note what this does <b>not</b> do: it never touches a <see cref="Chunk"/>, a
/// world coordinate, or the streaming system. The deck is a separate grid at its
/// own voxel scale, and that separation is the entire point of the design.
/// </summary>
public sealed class CloudField
{
    private readonly Noise _noise;

    public CloudField(int seed = VoxelConstants.WorldSeed) => _noise = new Noise(seed ^ 0x0C10D5A1);

    /// <summary>
    /// Raw cloud density above a point, in <c>[0, 1]</c> and centered on 0.5.
    /// <paramref name="mx"/> and <paramref name="mz"/> are meters.
    /// </summary>
    public float Density(float mx, float mz)
    {
        float u = mx / VoxelConstants.CloudWavelengthMeters;
        float v = mz / VoxelConstants.CloudWavelengthMeters;

        float raw = _noise.Fbm2D(
            u, v,
            VoxelConstants.CloudOctaves,
            VoxelConstants.TerrainLacunarity,
            VoxelConstants.TerrainGain);

        return raw * 0.5f + 0.5f;
    }

    /// <summary>
    /// Cloud thickness above a point, in cloud voxels — 0 for clear sky.
    ///
    /// Thickness ramps with how far the density clears the threshold, so a deck
    /// is thin at its edges and thick in its middle. That matters more than it
    /// sounds: a slab of constant thickness reads as a ceiling, and the greedy
    /// mesher collapses its top and bottom into two enormous quads that look like
    /// exactly what they are.
    /// </summary>
    public int Thickness(float mx, float mz, float threshold)
    {
        float density = Density(mx, mz);
        if (density <= threshold) return 0;

        // Against CloudDensityFull, not against 1: the field tops out around 0.8,
        // so ramping toward a nominal ceiling of 1 puts the thickest clouds in the
        // world out of reach and the deck comes out one or two voxels thick
        // everywhere. Measured, and asserted by CloudFieldTests.
        float headroom = MathF.Max(1e-4f, VoxelConstants.CloudDensityFull - threshold);
        float t = Math.Clamp((density - threshold) / headroom, 0f, 1f);

        int thickness = 1 + (int)(t * VoxelConstants.CloudThicknessMaxVoxels);
        return Math.Min(thickness, VoxelConstants.CloudThicknessMaxVoxels);
    }

    /// <summary>
    /// Fraction of sky covered at a given threshold, sampled over a square of
    /// <paramref name="spanMeters"/>. Diagnostics and tests only — the constants
    /// are thresholds on a noise field, and this is what turns them back into the
    /// number a person actually cares about.
    /// </summary>
    public float MeasureCoverage(float threshold, float spanMeters = 4096f, int samples = 256)
    {
        int covered = 0;
        float step = spanMeters / samples;

        for (int j = 0; j < samples; j++)
        for (int i = 0; i < samples; i++)
        {
            if (Density(i * step, j * step) > threshold) covered++;
        }

        return covered / (float)(samples * samples);
    }
}
