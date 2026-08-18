using System;
using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

/// <summary>
/// The cloud constants are thresholds on a noise field, not coverage fractions —
/// the field is centered on 0.5 and spends most of its time near it, so a
/// "0.35 coverage" threshold covers nothing like 35% of the sky. This suite turns
/// the thresholds back into the number a person actually cares about, which is
/// how much sky you can see through.
/// </summary>
public class CloudFieldTests(ITestOutputHelper output)
{
    [Fact]
    public void ClearSkyIsMostlyOpen()
    {
        var field = new CloudField();
        float coverage = field.MeasureCoverage(VoxelConstants.CloudThresholdClear);

        output.WriteLine($"clear-weather coverage: {coverage:P1}");
        Assert.InRange(coverage, 0.15f, 0.45f);
    }

    [Fact]
    public void RainIsProperlyOvercast()
    {
        var field = new CloudField();
        float coverage = field.MeasureCoverage(VoxelConstants.CloudThresholdRain);

        output.WriteLine($"rain coverage: {coverage:P1}");
        Assert.InRange(coverage, 0.55f, 0.95f);
    }

    /// <summary>
    /// Where the threshold constants sit in the field's real distribution. Same
    /// trap as the weather field: gradient noise never approaches its nominal
    /// extremes, so a thickness ramp normalized against a ceiling of 1 leaves the
    /// thickest clouds in the world unreachable.
    /// </summary>
    [Fact]
    public void DensityPercentilesBracketTheThresholds()
    {
        var field = new CloudField();
        const int Side = 300;

        float[] density = new float[Side * Side];
        for (int j = 0; j < Side; j++)
        for (int i = 0; i < Side; i++)
        {
            density[j * Side + i] = field.Density(i * 13f, j * 13f);
        }

        System.Array.Sort(density);
        float P(float q) => density[(int)((density.Length - 1) * q)];

        output.WriteLine($"cloud density — min {density[0]:F3}, p50 {P(0.5f):F3}, p90 {P(0.9f):F3}, "
                       + $"p99 {P(0.99f):F3}, max {density[^1]:F3}");

        Assert.True(VoxelConstants.CloudDensityFull <= density[^1],
            $"the field never reaches CloudDensityFull ({VoxelConstants.CloudDensityFull}), "
            + $"so the deck can never reach full thickness; max is {density[^1]:F3}");
    }

    /// <summary>
    /// What fraction of the ground it actually rains on, which is the number the
    /// "rain only under clouds" gate lives or dies by.
    ///
    /// Gating on <i>any</i> cloud is nearly a no-op: by the time the weather is wet
    /// enough to rain, the deck's threshold has already dropped to
    /// <see cref="VoxelConstants.CloudThresholdRain"/> and 81% of the sky is covered,
    /// so "under a cloud" means "almost everywhere". Gating on cloud
    /// <i>thickness</i> is what produces showers with edges you can walk out of.
    /// </summary>
    [Fact]
    public void RainFallsUnderThickCloudOnly()
    {
        var field = new CloudField();
        const int Side = 400;
        const float Step = 12f;

        int any = 0;
        int thick = 0;
        for (int j = 0; j < Side; j++)
        for (int i = 0; i < Side; i++)
        {
            int thickness = field.Thickness(i * Step, j * Step, VoxelConstants.CloudThresholdRain);
            if (thickness > 0) any++;
            if (thickness >= VoxelConstants.RainCloudThicknessVoxels) thick++;
        }

        float anyFraction = any / (float)(Side * Side);
        float thickFraction = thick / (float)(Side * Side);
        output.WriteLine($"during rain: {anyFraction:P1} of ground under any cloud, "
                       + $"{thickFraction:P1} under cloud at least "
                       + $"{VoxelConstants.RainCloudThicknessVoxels} voxels thick");

        Assert.InRange(thickFraction, 0.10f, 0.60f);
        Assert.True(thickFraction < anyFraction * 0.85f,
            "the thickness gate barely narrows anything, so rain still falls everywhere");
    }

    [Fact]
    public void DensityStaysInUnitRange()
    {
        var field = new CloudField();
        for (int j = 0; j < 200; j++)
        for (int i = 0; i < 200; i++)
        {
            Assert.InRange(field.Density(i * 17f, j * 23f), 0f, 1f);
        }
    }

    [Fact]
    public void ThicknessIsZeroBelowTheThresholdAndBoundedAbove()
    {
        var field = new CloudField();
        const float Threshold = VoxelConstants.CloudThresholdClear;

        for (int j = 0; j < 200; j++)
        for (int i = 0; i < 200; i++)
        {
            float mx = i * 13f;
            float mz = j * 19f;
            int thickness = field.Thickness(mx, mz, Threshold);

            Assert.InRange(thickness, 0, VoxelConstants.CloudThicknessMaxVoxels);
            Assert.Equal(field.Density(mx, mz) > Threshold, thickness > 0);
        }
    }

    /// <summary>
    /// A deck of constant thickness greedy-meshes into two enormous quads and
    /// reads as a ceiling rather than as cloud. The thickness ramp is what gives
    /// it edges, so it has to actually produce more than one value.
    /// </summary>
    [Fact]
    public void CloudsAreNotAUniformSlab()
    {
        var field = new CloudField();
        var seen = new System.Collections.Generic.HashSet<int>();

        for (int j = 0; j < 300; j++)
        for (int i = 0; i < 300; i++)
        {
            seen.Add(field.Thickness(i * 11f, j * 11f, VoxelConstants.CloudThresholdClear));
        }

        output.WriteLine($"thicknesses present: {string.Join(", ", System.Linq.Enumerable.Order(seen))}");
        Assert.True(seen.Count >= 3, "the deck has fewer than two thicknesses plus clear sky");
    }

    [Fact]
    public void FieldIsDeterministicAndSeedDependent()
    {
        var a = new CloudField(99);
        var b = new CloudField(99);
        var c = new CloudField(100);

        Assert.Equal(a.Density(123f, 456f), b.Density(123f, 456f), 6);
        Assert.NotEqual(a.Density(123f, 456f), c.Density(123f, 456f), 3);
    }

    /// <summary>
    /// Clouds are drawn at a coarser voxel scale than the world — the first thing in
    /// the project to do so, and a deliberate rehearsal for PLAN.md section 6. If
    /// the ratio ever stops being a clean power of two, the tile transform stops
    /// being a single multiply and the LOD rehearsal stops proving anything.
    /// </summary>
    [Fact]
    public void CloudVoxelIsAPowerOfTwoMultipleOfTheWorldVoxel()
    {
        float ratio = VoxelConstants.CloudVoxelMeters / VoxelConstants.VoxelSize;
        int rounded = (int)ratio;

        Assert.Equal(rounded, ratio, 4);
        Assert.True(rounded > 1 && (rounded & (rounded - 1)) == 0,
            $"cloud voxel is {ratio}x the world voxel, which is not a power of two");
    }

    /// <summary>
    /// The deck has to be big enough to actually enter the frame. From eye level it
    /// only appears at a horizontal distance of <c>(altitude - eye) / tan(halfFovY)</c>,
    /// so a deck that stops short of that is a deck the player never sees — which is
    /// exactly what the first attempt did, with 2 m voxels and a 320 m deck.
    /// </summary>
    [Fact]
    public void DeckReachesPastWhereItFirstBecomesVisible()
    {
        // The deepest valley the height field produces, not the typical spawn: a
        // player low in the world is furthest below the deck and therefore the one
        // who needs the most reach. Raising the relief in phase 5.2 is what made
        // this the binding case, and it broke the 4 m deck.
        const float EyeMeters = 24f;
        const float HalfFovYDegrees = 21.5f;   // Godot's default 75 deg horizontal at 16:9

        float appearsAt = (VoxelConstants.CloudAltitudeMeters - EyeMeters)
                        / MathF.Tan(HalfFovYDegrees * MathF.PI / 180f);

        float reach = VoxelConstants.CloudTileRadius * VoxelConstants.CloudTileWorldSize;

        Assert.True(reach > appearsAt,
            $"deck reaches {reach:F0} m but only becomes visible past {appearsAt:F0} m");
    }
}
