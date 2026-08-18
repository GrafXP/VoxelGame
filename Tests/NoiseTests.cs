using System;
using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// The noise is the bottom of the generation stack, so its guarantees are what
/// everything above it is allowed to assume: bounded output, determinism, no
/// mirroring across the origin, and an octave count that respects Nyquist.
/// </summary>
public class NoiseTests
{
    private static readonly Noise Field = new(12345);

    [Fact]
    public void SamplingIsDeterministicForAGivenSeed()
    {
        var a = new Noise(7);
        var b = new Noise(7);

        for (int i = 0; i < 32; i++)
        {
            float x = i * 1.37f - 20f;
            float y = i * -0.61f + 5f;
            Assert.Equal(a.Gradient2D(x, y), b.Gradient2D(x, y));
        }
    }

    [Fact]
    public void DifferentSeedsProduceDifferentFields()
    {
        var a = new Noise(1);
        var b = new Noise(2);

        int differences = 0;
        for (int i = 0; i < 64; i++)
        {
            if (a.Gradient2D(i * 0.53f, i * 0.31f) != b.Gradient2D(i * 0.53f, i * 0.31f))
            {
                differences++;
            }
        }

        Assert.True(differences > 60, $"only {differences}/64 samples differed between seeds");
    }

    [Fact]
    public void GradientNoiseStaysWithinPlusMinusOne()
    {
        // The unit-length gradient table is what makes this exact rather than
        // approximate, and the terrain amplitude is scaled assuming it holds.
        for (int i = 0; i < 4000; i++)
        {
            float v = Field.Gradient2D(i * 0.137f, i * -0.291f);
            Assert.InRange(v, -1f, 1f);
        }
    }

    [Fact]
    public void GradientNoiseIsZeroAtLatticePoints()
    {
        for (int y = -4; y <= 4; y++)
        for (int x = -4; x <= 4; x++)
        {
            Assert.Equal(0f, Field.Gradient2D(x, y), 5);
        }
    }

    [Fact]
    public void Gradient3DIsDeterministicBoundedAndZeroAtLatticePoints()
    {
        var same = new Noise(12345);

        for (int i = 0; i < 4000; i++)
        {
            float x = i * 0.137f - 270f;
            float y = i * -0.291f + 90f;
            float z = i * 0.073f - 30f;
            float value = Field.Gradient3D(x, y, z);

            Assert.Equal(value, same.Gradient3D(x, y, z));
            Assert.InRange(value, -1f, 1f);
        }

        for (int z = -2; z <= 2; z++)
        for (int y = -2; y <= 2; y++)
        for (int x = -2; x <= 2; x++)
        {
            Assert.Equal(0f, Field.Gradient3D(x, y, z), 5);
        }
    }

    [Fact]
    public void Gradient3DIsContinuousAndNotMirrored()
    {
        const float epsilon = 1e-3f;
        for (int cell = -3; cell <= 3; cell++)
        {
            float before = Field.Gradient3D(0.37f, cell - epsilon, -0.21f);
            float after = Field.Gradient3D(0.37f, cell + epsilon, -0.21f);
            Assert.True(MathF.Abs(after - before) < 0.01f,
                $"jump of {after - before} across the 3D lattice plane at y={cell}");
        }

        Assert.NotEqual(Field.Gradient3D(-0.5f, 0.25f, 0.4f), Field.Gradient3D(0.5f, 0.25f, 0.4f));
        Assert.NotEqual(Field.Gradient3D(0.4f, -0.5f, 0.25f), Field.Gradient3D(0.4f, 0.5f, 0.25f));
        Assert.NotEqual(Field.Gradient3D(0.25f, 0.4f, -0.5f), Field.Gradient3D(0.25f, 0.4f, 0.5f));
    }

    [Fact]
    public void GradientNoiseIsContinuousAcrossCellBoundaries()
    {
        // A crease here would show up as a straight ridge every 192 m of terrain.
        const float epsilon = 1e-3f;

        for (int cell = -3; cell <= 3; cell++)
        {
            float before = Field.Gradient2D(cell - epsilon, 0.37f);
            float after = Field.Gradient2D(cell + epsilon, 0.37f);
            Assert.True(MathF.Abs(after - before) < 0.01f,
                $"jump of {after - before} across the lattice line at x={cell}");
        }
    }

    [Fact]
    public void TheFieldIsNotMirroredAcrossTheOrigin()
    {
        // Truncating instead of flooring the cell index folds -0.5 onto +0.5 and
        // produces a world with a mirror plane through x=0 and z=0.
        Assert.NotEqual(Field.Gradient2D(-0.5f, 0.25f), Field.Gradient2D(0.5f, 0.25f));
        Assert.NotEqual(Field.Gradient2D(0.25f, -0.5f), Field.Gradient2D(0.25f, 0.5f));
    }

    [Fact]
    public void FbmStaysWithinPlusMinusOneAtEveryOctaveCount()
    {
        // Normalizing by the total amplitude is what lets the octave count drop
        // with LOD without the terrain changing height. If this range depended on
        // the octave count, coarse chunks would sit at a different altitude than
        // the fine ones they border.
        for (int octaves = 1; octaves <= 8; octaves++)
        {
            for (int i = 0; i < 500; i++)
            {
                float v = Field.Fbm2D(i * 0.093f, i * -0.171f, octaves, 2f, 0.5f);
                Assert.InRange(v, -1f, 1f);
            }
        }
    }

    [Fact]
    public void Fbm3DStaysWithinPlusMinusOneAtEveryOctaveCount()
    {
        for (int octaves = 1; octaves <= 8; octaves++)
        {
            for (int i = 0; i < 500; i++)
            {
                float value = Field.Fbm3D(
                    i * 0.093f,
                    i * -0.171f,
                    i * 0.047f,
                    octaves,
                    2f,
                    0.5f);
                Assert.InRange(value, -1f, 1f);
            }
        }
    }

    [Fact]
    public void FbmWithMoreOctavesStaysCloseToFewerOctaves()
    {
        // Added octaves refine, they do not relocate — this is what makes the
        // LOD octave clamp a detail change rather than a different landscape.
        for (int i = 0; i < 200; i++)
        {
            float x = i * 0.077f;
            float y = i * 0.041f;
            float coarse = Field.Fbm2D(x, y, 4, 2f, 0.5f);
            float fine = Field.Fbm2D(x, y, 8, 2f, 0.5f);

            // Octaves 5..8 carry 0.5^4 + ... + 0.5^7 of the total amplitude.
            Assert.True(MathF.Abs(fine - coarse) < 0.07f,
                $"coarse {coarse} vs fine {fine} at ({x}, {y})");
        }
    }

    [Fact]
    public void OctaveCountFollowsTheNyquistLimitOfTheCellSize()
    {
        // Octave i has wavelength 192 / 2^i m: 192, 96, 48, 24, 12, 6, 3, 1.5.
        // A cell of size c can carry octaves down to a wavelength of 2c.
        Assert.Equal(8, Noise.OctavesForCell(8, 192f, 2f, 0.25f));  // limit 0.5 m — all of them
        Assert.Equal(8, Noise.OctavesForCell(8, 192f, 2f, 0.5f));   // limit 1.0 m — 1.5 still fits
        Assert.Equal(7, Noise.OctavesForCell(8, 192f, 2f, 1.0f));   // limit 2.0 m — 1.5 dropped
        Assert.Equal(6, Noise.OctavesForCell(8, 192f, 2f, 2.0f));   // limit 4.0 m — 3 dropped too
        Assert.Equal(5, Noise.OctavesForCell(8, 192f, 2f, 4.0f));   // limit 8.0 m — 6 dropped too
    }

    [Fact]
    public void OctaveCountNeverFallsBelowOneOrRisesAboveTheCap()
    {
        // A grid coarser than the base wavelength must still get a shape, and a
        // very fine grid must not invent octaves that were never configured.
        Assert.Equal(1, Noise.OctavesForCell(8, 192f, 2f, 4096f));
        Assert.Equal(8, Noise.OctavesForCell(8, 192f, 2f, 0.001f));
    }

    [Fact]
    public void OctaveCountIsMonotonicInCellSize()
    {
        int previous = int.MaxValue;
        for (int lod = 0; lod < 8; lod++)
        {
            int octaves = Noise.OctavesForCell(8, 192f, 2f, 0.25f * (1 << lod));
            Assert.True(octaves <= previous, $"lod {lod} gained octaves over the level below it");
            previous = octaves;
        }
    }
}
